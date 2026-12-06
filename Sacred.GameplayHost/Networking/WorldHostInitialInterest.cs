using Sacred.Network.Connection;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Native first-host 0x148 before bank upload. Uses the actual entered
/// hero, original neighborhood, current free pool and existing reply/work reducers.</summary>
internal sealed class WorldHostInitialInterest
{
    // Both the requester and the receive loop access this signal under the host operation gate.
    private TaskCompletionSource? _pendingReply;
    public GoldSectorInterestRequest? Request { get; private set; }

    public void ObserveReplyOrDisconnect()
    {
        _pendingReply?.TrySetResult();
        _pendingReply = null;
    }

    public async Task RequestAsync(WorldHostInitializationSession session,
        GoldGameConnection connection, SemaphoreSlim gate, CancellationToken lifetime, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
        linked.CancelAfter(TimeSpan.FromSeconds(10));
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await SendInitialRequestAsync(session, connection, linked.Token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
        // Receive owns the same gate. Await outside it so the actual server reply
        // can confirm the neighborhood and enqueue its ordered instructions.
        while (true)
        {
            Task reply;
            await gate.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                if (!session.IsCurrent) throw new IOException("Host ended before its sector-interest confirmation.");
                if (session.Replicas.SectorInterest.IsConfirmed) return;
                reply = (_pendingReply ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
            finally { gate.Release(); }
            await reply.WaitAsync(linked.Token).ConfigureAwait(false);
        }
    }

    private async Task SendInitialRequestAsync(WorldHostInitializationSession session, GoldGameConnection connection,
        CancellationToken token)
    {
        if (!session.IsCurrent) throw new InvalidOperationException("Host sector interest needs its live receipt.");
        var hero = session.ActiveHero ?? throw new InvalidOperationException("Host sector interest needs the actual entered hero.");
        hero.RequireCurrent();
        if (session.Startup?.Execution.PostStartup.IsCompleted != true || session.Startup.Execution.IsInvalidated)
            throw new InvalidOperationException("Host sector interest requires valid completed startup/campaign work.");
        var interest = session.Replicas.SectorInterest;
        if (interest.HasRequest && interest.Center != hero.Actor.Base.Sector)
            throw new NotSupportedException("First-host interest cannot change its initial center during world preparation.");
        if (!interest.HasRequest)
        {
            var request = GoldSectorInterestPlanner.Create(session.Startup.SectorIndex, hero.Actor.Base.Sector, 0,
                checked((uint)session.References.Available));
            session.Replicas.BeginSectorInterest(request);
            Request = request;
            try { await connection.SendAsync(request.CreateMessage(session.Admission.PlayerSlot), token).ConfigureAwait(false); }
            catch { connection.Stop(); throw; }
        }
    }
}
