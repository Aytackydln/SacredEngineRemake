using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

public sealed partial class WorldHostInitializationSession
{
    private Task? _initialWorldJoin;
    private List<GoldMessage>? _stagedWorldPublications;
    private List<GoldMessage>? _stagedContainerPublications;
    private GoldWorldBankSnapshot[]? _initialWorldBanks;
    private GoldMessage[]? _initialStartupObjects;
    private GoldMessage[]? _initialSectorContainers;
    private GoldMessage[]? _initialWorldPublications;
    public GoldSectorInterestRequest? InitialWorldInterest { get; internal set; }
    public int InitialWorldConsumedObjectReferences { get; private set; }

    /// <summary>Send the actual initial neighborhood before authorizing a peer to join.</summary>
    public Task JoinInitialWorldAsync(CancellationToken token = default)
    {
        lock (_disposeGate) return _initialWorldJoin ??= JoinInitialWorldCoreAsync(token);
    }

    private async Task JoinInitialWorldCoreAsync(CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, token);
        await WaitForReservationsAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var source = SelectedCharacter ?? throw new InvalidOperationException("Hosting requires a selected saved character.");
            var installation = source.Installation;
            var slot = Admission.PlayerSlot;
            await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
            GoldHostUploadSession.Staged upload;
            try
            {
                RequireCurrent();
                if (Character is not null || _minimalUpload is not null || _startupAttempted || Replicas.SectorInterest.HasRequest)
                    throw new InvalidOperationException("Initial world upload requires a fresh assigned host connection.");
                await _connection.SendAsync(GoldWorldEnvironmentCodec.CreateRequest(slot), linked.Token).ConfigureAwait(false);
                upload = await GoldHostUploadSession.BeginAsync(_connection, slot, linked.Token).ConfigureAwait(false);
                _stagedWorldPublications = [];
                _stagedContainerPublications = [];
            }
            finally { _gate.Release(); }

            var character = await PublishCharacterAsync(linked.Token).ConfigureAwait(false);
            var startup = await InitializeAsync(installation, SacredCampaignFiles.Resolve(installation), linked.Token).ConfigureAwait(false);
            if (!startup.Execution.StartupCompleted || !await ContinueCampaignAsync(linked.Token).ConfigureAwait(false))
                throw new NotSupportedException(startup.Execution.Failure?.Message ?? "Host campaign initialization is incomplete.");
            var startupObjects = await PublishInitialStartupObjectsAsync(upload, character, startup, linked.Token).ConfigureAwait(false);
            var startupRefs = GetInitialPublicationReferences(startupObjects).ToHashSet();
            startupRefs.Add(slot);
            var resources = WorldHostObjectBankSources.PrepareBindings(startup.Objects.Creatures!.Resources, startupRefs);
            await RequestInitialInterestAsync(installation, linked.Token).ConfigureAwait(false);
            if (!await WorldHostSectorSequence.RunAsync(this, installation, _log, linked.Token).ConfigureAwait(false))
                throw new NotSupportedException("Initial sector instructions are incomplete. See the preceding sector diagnostic.");

            var sources = await PrepareBankSourcesAsync(linked.Token).ConfigureAwait(false);
            await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
            GoldHostUploadSession publication;
            try
            {
                RequireCurrent();
                var staged = _stagedWorldPublications!.ToArray();
                var containers = _stagedContainerPublications!.ToArray();
                var sectorPublications = containers.Concat(staged);
                var linkedReferences = GetInitialPublicationReferences(startupObjects.Concat(sectorPublications));
                foreach (var entry in sectorPublications.Select(GoldGameEventDecoder.Decode))
                {
                    var reference = entry switch
                    {
                        GoldWorldTriggerEvent trigger => trigger.Reference,
                        GoldTriggerPatchEvent patch => patch.TriggerReference,
                        GoldObjectTriggerEvent assignment => assignment.TriggerReference,
                        _ => 0u
                    };
                    if (reference != 0 && !startup.Triggers.Records.ContainsKey(reference))
                        throw new InvalidDataException($"Initial world publication cannot resolve trigger {reference}.");
                }
                var publishedRefs = linkedReferences.ToHashSet();
                publishedRefs.Add(slot);
                var callbacks = WorldHostObjectBankSources.PrepareCallbacks(startup.Execution, publishedRefs);
                var names = WorldHostObjectBankSources.PrepareNames(startup.Objects.Creatures!.Resources, startup.Triggers, publishedRefs, resources);
                var banks = PrepareInitialWorldBanks([..sources, callbacks, names, resources], startup.Triggers, publishedRefs);
                var interest = InitialWorldInterest ?? throw new InvalidOperationException("Initial host interest was not sent.");
                var sectors = startup.SectorIndex;
                var sectorGrid = startup.SectorGrid;
                var movementTriggers = startup.Execution.Triggers.SelectMany(trigger => GoldMovementTriggerPlanner.Create(trigger, sectorGrid));
                var movementBank = GoldMovementTriggerBankCodec.Create(slot, slot, banks[0], movementTriggers);
                banks[0] = GoldWorldBankSnapshot.FromPayload(movementBank.Opcode, movementBank.Payload);
                staged = WorldHostObjectBankSources.RetainUnbankedPublications(staged, banks[0], banks[3]);
                var prepared = GoldHostWorldUpload.Create(character, [.. startupObjects, interest.CreateMessage(slot), .. containers],
                    banks, staged, sectors, linkedReferences);
                _log($"Initial world upload: {startupObjects.Length} startup publications, {containers.Length + staged.Length} sector publications, " +
                    $"{prepared.ObjectCount} total objects including the saved hero and items.");
                publication = upload.Finish(prepared, linked.Token);
                _initialStartupObjects = startupObjects;
                _initialSectorContainers = containers;
                _initialWorldBanks = banks;
                _initialWorldPublications = staged;
                _stagedWorldPublications = null;
                _stagedContainerPublications = null;
                InitialWorldConsumedObjectReferences = References.Issued - References.Available;
            }
            finally { _gate.Release(); }
            await publication.WaitForApprovalAsync(linked.Token).ConfigureAwait(false);
            await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                RequireCurrent();
                Replicas.SeedCharacter(character);
                if (!TrySeedApprovedInitialWorld(Replicas)) throw new IOException("Initial world approval ended during local replica binding.");
                var savedFit = MemoryMarshal.Read<SacredActorValuesLayout>(source.Records.Hero.Creature.Values.Block08);
                startup.Objects.Creatures!.BindActiveHeroEquipmentFit(new(Replicas, savedFit),
                    Replicas.Objects[slot].BaseState.ObjectType);
                SetPhase(WorldHostInitializationPhase.InitialWorldUploadApproved);
                _log($"Initial world upload approved for slot {slot}, local actor {Replicas.LocalPlayerSlot}, confirmed sectors {Replicas.Sectors.Count}.");
            }
            finally { _gate.Release(); }
        }
        catch
        {
            _connection.Stop();
            throw;
        }
    }

    public bool TrySeedApprovedInitialWorld(GoldWorldReplica replicas)
    {
        var slot = Admission.PlayerSlot;
        if (!_connection.HostUploadApproved || replicas.LocalPlayerSlot != slot ||
            _initialStartupObjects is not { } startupObjects ||
            _initialSectorContainers is not { } containers ||
            _initialWorldBanks is not { } banks || _initialWorldPublications is not { } publications) return false;
        GoldGameDispatcher.Dispatch(startupObjects, replicas.Apply);
        GoldGameDispatcher.Dispatch(containers, replicas.Apply);
        foreach (var bank in banks)
            if (!replicas.WorldBanks.Current.ContainsKey(bank.Opcode))
                replicas.Apply(new GoldWorldBankEvent(GoldWorldBankCodec.Create(slot, slot, bank), bank));
        GoldGameDispatcher.Dispatch(publications, replicas.Apply);
        return true;
    }

    internal Task PublishSectorContainersAsync(IReadOnlyList<GoldMessage> messages, CancellationToken token)
    {
        if (_stagedContainerPublications is not { } staged) return SendCallbackPublicationsAsync(messages, 0, token);
        token.ThrowIfCancellationRequested();
        staged.AddRange(messages);
        return Task.CompletedTask;
    }

    private async Task<GoldMessage[]> PublishInitialStartupObjectsAsync(GoldHostUploadSession.Staged upload,
        GoldParticipantCharacterUpload character, WorldHostStartupState startup, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            if (startup.Objects.Creatures is not { } creatures)
                throw new InvalidOperationException("Initial world upload requires the completed creature factory.");
            var groups = creatures.Prepared.Select(creature => (Reference: creature.Actor!.Base.ObjectReference,
                Messages: creature.CreateInitialWorldPublications()))
                .Concat(creatures.Items.Created.Select(item =>
                    (Reference: item.BaseState.ObjectReference, Messages: (IEnumerable<GoldMessage>)[item.Publication])))
                .Concat(creatures.Effects?.Created.Select(effect =>
                    (Reference: effect.BaseState.ObjectReference, Messages: (IEnumerable<GoldMessage>)[effect.Publication])) ?? [])
                .Concat(WorldHostSectorContainers.PrepareStartup(startup));
            var messages = groups.OrderBy(group => References.GetAllocationOrder(group.Reference))
                .SelectMany(group => group.Messages).ToArray();
            await upload.SendStartupObjectsAsync(character, messages, GetInitialPublicationReferences(messages), token)
                .ConfigureAwait(false);
            return messages;
        }
        finally { _gate.Release(); }
    }

    private uint[] GetInitialPublicationReferences(IEnumerable<GoldMessage> messages)
    {
        var slot = Admission.PlayerSlot;
        var references = Character!.ReferencePlan.References.Values.Where(reference => reference != slot)
            .Concat(messages.Select(GoldGameEventDecoder.Decode).OfType<GoldObjectEvent>().Select(value => value.ObjectReference))
            .Distinct().ToArray();
        if (references.Any(reference => !References.IsAllocated(reference)))
            throw new InvalidDataException("Initial world publication contains an object without a consumed GameServer grant.");
        return references;
    }

    private static GoldWorldBankSnapshot[] PrepareInitialWorldBanks(IReadOnlyList<WorldHostBankSource> sources,
        WorldScriptTriggerRegistry triggers, IReadOnlySet<uint> publishedRefs)
    {
        const int triggersSection = 6;
        var globals = new byte[GoldWorldBankGlobals.Size];
        var cursor = 0;
        foreach (var name in new[] { "startup parameters", "regional replacement block", "region singleton final flags" })
        {
            var source = Require(sources.Single(value => value.Name == name));
            source.Bytes.Span.CopyTo(globals.AsSpan(cursor));
            cursor += source.Bytes.Length;
        }
        if (cursor != globals.Length) throw new InvalidDataException("Initial world requires the complete Bank 1 globals.");
        var triggerSource = Require(sources.Single(source => source.Bank == GoldWorldBankLayout.Bank1Opcode &&
            source.Section == triggersSection));
        var triggerBytes = triggerSource.Bytes.ToArray();
        // Authored referents are static IDs. A dynamic trigger keeps its real slot
        // and state, with a referent only when that object enters the upload.
        foreach (var (slot, state) in triggers.Records)
            if (slot >= triggers.AuthoredTableBound && state.Referent != 0 && !publishedRefs.Contains(state.Referent))
                (state with { Referent = 0 }).ToPayload().CopyTo(triggerBytes, checked((int)slot * SacredWorldTriggerLayout.SerializedSize));
        var worldTriggers = triggerSource with { Bytes = triggerBytes };
        return
        [
            Compose(GoldWorldBankLayout.Bank2Opcode, [], [0, 1, GoldObjectScriptCallbackCodec.BankSection, GoldScriptResourceLayout.NameBankSection, 5]),
            Compose(GoldWorldBankLayout.Bank4Opcode, [],
                [SacredScriptDialogLayout.BankSection, GoldScriptSpatialLayout.MapIconBankSection, GoldActualQuestsLayout.BankSection]),
            Compose(GoldWorldBankLayout.Bank3Opcode, [], [1, GoldWorldBankLayout.TriggerPatchMapBankSection, GoldWorldBankLayout.DialogAssociationBankSection,
                GoldSectorObjectRestoreLayout.BankSection, GoldSectorScriptPatch.BankSection, GoldScriptResourceLayout.BindingBankSection]),
            Compose(GoldWorldBankLayout.Bank1Opcode, globals,
                [0, GoldWorldBankLayout.MercenaryPlacementBankSection, 3, GoldSectorTriggerPosition.BankSection, 5], worldTriggers)
        ];

        GoldWorldBankSnapshot Compose(ushort opcode, byte[] fixedData, int[] sections, params WorldHostBankSource[] additional)
        {
            var selected = sections.Select(index => Require(sources.Single(source => source.Bank == opcode && source.Section == index)))
                .Concat(additional).OrderBy(source => source.Section).ToArray();
            var bytes = new byte[checked(GoldWorldBankLayout.HeaderSize + fixedData.Length + selected.Sum(source => source.Bytes.Length))];
            fixedData.CopyTo(bytes, GoldWorldBankLayout.HeaderSize);
            var offset = GoldWorldBankLayout.HeaderSize + fixedData.Length;
            foreach (var source in selected)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(source.Section!.Value * sizeof(uint)), source.Count);
                source.Bytes.Span.CopyTo(bytes.AsSpan(offset));
                offset += source.Bytes.Length;
            }
            return GoldWorldBankSnapshot.FromPayload(opcode, bytes);
        }

        static WorldHostBankSource Require(WorldHostBankSource source) =>
            source.Blocker is { } blocker ? throw new InvalidDataException(blocker) : source;
    }
}
