using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Sacred.Core.World;
using Sacred.Network.Connection;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.Engine.Multiplayer;

/// <summary>Serializes authored interest changes and follows the owned hero's reported sector.</summary>
internal sealed class GameServerSectorInterest
{
    private readonly GoldGameConnection _connection;
    private readonly GoldWorldReplica _replicas;
    private readonly SacredSectorIndex _index;
    private readonly Func<uint> _freeReferences;
    private readonly long _sessionVersion;
    private Task? _send;
    private bool _waiting;
    private ushort _desired;
    private ushort _observedHero;
    public Func<GoldSectorInterestRequest, Task>? SendHostRequest { private get; init; }
    internal Func<GoldSectorInterestRequest, IReadOnlyList<GoldMessage>>? ParticipantDeparture { private get; set; }
    public string Status { get; private set; } = "not requested";

    public GameServerSectorInterest(GoldGameConnection connection, GoldWorldReplica replicas,
        SacredSectorIndex index, Func<uint> freeReferences)
    {
        (_connection, _replicas, _index, _freeReferences) = (connection, replicas, index, freeReferences);
        _sessionVersion = replicas.SessionVersion;
        _observedHero = replicas.Objects[replicas.LocalPlayerSlot].BaseState.Sector;
        if (replicas.SectorInterest.IsConfirmed)
            Status = $"sector {replicas.SectorInterest.Center} confirmed: {replicas.Sectors.Count} active sectors";
    }

    public string Request(ushort sector)
    {
        if (!_index.TryGetSector(sector, out _) || sector == 0) throw new ArgumentException("Requested sector is absent from authored KEYX data.", nameof(sector));
        if (_replicas.SessionVersion != _sessionVersion) throw new InvalidOperationException("Sector-interest session ended.");
        _desired = sector;
        Advance();
        return Status;
    }

    public void Update()
    {
        if (_replicas.SessionVersion != _sessionVersion || _connection.Completion.IsCompleted) return;
        if (!_replicas.Objects.TryGetValue(_replicas.LocalPlayerSlot, out var hero)) return;
        var heroSector = hero.BaseState.Sector;
        if (heroSector != _observedHero) { _observedHero = heroSector; _desired = heroSector; }
        Advance();
    }

    private void Advance()
    {
        if (!TryCompleteSend() || !TryConfirmNeighborhood()) return;
        if (_desired == 0 || _desired == _replicas.SectorInterest.Center) return;
        StartInterestRequest();
    }

    private bool TryCompleteSend()
    {
        if (_send is not { } send) return true;
        if (!send.IsCompleted) return false;
        _send = null;
        try { send.GetAwaiter().GetResult(); }
        catch (Exception error)
        {
            Status = "failed: " + error.Message;
            EngineLog.WriteLine($"Network sector interest {Status}.");
            _connection.Stop();
            return false;
        }
        Status = $"waiting for sector {_replicas.SectorInterest.Center} confirmations";
        return true;
    }

    private bool TryConfirmNeighborhood()
    {
        if (!_waiting) return true;
        if (!_replicas.SectorInterest.IsConfirmed) return false;
        _waiting = false;
        Status = $"sector {_replicas.SectorInterest.Center} confirmed: {_replicas.Sectors.Count} active sectors";
        EngineLog.WriteLine($"Network interest: {Status}.");
        return true;
    }

    private void StartInterestRequest()
    {
        var request = GoldSectorInterestPlanner.Create(_index, _desired, _replicas.SectorInterest.Center, _freeReferences());
        _replicas.BeginSectorInterest(request);
        _send = SendHostRequest is { } sendHostRequest ? sendHostRequest(request) : SendParticipantAsync(request);
        _waiting = true;
        Status = $"sector interest {request.CurrentSector}, previous {request.PreviousSector}; sending";
        EngineLog.WriteLine($"Network interest: {Status}.");
    }

    private async Task SendParticipantAsync(GoldSectorInterestRequest request)
    {
        var send = _connection.SendAsync(request.CreateMessage(_replicas.LocalPlayerSlot));
        var releases = ParticipantDeparture?.Invoke(request);
        await send.ConfigureAwait(false);
        if (releases is null) return;
        foreach (var release in releases) await _connection.SendAsync(release).ConfigureAwait(false);
    }

    public void ObserveCompletion() => _ = _send?.ContinueWith(task => { _ = task.Exception; },
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
}
