using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sacred.Core.World;
using Sacred.GameplayHost.Networking;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.Engine.Multiplayer;

internal sealed partial class GameServerClientController
{
    private List<GoldMessage>? _hostAdmissionHistory;
    private readonly ConcurrentQueue<IReadOnlyList<GoldMessage>> _hostBatches = new();
    private readonly WorldHostSectorCompletionDelivery _hostSectorCompletions = new();
    private readonly GameServerHostSectorContinuation _hostSectorContinuation = new();
    private WorldHostInitializationSession? _hostSession;
    private Task? _hostJoin;
    private bool _hostReplicaSeeded;
    private bool _hostReferencesConsumed;
    internal Func<GoldSectorWork, bool>? ApplyHostSectorPatches { private get; set; }

    public bool IsAssignedFirstHost => _connection?.Admission.WorldStartup.AssignedClientHost == true;
    public bool IsFirstHostApproved =>
        _hostReplicaSeeded && _hostReferencesConsumed && _hostSession?.IsCurrent == true && _connection?.HostUploadApproved == true;
    public bool IsWorldApproved => IsParticipantWorldApproved || IsFirstHostApproved;

    public void TrackHostAdmission() => _hostAdmissionHistory = [];
    public void EndHostAdmissionTracking() => _hostAdmissionHistory = null;

    public Task BeginFirstHostJoin(WorldHostSavedCharacterSource source)
    {
        var connection = _connection ?? throw new InvalidOperationException("First-host transport is missing.");
        var contact = _firstContact ?? throw new InvalidOperationException("First-host admission profile is missing.");
        var history = _hostAdmissionHistory ?? throw new InvalidOperationException("First-host admission history is missing.");
        _hostSession = WorldHostInitializationSession.AdoptFirstHost(source, connection, contact, history, _hostBatches.Enqueue, EngineLog.WriteLine);
        _hostSession.SectorWorkCompleted += _hostSectorCompletions.Enqueue;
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
        _hostSectorCompletions.Apply(WorldReplicas, ApplyHostSectorPatches);
        if (!_hostReferencesConsumed)
        {
            if (ObjectReferences.Available < host.InitialWorldConsumedObjectReferences) return;
            ObjectReferences.Consume(ObjectReferences.PeekAvailable(host.InitialWorldConsumedObjectReferences));
            _hostReferencesConsumed = true;
        }
        _sectorInterest?.Update();
        _hostSectorContinuation.Update(host, WorldReplicas, ObjectReferences.Issued, _sectorInterest is not null);
    }

    public void TrackFirstHostSectorInterest(SacredSectorIndex index)
    {
        if (_hostSession is not { } host || !IsFirstHostApproved || !WorldReplicas.SectorInterest.IsConfirmed)
            throw new InvalidOperationException("Host sector tracking requires an approved host and confirmed terrain.");
        _sectorInterest = new GameServerSectorInterest(_connection!, WorldReplicas, index, () => checked((uint)host.References.Available))
        {
            SendHostRequest = host.SendMinimalSectorInterestAsync
        };
        EngineLog.WriteLine($"Network host interest: {_sectorInterest.Status}.");
    }

    private void DisposeFirstHost()
    {
        if (_hostSession is { } host)
        {
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _hostSectorContinuation.Finish();
            if (_hostJoin is { } joining)
            {
                try { joining.GetAwaiter().GetResult(); }
                catch (Exception error) { EngineLog.WriteLine($"First-host join ended: {error.Message}"); }
            }
            _connection = null;
        }
        _hostSession = null;
        _hostJoin = null;
        ApplyHostSectorPatches = null;
        _hostReplicaSeeded = false;
        _hostReferencesConsumed = false;
        EndHostAdmissionTracking();
        _hostBatches.Clear();
        _hostSectorCompletions.Clear();
    }
}
