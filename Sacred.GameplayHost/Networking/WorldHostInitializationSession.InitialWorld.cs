using System.Runtime.InteropServices;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Runtime;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

public sealed partial class WorldHostInitializationSession
{
    private Task? _initialWorldJoin;
    private WorldHostInitialWorldStaging? _initialWorldStaging;
    private WorldHostInitialWorldSnapshot? _initialWorldSnapshot;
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
            var upload = await BeginInitialWorldUploadAsync(slot, linked.Token).ConfigureAwait(false);

            var character = await PublishCharacterAsync(linked.Token).ConfigureAwait(false);
            var startup = await InitializeAsync(installation, SacredCampaignFiles.Resolve(installation), linked.Token).ConfigureAwait(false);
            if (!startup.Execution.StartupCompleted || !await ContinueCampaignAsync(linked.Token).ConfigureAwait(false))
                throw new NotSupportedException(startup.Execution.Failure?.Message ?? "Host campaign initialization is incomplete.");
            var (assembly, startupObjects) = await PublishInitialStartupObjectsAsync(upload, character, startup, slot, linked.Token)
                .ConfigureAwait(false);
            var bindings = assembly.PrepareStartupBindings(startupObjects);
            await RequestInitialInterestAsync(installation, linked.Token).ConfigureAwait(false);
            if (!await WorldHostSectorSequence.RunAsync(this, installation, _log, linked.Token).ConfigureAwait(false))
                throw new NotSupportedException("Initial sector instructions are incomplete. See the preceding sector diagnostic.");

            var publication = await FinishInitialWorldUploadAsync(upload, assembly, startupObjects, bindings, linked.Token)
                .ConfigureAwait(false);
            await BindApprovedInitialWorldAsync(publication, character, source, startup, slot, linked.Token).ConfigureAwait(false);
        }
        catch
        {
            _connection.Stop();
            throw;
        }
    }

    private async Task<GoldHostUploadSession.Staged> BeginInitialWorldUploadAsync(byte slot, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            if (Character is not null || _minimalUpload is not null || _startupAttempted || Replicas.SectorInterest.HasRequest)
                throw new InvalidOperationException("Initial world upload requires a fresh assigned host connection.");
            await _connection.SendAsync(GoldWorldEnvironmentCodec.CreateRequest(slot), token).ConfigureAwait(false);
            var upload = await GoldHostUploadSession.BeginAsync(_connection, slot, token).ConfigureAwait(false);
            _initialWorldStaging = new();
            return upload;
        }
        finally { _gate.Release(); }
    }

    private async Task<GoldHostUploadSession> FinishInitialWorldUploadAsync(GoldHostUploadSession.Staged upload,
        WorldHostInitialWorldAssembly assembly, GoldMessage[] startupObjects, WorldHostBankSource bindings, CancellationToken token)
    {
        var sources = await PrepareBankSourcesAsync(token).ConfigureAwait(false);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            var (prepared, snapshot) = assembly.Assemble(startupObjects, _initialWorldStaging!, sources, bindings, InitialWorldInterest);
            _log($"Initial world upload: {startupObjects.Length} startup publications, {snapshot.SectorPublicationCount} sector publications, " +
                 $"{prepared.ObjectCount} total objects including the saved hero and items.");
            var publication = upload.Finish(prepared, token);
            _initialWorldSnapshot = snapshot;
            _initialWorldStaging = null;
            InitialWorldConsumedObjectReferences = References.Issued - References.Available;
            return publication;
        }
        finally { _gate.Release(); }
    }

    private async Task BindApprovedInitialWorldAsync(GoldHostUploadSession publication, GoldParticipantCharacterUpload character,
        WorldHostSavedCharacterSource source, WorldHostStartupState startup, byte slot, CancellationToken token)
    {
        await publication.WaitForApprovalAsync(token).ConfigureAwait(false);
        await _gate.WaitAsync(token).ConfigureAwait(false);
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

    public bool TrySeedApprovedInitialWorld(GoldWorldReplica replicas)
    {
        var slot = Admission.PlayerSlot;
        if (!_connection.HostUploadApproved || replicas.LocalPlayerSlot != slot ||
            _initialWorldSnapshot is not { } snapshot) return false;
        snapshot.Apply(replicas, slot);
        return true;
    }

    /// <summary>Read the native flags once the approved initial world has a bound local actor in the supplied replica.</summary>
    public uint GetApprovedPeerReadinessFlags(GoldWorldReplica replicas)
    {
        ArgumentNullException.ThrowIfNull(replicas);
        RequireApprovedWorld();
        var slot = Admission.PlayerSlot;
        if (replicas.LocalPlayerSlot != slot || !replicas.SectorInterest.IsConfirmed ||
            !replicas.Objects.TryGetValue(slot, out var local) ||
            local.BaseState.Owner != slot || local.Creature is null ||
            !replicas.Sectors.ContainsKey(local.BaseState.Sector))
            throw new InvalidOperationException("First-host peer readiness requires the approved local actor and confirmed sector.");

        return Replicas.Session.GameFlags ??
            throw new InvalidOperationException("First-host peer readiness requires the native session flags.");
    }

    private async Task<(WorldHostInitialWorldAssembly Assembly, GoldMessage[] Messages)> PublishInitialStartupObjectsAsync(
        GoldHostUploadSession.Staged upload, GoldParticipantCharacterUpload character, WorldHostStartupState startup, byte slot,
        CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            var assembly = new WorldHostInitialWorldAssembly(startup, character, Character!.ReferencePlan, References, slot);
            var messages = assembly.CollectStartupObjects();
            await upload.SendStartupObjectsAsync(character, messages, assembly.FindAllocatedReferences(messages), token)
                .ConfigureAwait(false);
            return (assembly, messages);
        }
        finally { _gate.Release(); }
    }
}
