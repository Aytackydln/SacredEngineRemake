using System.Collections.Concurrent;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Delivers ordered host completions to the separate graphical world replica.</summary>
public sealed class WorldHostSectorCompletionDelivery
{
    private readonly ConcurrentQueue<GoldSectorWork> _pending = new();

    public void Enqueue(GoldSectorWork completed) => _pending.Enqueue(completed);

    public void Apply(GoldWorldReplica replicas, Func<GoldSectorWork, bool>? applyPatches)
    {
        var queue = replicas.SectorWork;
        // The host can complete work before the graphical replica receives the matching reply.
        while (_pending.TryPeek(out var completed) && queue.Work.TryGetValue(completed.Id, out var retained))
        {
            if (retained.Reply != completed.Reply || retained.Slot != completed.Slot || retained.Entry != completed.Entry ||
                retained.ExecuteScripts != completed.ExecuteScripts)
                throw new InvalidOperationException("Host sector completion differs from the current GameServer instruction.");

            var executing = queue.BeginOrResume(retained)
                ?? throw new InvalidOperationException("Host sector completion is out of server order.");

            if (executing.Entry.ScriptMode == 0 && replicas.SectorInterest.Requested.Contains(executing.Entry.Sector) &&
                applyPatches?.Invoke(executing) != true) return;

            queue.Complete(executing);
            _pending.TryDequeue(out _);
        }
    }

    public void Clear() => _pending.Clear();
}
