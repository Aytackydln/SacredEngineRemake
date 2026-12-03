using System.Numerics;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Particles;
using Sacred.World.Networking;

namespace Sacred.GameplayHost.Networking;

/// <summary>Unnamed entered-sector smoke and fire use no script identity or RNG.
/// Retain their authored placements until the callback's ordered sends can reserve real references.</summary>
internal sealed class WorldParticipantEnteredEffects(WorldCreatureConstructionAssets assets, GoldObjectReferencePool references,
    SacredNetworkWorldBinding world, WorldParticipantPublications publications, WorldAmbientCreatureFactory factory)
{
    private readonly record struct Placement(WorldEnteredSmokeEffect Effect, SacredParticleDefinition Recipe,
        ushort Sector, int X, int Y, Vector3 Projected);

    private readonly List<Placement> _pending = [];
    private readonly List<GoldObjectBaseState> _entered = [];
    public int Count => _pending.Count;
    internal IReadOnlyList<GoldObjectBaseState> Entered => _entered;
    internal void Retire(ushort sector) => _entered.RemoveAll(effect => effect.Sector == sector);

    public void Stage(WorldScriptExecutionContext context, SacredScriptCommand command, SacredParticleQuality quality)
    {
        if (!context.IsEnteringSector || context.CurrentSector is not { } current || context.ObjectActionFlags != 0 ||
            !world.IsCurrentSession || world.LocalHero.Creature is null)
            throw new NotSupportedException("Entered Effect requires the participant's admitted actor and current EnterSector callback.");
        var creation = WorldScriptEnteredFixedEffect.Read(command);
        var effect = assets.EnteredEffects.Value.FirstOrDefault(value => value?.Definition.Resource == creation.TypeId)
            ?? throw new NotSupportedException($"Entered Effect type {creation.TypeId} needs its native factory.");
        var position = creation.WorldPosition!.Value;
        var x = SacredWorldCoordinates.WorldToTile(position.X);
        var y = SacredWorldCoordinates.WorldToTile(position.Y);
        if (!world.Sectors.TryGetValue(current.Sector, out var sector) ||
            sector.Coord != new SectorCoord(x / Sector.TileCount, y / Sector.TileCount))
            throw new NotSupportedException("Entered Effect needs its confirmed callback terrain.");
        var tile = sector.Pathing[x % Sector.TileCount, y % Sector.TileCount];
        if (tile.Properties.Behavior is not
                (WldxTileBehavior.None or WldxTileBehavior.MovementBlockerA or WldxTileBehavior.MovementBlockerB))
            throw new NotSupportedException("Entered Effect needs its compared outdoor placement.");
        var projected = WorldStartupEffectProjection.ComparedGold.Project(position.X, position.Y, creation.HeightOffset!.Value);
        _pending.Add(new(effect, effect.RequireRecipe((byte)quality), checked((ushort)current.Sector), position.X, position.Y, projected));
    }

    public void Publish()
    {
        foreach (var placement in _pending)
        {
            if (!references.TryAllocate(out var reference))
                throw new InvalidDataException("Entered Effect needs its actual object reference grant.");
            var definition = placement.Effect.Definition;
            var owner = world.PlayerSlot;
            var identity = new GoldObjectBaseState(reference, definition.Resource, definition.BaseFlags | 0x10000000u,
                placement.Sector, placement.X, placement.Y, 0, 0, 0, factory.NextAllocationCounter(), owner, 0);
            var snapshot = placement.Effect.Create(identity, placement.Projected, placement.Recipe);
            publications.Send(GoldObjectStateCodec.Create(0x16F, owner, snapshot.ToPayload()), applyLocally: true);
            _entered.Add(snapshot.BaseState with { Flags = snapshot.BaseState.Flags | 0x80000000u });
        }
        _pending.Clear();
    }
}
