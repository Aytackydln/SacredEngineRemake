using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.GameplayHost.Networking;

/// <summary>Classifies immediate EnterSector object construction before the caller stages other effects.</summary>
internal sealed class WorldParticipantEnteredObjects(WorldCreatureConstructionAssets assets, SacredSectorIndex index,
    GoldObjectReferencePool references, SacredNetworkWorldBinding terrain, WorldParticipantAmbientPopulation population,
    Func<WorldScriptCreatureWorld> getFactory, Action<WorldScriptSectorEnvironment> requireCurrent, Action<string> log)
{
    private WorldScriptObjectWorld? _doors;

    public IEnumerable<GoldObjectBaseState> EnteredDoors => _doors?.Objects.Select(obj => obj.BaseState) ?? [];
    public void RetireDoors(ushort sector) => _doors?.RetireEnteredDoors(sector);

    public bool TryCreate(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (!context.IsEnteringSector || !SacredScriptCreateObjectReader.TryReadLiteralPlacement(command, out var creation) ||
            !assets.Items.TryGetValue(creation.TypeId, out var descriptor))
            return false;
        return descriptor.ModelDesc.Category switch
        {
            SacredItemCategory.Door => TryCreateDoor(context, command),
            SacredItemCategory.Effect => TryCreateFixedEffect(context, command, creation),
            _ => false
        };
    }

    private bool TryCreateDoor(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        requireCurrent(context.CurrentSector ?? throw new InvalidOperationException("Entered Door has no executing sector."));
        var factory = getFactory();
        _doors ??= new(assets.ObjectTemplates.Value, references, index.CreateGrid(), context.WorldTriggers!, terrain.PlayerSlot,
            population.AllocationCounter, hasActiveHero: true) { Creatures = factory };
        _ = references.PeekAvailable(population.EnteredEffects.Count + 1);
        if (!_doors.TryCreateParticipantDoor(context, command, population.EnteredEffects.Publish)) return false;
        var created = _doors.Objects[^1];
        foreach (var message in created.EnteredPublications)
            population.Publications.Send(message, applyLocally: true);
        log($"Network sector Enter Door: ref {created.BaseState.ObjectReference}, trigger {created.BaseState.TriggerReference}, sector {created.BaseState.Sector}.");
        return true;
    }

    private bool TryCreateFixedEffect(WorldScriptExecutionContext context, SacredScriptCommand command, SacredScriptCreateObject creation)
    {
        requireCurrent(context.CurrentSector ?? throw new InvalidOperationException("Entered Effect has no executing sector."));
        var factory = getFactory();
        if (factory.Effects is not { } effects || !effects.IsFixedEnteredEffect(creation.TypeId)) return false;
        if (creation.WorldPosition is not { } position ||
            factory.Terrain!.GetPopulationTile(context, SacredWorldCoordinates.WorldToTile(position.X),
                SacredWorldCoordinates.WorldToTile(position.Y)) is null)
            throw new InvalidDataException("Entered fixed Effect requires its original terrain cell.");
        _ = references.PeekAvailable(population.EnteredEffects.Count + 1);
        population.EnteredEffects.Publish();
        effects.CreateEntered(context, command, factory);
        population.Publications.Send(effects.Created[^1].Publication, applyLocally: true);
        return true;
    }
}
