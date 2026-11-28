using System.Collections.ObjectModel;
using System.Numerics;
using Sacred.Core.Pak.Items;
using Sacred.Core.World.Sector;
using Sacred.Network.Gameplay;
using Sacred.World.Geometry;
using Sacred.World.Networking;
using Sacred.World.Objects;
using Sacred.World.Rendering;

namespace Sacred.GameplayHost.World;

/// <summary>Creates gameplay instances from received state and owns their trigger/interaction boundary.</summary>
public sealed class SacredNetworkObjectWorld : IGameplayObjectWorld
{
    private readonly SacredNetworkWorldBinding _world;
    private readonly IGameplayResourceCatalog _resources;
    private readonly GameplayNetworkInteractions _interactions;
    private readonly Dictionary<uint, GameplayWorldObject> _objects = [];
    private readonly HashSet<SectorCoord> _visibleSectors = [];
    private readonly HashSet<SectorCoord> _currentSectors = []; // Per-frame scratch for the change check below.
    private long _replicaRevision = -1;
    private long _doorRevision = -1;
    private bool _showAuthoredModels;
    private IndoorTileGroupId? _indoor;
    private readonly GameplayDroppedItems _drops = new();
    public SacredNetworkObjectWorld(SacredNetworkWorldBinding world, IGameplayResourceCatalog resources,
        IGameplayNetworkTransport? transport, Action<string> log)
    {
        (_world, _resources) = (world, resources);
        _interactions = new(world, transport, log);
        BowProjectiles = new(world.Replicas, log);
        StatusEffects = new(world.Replicas, log);
        CombatArtEffects = new(world.Replicas, log)
        {
            DaemonTargetEligible = target => resources.GetItem(target.BaseState.ObjectType) is { } item &&
                GameplayDaemonTargetedArt.IsTargetCategory((byte)item.ModelDesc.Category)
        };
        Objects = new ReadOnlyDictionary<uint, GameplayWorldObject>(_objects);
    }
    public bool IsNetwork => true;
    public bool IsCurrentSession => _world.IsCurrentSession;
    public long Revision { get; private set; }
    public IReadOnlyDictionary<uint, GameplayWorldObject> Objects { get; }
    public GameplayBowProjectiles BowProjectiles { get; }
    public GameplayCombatArtEffects CombatArtEffects { get; }
    public GameplayStatusEffects StatusEffects { get; }
    public IReadOnlyDictionary<uint, GoldWorldTriggerState> Triggers => _world.Replicas.WorldTriggers.Records;
    public WorldDoorStateLayer DoorStates => _world.DoorStates.States;
    public string InteractionStatus => _interactions.Status;

    public void Update(VisibleWorld visibleWorld, IndoorTileGroup? indoorGroup)
    {
        _interactions.Update();
        _world.Update();
        if (!IsCurrentSession)
        {
            BowProjectiles.Clear();
            CombatArtEffects.Clear();
            StatusEffects.Clear();
            if (_objects.Count != 0) { _objects.Clear(); _drops.Clear(); Revision++; }
            return;
        }
        // Runs every frame: compare the sector set without allocating (reused set, hoisted list and count).
        var visibleSectors = _world.VisibleWorld.Sectors;
        var sectorCount = visibleSectors.Count;
        var current = _currentSectors;
        current.Clear();
        for (var index = 0; index < sectorCount; index++)
            current.Add(visibleSectors[index].Coord);
        var revision = _world.Replicas.Revision;
        var showAuthoredModels = _world.IsMinimalHostApproved?.Invoke() == true;
        var doorRevision = DoorStates.Revision;
        if (_replicaRevision == revision && _visibleSectors.SetEquals(current) &&
            _showAuthoredModels == showAuthoredModels && _doorRevision == doorRevision && _indoor == indoorGroup?.Id) return;
        _replicaRevision = revision;
        _doorRevision = doorRevision;
        _showAuthoredModels = showAuthoredModels;
        _indoor = indoorGroup?.Id;
        _visibleSectors.Clear(); _visibleSectors.UnionWith(current);
        _objects.Clear();
        foreach (var obj in _world.WorldObjects)
            if (_resources.GetItem(obj.BaseState.ObjectType) is { } item)
            {
                var instance = GameplayObjectPlacement.FromReplica(obj, item, _world.Replicas);
                if (GameplayDroppedItems.IsDroppedItem(obj, item)) instance = instance with { Drop = new() };
                _objects[obj.BaseState.ObjectReference] = instance;
            }
        if (showAuthoredModels) AddAuthoredModels(indoorGroup);
        _drops.Synchronize(_objects, NativeHeight);
        Revision++;
    }

    private void AddAuthoredModels(IndoorTileGroup? indoorGroup)
    {
        var sectors = _world.Sectors.Where(pair => _world.Replicas.Sectors.ContainsKey(pair.Key))
            .Select(pair => pair.Value).ToArray();
        var floors = sectors.SelectMany(sector => sector.IndoorTileGroups.Groups).DistinctBy(group => group.Id).ToArray();
        var occupied = _objects.Values.Where(value => value.Replica?.Creature is null)
            .Select(value => ModelCell(value.Placement)).ToHashSet();
        var receivedCreatures = _objects.Values.Select(value => value.Replica)
            .Where(value => value?.Creature is not null)
            .GroupBy(value =>
            {
                var state = value!.BaseState;
                var initial = value.Creature!.ScriptInitialPosition;
                return initial.Sector != 0
                    ? (state.ObjectType, initial.X, initial.Y, initial.Surface)
                    : (state.ObjectType, state.X, state.Y, (uint)state.Surface);
            }).ToDictionary(group => group.Key, group => group.Count());
        foreach (var placement in sectors.SelectMany(_world.GetAuthoredObjectPresentations))
        {
            if (placement.ScriptSurfaceLevel is not { } surface || (surface > 0 && indoorGroup is null) ||
                _resources.GetItem(placement.TypeId) is not { } item ||
                string.IsNullOrWhiteSpace(item.ModelName) ||
                !WorldObjectSurfaceVisibility.IsModelVisible(placement, floors, indoorGroup, item.ModelDesc.Category))
                continue;
            if (item.ModelDesc.IsCreature)
            {
                var position = WorldModelPose.TilePosition(placement) * SacredNetworkPosition.NativeUnitsPerTile;
                var key = (placement.TypeId, (int)MathF.Round(position.X), (int)MathF.Round(position.Y), (uint)surface);
                if (receivedCreatures.TryGetValue(key, out var remaining) && remaining > 0)
                {
                    receivedCreatures[key] = remaining - 1;
                    continue;
                }
            }
            else if (!occupied.Add(ModelCell(placement))) continue;
            var open = placement.DoorTriggerId is { } trigger && DoorStates.IsOpen(trigger);
            _objects.TryAdd(placement.StaticId, GameplayObjectPlacement.FromInitialScript(placement, item, open,
                pivot => Sacred.World.WorldElevationSampler.HeightAt(sectors, pivot, surface == 0 ? null : indoorGroup),
                presentationOnly: true));
        }
    }

    private static (uint Type, int X, int Y, byte Surface) ModelCell(StaticWorldObject placement) =>
        (placement.TypeId, placement.TileWorldX, placement.TileWorldY, placement.ScriptSurfaceLevel ?? 0);
    private float NativeHeight(Vector2 position) => _world.OutdoorHeightAt(position) /
                                                    (WorldModelPose.Scale * WorldModelPose.CameraProjection.M33);
    public void Advance(float seconds)
    {
        if (!IsCurrentSession || _world.Replicas.Session.IsPaused == true) return;
        CombatArtEffects.Advance(seconds);
        StatusEffects.Advance(seconds);
        _drops.Advance(_objects, NativeHeight, seconds);
    }
    public bool RequestInteraction(uint reference, GameplayInteractionContext context) =>
        _objects.TryGetValue(reference, out var obj) && obj.CanInteract && _interactions.Request(obj, context);
    public void Dispose() { _interactions.Dispose(); _objects.Clear(); _drops.Clear(); BowProjectiles.Clear(); CombatArtEffects.Clear(); StatusEffects.Clear(); }
}
