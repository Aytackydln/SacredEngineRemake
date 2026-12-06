using System;
using System.Threading.Tasks;
using Sacred.GameplayHost.Networking;
using Sacred.Network.Gameplay;

namespace Sacred.Engine.Multiplayer;

/// <summary>Starts one approved host sector worker and retries it when the frame observes new inputs.</summary>
internal sealed class GameServerHostSectorContinuation
{
    private Task<bool>? _work;
    private (long Interest, int IssuedObjectReferences)? _lastAttempt;

    public void Update(WorldHostInitializationSession host, GoldWorldReplica replicas, int issuedObjectReferences, bool tracksInterest)
    {
        if (_work is { IsCompleted: false }) return;
        ObserveWork("Network host sector work pending.");
        if (!tracksInterest || replicas.SectorWork.PendingCount == 0 || !replicas.SectorInterest.IsConfirmed) return;

        var attempt = (replicas.SectorInterest.Revision, issuedObjectReferences);
        if (_lastAttempt == attempt) return;
        _lastAttempt = attempt;
        _work = Task.Run(() => host.ContinueApprovedSectorWorkAsync());
    }

    public void Finish()
    {
        ObserveWork("Host sector work ended.");
        _lastAttempt = null;
    }

    private void ObserveWork(string failureMessage)
    {
        if (_work is not { } work) return;
        _work = null;
        try { _ = work.GetAwaiter().GetResult(); }
        catch (Exception error) { EngineLog.WriteLine($"{failureMessage} {error.Message}"); }
    }
}
