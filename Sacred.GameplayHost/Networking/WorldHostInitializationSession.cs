using System.Net;
using Sacred.Network.Admission;
using Sacred.Network.Connection;
using Sacred.Network.Gameplay;
using Sacred.GameplayHost.World;

namespace Sacred.GameplayHost.Networking;

/// <summary>Persistent first-host connection and ordered receive owner. The
/// connection performs keepalive while world preparation holds the state gate.
/// Disposal or connection loss invalidates all retained generated state.</summary>
public sealed partial class WorldHostInitializationSession : IAsyncDisposable
{
    private readonly GoldGameConnection _connection;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _startupAttempted;
    private Task? _dispose;
    private readonly object _disposeGate = new();
    public SacredGameplayReplicaSession WorldSession { get; } = new();
    public GoldWorldReplica Replicas => WorldSession.Replicas;
    public WorldAdmissionReceipt? AdmissionReceipt => WorldSession.Admission.Current;
    public GoldAdmissionStatus Admission => _connection.Admission;
    public byte NetworkSpeedSettings { get; private init; }
    public WorldHostInitializationPhase Phase { get; private set; } = WorldHostInitializationPhase.Connecting;
    public WorldHostStartupState? Startup { get; private set; }
    public WorldHostSavedCharacterSource? SelectedCharacter { get; private set; }
    public WorldHostCharacterPreparation? Character { get; private set; }
    public WorldHostActiveHeroBinding? ActiveHero { get; private set; }
    public WorldHostStartupRequest? StartupRequest { get; private set; }
    public bool CharacterPublicationSent => _characterPublicationSent && IsCurrent &&
        (MinimalCharacterPublication is not null || Character?.HeroConstruction.RuntimePublication is not null);
    public WorldHostRegionInitialization? RegionInitialization { get; private set; }
    public string? Failure { get; private set; }
    public Task Completion { get; private set; } = Task.CompletedTask;
    public bool IsCurrent => !_stop.IsCancellationRequested && !_connection.IsStopping && !_connection.Completion.IsCompleted &&
        (!_initialTriggerRangeRequested || AdmissionReceipt is { IsCurrent: true });

    private WorldHostInitializationSession(GoldGameConnection connection, uint triggerBound,
        Func<GoldSessionState, IPEndPoint, CancellationToken, Task> seed, Action<string> log, CancellationToken token)
    {
        (_connection, _triggerBound, _seed, _log) = (connection, triggerBound, seed, log);
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
    }
    /// <summary>Takes ownership of a fresh connection and its single event reader.
    /// Session flag discovery is supplied; it must establish actual session facts.</summary>
    public static WorldHostInitializationSession Start(GoldGameConnection connection, string host, int port,
        GoldFirstContact contact, uint authoredTriggerBound,
        Func<GoldSessionState, IPEndPoint, CancellationToken, Task> seedSession, Action<string> log,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection); ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(seedSession); ArgumentNullException.ThrowIfNull(log);
        cancellationToken.ThrowIfCancellationRequested();
        var owner = new WorldHostInitializationSession(connection, authoredTriggerBound, seedSession, log, cancellationToken)
            { NetworkSpeedSettings = contact.ConnectionSpeed };
        try
        {
            connection.Start(host, port, contact);
            owner.Completion = owner.ReceiveAsync();
            return owner;
        }
        catch { owner._stop.Dispose(); throw; }
    }

    private void RequireCurrent()
    {
        if (!IsCurrent) throw new InvalidOperationException("Host initialization lifetime ended; retained state cannot be used.");
    }
    private void SetPhase(WorldHostInitializationPhase phase)
    {
        Phase = phase; _log($"Host initialization phase: {phase}.");
    }
    public ValueTask DisposeAsync()
    {
        lock (_disposeGate) return new(_dispose ??= DisposeCoreAsync());
    }
    private async Task DisposeCoreAsync()
    {
        _stop.Cancel(); _connection.Stop();
        await Completion.ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }
}
