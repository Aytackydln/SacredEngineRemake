using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

public sealed partial class WorldScriptEffectWorld
{
    internal void RetireEnteredEffects(WorldScriptStartupTerrain terrain, ushort sector)
    {
        for (var index = _created.Count - 1; index >= 0; index--)
        {
            var effect = _created[index];
            if (effect.BaseState.Sector != sector || !Sacred.GameplayHost.Networking.WorldSectorDeparture.IsTransient(effect.BaseState)) continue;
            terrain.UnlinkEnteredObject(effect.BaseState, 0, effect.NextOnTile);
            terrain.Membership.Move(effect.BaseState.ObjectReference, sector, 0);
            _activation.DeactivateInitial(effect.Node);
            _created.RemoveAt(index);
        }
    }

    internal bool TryUnlinkSuccessor(uint previous, uint removed, uint next, out uint following)
    {
        var index = _created.FindIndex(effect => effect.BaseState.ObjectReference == previous);
        following = 0;
        if (index < 0) return false;
        var effect = _created[index];
        if (effect.NextOnTile == removed) _created[index] = effect with { NextOnTile = next };
        else following = effect.NextOnTile;
        return true;
    }
    internal WorldEnteredSmokeEffect? EnteredSmoke { get; init; }
    internal WorldEnteredSmokeEffect? EnteredSmallFire { get; init; }

    internal bool IsFixedEnteredEffect(uint type) => type == _definitions.Resource;

    private WorldEnteredSmokeEffect? FindEnteredSmokeFamily(uint type) =>
        EnteredSmoke?.Definition.Resource == type ? EnteredSmoke :
        EnteredSmallFire?.Definition.Resource == type ? EnteredSmallFire : null;

    internal WorldCreatureLoadedPlacementPlan PrepareEntered(WorldScriptExecutionContext context,
        SacredScriptCommand command, WorldScriptSectorEnvironment environment, WorldScriptCreatureWorld world)
    {
        var creation = WorldScriptEnteredFixedEffect.Read(command);
        if (!context.Multiplayer || context.HasActiveHero != true || context.ObjectActionFlags != 0 ||
            context.CurrentSectorRuntimeFlags is not { } flags || (flags & GoldSectorEntryRuntime.EnteredFlag) == 0)
            throw new NotSupportedException("Entered Effect requires its actual multiplayer hero and entered-sector runtime.");
        var smoke = FindEnteredSmokeFamily(creation.TypeId);
        if (smoke is not null)
            _ = smoke.RequireRecipe(EnteredDetail());
        else if (creation.TypeId != _definitions.Resource || creation.HeightOffset != 0)
            throw new NotSupportedException("Entered Effect requires its compared resource and height profile.");
        var source = creation.WorldPosition!.Value;
        var sector = _grid.GetSector(SacredWorldCoordinates.WorldToTile(source.X), SacredWorldCoordinates.WorldToTile(source.Y));
        if (sector != environment.Sector || world.Terrain is not { } terrain || !terrain.Tiles.IsLoaded(sector))
            throw new NotSupportedException("Entered fixed Effect requires its same actual loaded callback sector.");
        var position = new GoldObjectPosition(source.X, source.Y, 0, sector);
        var plan = smoke is null
            ? terrain.PrepareContainerPlacement(context, position)
            : PrepareSmokeGround(terrain, position);
        if (plan.StaticSurfaceReference != 0 || plan.TriggerReference != 0 || plan.Tile.WorldObjectChainHeadId != 0)
            throw new NotSupportedException("Entered fixed Effect requires its compared unoccupied outdoor cell without a floor trigger.");
        _ = _references.PeekAvailable(1);
        return plan;
    }

    private static WorldCreatureLoadedPlacementPlan PrepareSmokeGround(WorldScriptStartupTerrain terrain, GoldObjectPosition position)
    {
        var x = SacredWorldCoordinates.WorldToTile(position.X);
        var y = SacredWorldCoordinates.WorldToTile(position.Y);
        // Gold inserts this static effect directly on the reached blocked
        // outdoor cell. It neither seeks a walkable tile nor changes the floor.
        if (terrain.Tiles.GetTile(x, y) is not { } tile ||
            tile.Properties.Behavior is not (WldxTileBehavior.None or WldxTileBehavior.MovementBlockerA or WldxTileBehavior.MovementBlockerB))
            throw new NotSupportedException("Entered smoke family requires its compared outdoor tile placement.");
        return new(position, 0, 0, tile, reference => terrain.Tiles.SetHead(x, y, reference));
    }

    internal void CreateEntered(WorldScriptExecutionContext context, SacredScriptCommand command, WorldScriptCreatureWorld world)
    {
        if (!context.IsEnteringSector || context.CurrentSector is not { } environment || context.IsExecutingStartup)
            throw new InvalidOperationException("Entered Effect needs the actual EnterSector invocation scope.");
        var plan = PrepareEntered(context, command, environment, world);
        var creation = WorldScriptEnteredFixedEffect.Read(command);
        var resource = world.ItemResources.Resolve(creation.Name);
        if (resource != GoldScriptResourceLayout.UnnamedResource)
            throw new InvalidOperationException("NON_UNIQUE must retain the native unnamed resource sentinel.");
        var smoke = FindEnteredSmokeFamily(creation.TypeId);
        var recipe = smoke?.RequireRecipe(EnteredDetail());
        var projected = _projection.Project(plan.Position.X, plan.Position.Y, creation.HeightOffset!.Value);
        if (!_references.TryAllocate(out var reference)) throw new InvalidDataException("Entered Effect needs its actual 0x153 reservation.");
        _counter.BeginAllocation();
        var node = new WorldObjectNode { PeriodMilliseconds = smoke?.Definition.NodePeriod ?? _definitions.NodePeriod };
        _activation.ActivateInitial(node, world.SchedulerClock);
        var flags = smoke?.Definition.BaseFlags ?? _definitions.BaseFlags;
        var identity = new GoldObjectBaseState(reference, creation.TypeId, flags | 0x10010000u,
            checked((ushort)plan.Position.Sector), plan.Position.X, plan.Position.Y, 0, 0, 0, _counter.Value, _runtime.Owner, 0);
        var state = smoke is null
            ? WorldFixedEffectSerialization.Create(_definitions, identity, projected, _random)
            : smoke.Create(identity, projected, recipe!);
        var publication = GoldObjectStateCodec.Create(0x16f, _runtime.Owner, state.ToPayload());
        var created = new WorldScriptCreatedEffect(command.FileOffset, state, node, publication, _random.State)
        {
            RuntimeState = state.BaseState with { Flags = state.BaseState.Flags | 0x80000000u },
            NextOnTile = plan.Tile.WorldObjectChainHeadId
        };
        plan.CommitHead(reference);
        world.Terrain!.Membership.Move(reference, 0, created.BaseState.Sector);
        _created.Add(created);
        _log($"Entered Effect created: ref {reference}, type {creation.TypeId}, sector {created.BaseState.Sector}, active node; one complete 0x16F awaiting transport.");
    }

    private byte EnteredDetail() => _runtime.EffectDetailLevel ?? MagicPrison?.DefaultDetailLevel
        ?? throw new NotSupportedException("Entered smoke requires its native detail setting.");
}
