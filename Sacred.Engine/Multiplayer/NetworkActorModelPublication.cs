using System.Linq;
using System.Collections.Generic;
using Sacred.Engine.Scene;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkActorModelPublication(SacredNetworkWorldBinding world, SceneState scene,
    IReadOnlyDictionary<uint, NetworkActorModelEntry> actors, NetworkCreatureDeathConsumer deaths, NetworkBowProjectiles projectiles)
{
    private SceneModel[] _published = [];
    private readonly List<(uint Reference, SceneModel Model)> _modelOrder = [];
    private readonly List<SceneModel> _nextModels = [];

    public bool Contains(SceneModel model) => _published.Contains(model);

    /// <summary>Models of every presented actor except the local player (ascending reference), then projectiles.
    /// The published array is replaced, and the scene notified, only when that set actually changes.</summary>
    public void Publish()
    {
        var order = _modelOrder;
        order.Clear();
        var replicas = world.Replicas;
        var playerSlot = world.PlayerSlot;
        foreach (var entry in actors)
        {
            if (entry.Key == playerSlot || !replicas.Objects.TryGetValue(entry.Key, out var actor) ||
                actor.InstanceVersion != entry.Value.Key.InstanceVersion ||
                (actor.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 || deaths.IsHidden(actor)) continue;
            order.Add((entry.Key, entry.Value.Actor.Model));
        }
        order.Sort(static (left, right) => left.Reference.CompareTo(right.Reference));
        var next = _nextModels;
        next.Clear();
        foreach (var item in order) next.Add(item.Model);
        foreach (var model in projectiles.Models) next.Add(model);
        var published = _published;
        var same = published.Length == next.Count;
        for (var index = 0; same && index < published.Length; index++)
            same = EqualityComparer<SceneModel>.Default.Equals(published[index], next[index]);
        if (same) return;
        _published = next.ToArray();
        scene.SetReplicatedModels(_published);
    }
}
