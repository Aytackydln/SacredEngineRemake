using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sacred.Core.World;
using Sacred.GameplayHost.Networking;
using Sacred.Network.Connection;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

internal sealed partial class GameServerClientController
{
    private List<GoldMessage>? _hostAdmissionHistory;
    private readonly ConcurrentQueue<IReadOnlyList<GoldMessage>> _hostBatches = new();
    private readonly ConcurrentQueue<GoldSectorWork> _completedHostSectorWork = new();
    private WorldHostInitializationSession? _hostSession;
    private Task? _hostJoin;
    private bool _hostReplicaSeeded;
    private bool _hostReferencesConsumed;
    private Task<bool>? _hostSectorWork;
    internal SacredNetworkWorldBinding? HostPatchWorld { get; set; }
    private (long Interest, int Grants) _hostSectorAttempt = (-1, -1);

    public bool IsAssignedFirstHost => _connection?.Admission.WorldStartup.AssignedClientHost == true;
    public bool IsMinimalHostApproved =>
        _hostReplicaSeeded && _hostReferencesConsumed && _hostSession?.IsCurrent == true && _connection?.HostUploadApproved == true;
    public bool IsWorldApproved => IsParticipantWorldApproved || IsMinimalHostApproved;

    public void TrackHostAdmission() => _hostAdmissionHistory = [];
    public void EndHostAdmissionTracking() => _hostAdmissionHistory = null;

    public Task BeginFirstHostJoin(WorldHostSavedCharacterSource source)
    {
        var connection = _connection ?? throw new InvalidOperationException("First-host transport is missing.");
        var contact = _firstContact ?? throw new InvalidOperationException("First-host admission profile is missing.");
        var history = _hostAdmissionHistory ?? throw new InvalidOperationException("First-host admission history is missing.");
        _hostSession = WorldHostInitializationSession.AdoptFirstHost(source, connection, contact, history, _hostBatches.Enqueue, EngineLog.WriteLine);
        _hostSession.SectorWorkCompleted += _completedHostSectorWork.Enqueue;
        EndHostAdmissionTracking();
        LocalMovementControl = source.Records.Hero.Creature.MovementControl;
        _startupStatistics = GoldPlayerStatisticsState.FromSavedCharacter(source.Records);
        return _hostJoin = _hostSession.JoinInitialWorldAsync();
    }

    private void UpdateFirstHost()
    {
        if (_hostSession is not { } host) return;
        if (!host.IsCurrent)
        {
            if (WorldReplicas.LocalPlayerSlot != 0) _gameplay.Clear();
            _hostReplicaSeeded = false;
            return;
        }
        if (_hostJoin?.IsCompletedSuccessfully != true || host.InitialWorldInterest is not { } interest) return;
        if (!_hostReplicaSeeded)
        {
            if (host.Character?.HeroConstruction.RuntimePublication is not { } publication) return;
            WorldReplicas.BeginSectorInterest(interest);
            _gameplay.SeedCharacter(publication);
            if (!host.TrySeedApprovedInitialWorld(WorldReplicas)) return;
            _hostReplicaSeeded = true;
        }
        for (var i = 0; i < 16 && _hostBatches.TryDequeue(out var batch); i++)
            GoldGameDispatcher.Dispatch(batch, Receive);
        var queue = WorldReplicas.SectorWork;
        while (_completedHostSectorWork.TryPeek(out var completed) && queue.Work.TryGetValue(completed.Id, out var retained))
        {
            if (retained.Reply != completed.Reply || retained.Slot != completed.Slot || retained.Entry != completed.Entry ||
                retained.ExecuteScripts != completed.ExecuteScripts)
                throw new InvalidOperationException("Host sector completion differs from the current GameServer instruction.");
            var executing = retained.State == GoldSectorWorkState.Executing ? retained : queue.BeginNext();
            if (executing is null || executing.Id != retained.Id)
                throw new InvalidOperationException("Host sector completion is out of server order.");
            if (executing.Entry.ScriptMode == 0 && WorldReplicas.SectorInterest.Requested.Contains(executing.Entry.Sector) &&
                HostPatchWorld?.TryApplySectorPatches(executing) != true) break;
            queue.Complete(executing);
            _completedHostSectorWork.TryDequeue(out _);
        }
        if (!_hostReferencesConsumed)
        {
            if (ObjectReferences.Available < host.InitialWorldConsumedObjectReferences) return;
            ObjectReferences.Consume(ObjectReferences.PeekAvailable(host.InitialWorldConsumedObjectReferences));
            _hostReferencesConsumed = true;
        }
        _sectorInterest?.Update();
        UpdateHostSectorWork(host);
    }

    private void UpdateHostSectorWork(WorldHostInitializationSession host)
    {
        if (_hostSectorWork is { IsCompleted: false }) return;
        if (_hostSectorWork is { } finished)
        {
            _hostSectorWork = null;
            try { _ = finished.GetAwaiter().GetResult(); }
            catch (Exception error) { EngineLog.WriteLine($"Network host sector work pending. {error.Message}"); }
        }
        if (_sectorInterest is null || WorldReplicas.SectorWork.PendingCount == 0 || !WorldReplicas.SectorInterest.IsConfirmed) return;
        var attempt = (WorldReplicas.SectorInterest.Revision, ObjectReferences.Issued);
        if (_hostSectorAttempt == attempt) return;
        _hostSectorAttempt = attempt;
        _hostSectorWork = Task.Run(() => host.ContinueApprovedSectorWorkAsync());
    }

    public void TrackFirstHostSectorInterest(SacredSectorIndex index)
    {
        if (!IsMinimalHostApproved || !WorldReplicas.SectorInterest.IsConfirmed)
            throw new InvalidOperationException("Host sector tracking requires an approved host and confirmed terrain.");
        _sectorInterest = new GameServerSectorInterest(_connection!, WorldReplicas, index, () => checked((uint)_hostSession!.References.Available))
        {
            SendHostRequest = _hostSession!.SendMinimalSectorInterestAsync
        };
        EngineLog.WriteLine($"Network host interest: {_sectorInterest.Status}.");
    }

    private async Task SendPeerReadyForSessionAsync(GoldGameConnection connection, byte slot, uint flags)
    {
        var statistics = _startupStatistics ?? throw new InvalidOperationException("Peer readiness requires the selected character's startup statistics.");
        await connection.SendAsync(GoldPlayerStatisticsCodec.Create(slot, statistics)).ConfigureAwait(false);
        EngineLog.WriteLine($"Network: slot {slot} sent saved startup statistics before peer readiness.");
        if (GoldSessionGameFlagsCodec.IsCampaignGame(flags))
        {
            await connection.SendAsync(GoldTeamCodec.CreateCampaignJoin(slot)).ConfigureAwait(false);
            EngineLog.WriteLine($"Network: slot {slot} sent campaign team join before peer readiness.");
        }
        await connection.SendAsync(GoldWorldEntryCodec.CreatePeerReady(slot)).ConfigureAwait(false);
    }

    private void DisposeFirstHost()
    {
        if (_hostSession is { } host)
        {
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            try { _hostSectorWork?.GetAwaiter().GetResult(); }
            catch (Exception error) { EngineLog.WriteLine($"Host sector work ended. {error.Message}"); }
            if (_hostJoin is { } joining)
            {
                try { joining.GetAwaiter().GetResult(); }
                catch (Exception error) { EngineLog.WriteLine($"First-host join ended: {error.Message}"); }
            }
            _connection = null;
        }
        _hostSession = null;
        _hostJoin = null;
        _hostSectorWork = null;
        HostPatchWorld = null;
        _hostSectorAttempt = (-1, -1);
        _hostReplicaSeeded = false;
        _hostReferencesConsumed = false;
        EndHostAdmissionTracking();
        _hostBatches.Clear();
        _completedHostSectorWork.Clear();
    }
}
