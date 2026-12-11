using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

/// <summary>Owns pending, loaded, and failed actor models on the render thread.</summary>
internal sealed class NetworkActorModels(SacredNetworkWorldBinding world, AssetManager assets, SceneState scene,
    NetworkActorModelLoader loader) : IDisposable
{
    private const int MaximumPendingLoads = 4;
    private readonly record struct PendingModel(NetworkActorModelKey Key, Task<NetworkActorPresentation> Load);

    private readonly Dictionary<uint, PendingModel> _pending = [];
    private readonly Dictionary<uint, NetworkActorModelEntry> _actors = [];
    private readonly Dictionary<uint, (long Instance, uint ItemType)> _vampiressForms = [];
    private readonly Dictionary<uint, NetworkActorModelKey> _failed = [];
    private readonly List<KeyValuePair<uint, PendingModel>> _completedPending = [];
    private readonly HashSet<uint> _visible = [];
    private readonly List<uint> _stale = [];
    private readonly NetworkActorAppearanceCache _appearance = new();
    private readonly CancellationTokenSource _stop = new();
    private bool _disposed;

    public IReadOnlyDictionary<uint, NetworkActorModelEntry> Actors => _actors;

    public bool HasCurrentModel(uint reference) =>
        world.IsCurrentSession && _actors.TryGetValue(reference, out var entry) && IsCurrentInstance(reference, entry.Key.InstanceVersion);

    public void AcceptCompleted(IReadOnlyList<GoldReplicatedObject> creatures)
    {
        _visible.Clear();
        foreach (var creature in creatures) _visible.Add(creature.BaseState.ObjectReference);

        _stale.Clear();
        foreach (var (reference, entry) in _actors)
            if (!_visible.Contains(reference) || !IsCurrentInstance(reference, entry.Key.InstanceVersion)) _stale.Add(reference);
        foreach (var reference in _stale) _actors.Remove(reference);
        _appearance.Prune(_visible);
        foreach (var reference in _vampiressForms.Keys.ToArray())
            if (!IsCurrentInstance(reference, _vampiressForms[reference].Instance)) _vampiressForms.Remove(reference);
        CompleteActorLoads();
    }

    public NetworkActorPresentation? GetOrRequest(GoldReplicatedObject creature)
    {
        var reference = creature.BaseState.ObjectReference;
        var key = ReadModelKey(creature);
        var hasModel = _actors.TryGetValue(reference, out var entry);
        if ((!hasModel || entry.Key != key) && _pending.Count < MaximumPendingLoads &&
            !_pending.ContainsKey(reference) && _failed.GetValueOrDefault(reference) != key &&
            assets.Catalog.GetItem(key.ItemType) is { } item)
        {
            _pending[reference] = new(key, loader.LoadAsync(creature, item, _stop.Token));
        }

        // Keep showing the same actor while its equipment model changes.
        return hasModel && entry.Key.InstanceVersion == key.InstanceVersion ? entry.Actor : null;
    }

    public void ObserveVampiressForm(GoldReplicatedObject creature, NetworkActorPresentation presentation)
    {
        if (creature.IsDead || presentation.VampiressFormChange is not { } itemType) return;
        var reference = creature.BaseState.ObjectReference;
        _vampiressForms[reference] = (creature.InstanceVersion, itemType);
        EngineLog.WriteLine($"Network Vampiress form: ref {reference}; model type {itemType}.");
    }

    private NetworkActorModelKey ReadModelKey(GoldReplicatedObject creature)
    {
        var itemType = _vampiressForms.TryGetValue(creature.BaseState.ObjectReference, out var form) &&
            form.Instance == creature.InstanceVersion ? form.ItemType : creature.BaseState.ObjectType;
        return new(creature.InstanceVersion, _appearance.GetKey(creature, world.Replicas), itemType);
    }

    private bool IsCurrentInstance(uint reference, long instanceVersion) =>
        world.Replicas.Objects.TryGetValue(reference, out var current) && current.Creature is not null &&
        current.InstanceVersion == instanceVersion;

    private void CompleteActorLoads()
    {
        var completed = _completedPending;
        completed.Clear();
        foreach (var entry in _pending)
            if (entry.Value.Load.IsCompleted) completed.Add(entry);
        foreach (var (reference, pending) in completed)
        {
            _pending.Remove(reference);
            try
            {
                var actor = pending.Load.GetAwaiter().GetResult();
                if (!_visible.Contains(reference) || !world.Replicas.Objects.TryGetValue(reference, out var current) ||
                    current.Creature is null || pending.Key != ReadModelKey(current)) continue;
                CommitActorModel(reference, pending.Key, actor);
            }
            catch (Exception error)
            {
                _failed[reference] = pending.Key;
                EngineLog.WriteLine($"Network actor {reference} could not load: {error.Message}.");
            }
        }
    }

    private void CommitActorModel(uint reference, NetworkActorModelKey key, NetworkActorPresentation actor)
    {
        if (_actors.TryGetValue(reference, out var previous) && previous.Key.InstanceVersion == key.InstanceVersion)
            actor.ContinueCombatFrom(previous.Actor);
        if (reference == world.PlayerSlot) scene.SetModel(0, actor.Model);
        _actors[reference] = new(key, actor);
        _failed.Remove(reference);
        EngineLog.WriteLine($"Network actor ready: ref {reference}; animated {actor.Animated}; native equipped model composed.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        var pending = _pending.Values.Select(entry => entry.Load).ToArray();
        _pending.Clear();
        _completedPending.Clear();
        _actors.Clear();
        _failed.Clear();
        _ = Task.WhenAll(pending).ContinueWith(task => { _ = task.Exception; _stop.Dispose(); }, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}

internal readonly record struct NetworkActorModelKey(long InstanceVersion, string Appearance, uint ItemType);
internal readonly record struct NetworkActorModelEntry(NetworkActorModelKey Key, NetworkActorPresentation Actor);
