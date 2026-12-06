using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>Assembles an upload from the retained startup and its actual allocated references.</summary>
internal sealed class WorldHostInitialWorldAssembly(WorldHostStartupState startup, GoldParticipantCharacterUpload character,
    GoldSavedCharacterReferencePlan characterReferences, GoldObjectReferencePool objectReferences, byte slot)
{
    public GoldMessage[] CollectStartupObjects()
    {
        if (startup.Objects.Creatures is not { } creatures)
            throw new InvalidOperationException("Initial world upload requires the completed creature factory.");
        var groups = creatures.Prepared.Select(creature => (Reference: creature.Actor!.Base.ObjectReference,
            Messages: creature.CreateInitialWorldPublications()))
            .Concat(creatures.Items.Created.Select(item =>
                (Reference: item.BaseState.ObjectReference, Messages: (IEnumerable<GoldMessage>)[item.Publication])))
            .Concat(creatures.Effects?.Created.Select(effect =>
                (Reference: effect.BaseState.ObjectReference, Messages: (IEnumerable<GoldMessage>)[effect.Publication])) ?? [])
            .Concat(WorldHostSectorContainers.PrepareStartup(startup));
        return groups.OrderBy(group => objectReferences.GetAllocationOrder(group.Reference))
            .SelectMany(group => group.Messages).ToArray();
    }

    public WorldHostBankSource PrepareStartupBindings(GoldMessage[] messages)
    {
        var publishedRefs = FindAllocatedReferences(messages).ToHashSet();
        publishedRefs.Add(slot);
        return WorldHostObjectBankSources.PrepareBindings(startup.Objects.Creatures!.Resources, publishedRefs);
    }

    public (GoldHostWorldUpload Upload, WorldHostInitialWorldSnapshot Snapshot) Assemble(
        GoldMessage[] startupObjects, WorldHostInitialWorldStaging staging, IReadOnlyList<WorldHostBankSource> sources,
        WorldHostBankSource bindings, GoldSectorInterestRequest? initialInterest)
    {
        var (staged, containers) = staging.Capture();
        var sectorPublications = containers.Concat(staged);
        var linkedReferences = FindAllocatedReferences(startupObjects.Concat(sectorPublications));
        ValidatePublishedTriggerLinks(sectorPublications, startup.Triggers);

        var publishedRefs = linkedReferences.ToHashSet();
        publishedRefs.Add(slot);
        var callbacks = WorldHostObjectBankSources.PrepareCallbacks(startup.Execution, publishedRefs);
        var names = WorldHostObjectBankSources.PrepareNames(startup.Objects.Creatures!.Resources, startup.Triggers, publishedRefs, bindings);
        var banks = WorldHostInitialWorldBanks.Prepare([.. sources, callbacks, names, bindings], startup.Triggers, publishedRefs);
        var interest = initialInterest ?? throw new InvalidOperationException("Initial host interest was not sent.");
        var grid = startup.SectorGrid;
        var movementTriggers = startup.Execution.Triggers.SelectMany(trigger => GoldMovementTriggerPlanner.Create(trigger, grid));
        var movementBank = GoldMovementTriggerBankCodec.Create(slot, slot, banks[0], movementTriggers);
        banks[0] = GoldWorldBankSnapshot.FromPayload(movementBank.Opcode, movementBank.Payload);
        staged = WorldHostObjectBankSources.RetainUnbankedPublications(staged, banks[0], banks[3]);
        var upload = GoldHostWorldUpload.Create(character, [.. startupObjects, interest.CreateMessage(slot), .. containers],
            banks, staged, startup.SectorIndex, linkedReferences);
        return (upload, new(startupObjects, containers, banks, staged));
    }

    public uint[] FindAllocatedReferences(IEnumerable<GoldMessage> messages)
    {
        var references = characterReferences.References.Values.Where(reference => reference != slot)
            .Concat(messages.Select(GoldGameEventDecoder.Decode).OfType<GoldObjectEvent>().Select(value => value.ObjectReference))
            .Distinct().ToArray();
        if (references.Any(reference => !objectReferences.IsAllocated(reference)))
            throw new InvalidDataException("Initial world publication contains an object without a consumed GameServer grant.");
        return references;
    }

    private static void ValidatePublishedTriggerLinks(IEnumerable<GoldMessage> messages, WorldScriptTriggerRegistry triggers)
    {
        foreach (var entry in messages.Select(GoldGameEventDecoder.Decode))
        {
            var reference = entry switch
            {
                GoldWorldTriggerEvent trigger => trigger.Reference,
                GoldTriggerPatchEvent patch => patch.TriggerReference,
                GoldObjectTriggerEvent assignment => assignment.TriggerReference,
                _ => 0u
            };
            if (reference != 0 && !triggers.Records.ContainsKey(reference))
                throw new InvalidDataException($"Initial world publication cannot resolve trigger {reference}.");
        }
    }
}
