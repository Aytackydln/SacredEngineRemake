using System.Collections.Frozen;
using System.Collections.ObjectModel;
using Sacred.Core.Pak.Items;
using Sacred.Core.GameRes;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.World;
using Sacred.World.Objects;
using Sacred.World.Rendering;

namespace Sacred.GameplayHost.World;

/// <summary>Offline object instances, sector population, and local trigger interactions.</summary>
public sealed class SacredOfflineObjectWorld : IGameplayObjectWorld
{
    private readonly IGameplayResourceCatalog _resources;
    private readonly WorldDoorStateLayer _doorStates;
    private SacredWorldArchive? Archive { get; init; }
    private readonly Dictionary<uint, GameplayWorldObject> _objects = [];
    private readonly Dictionary<uint, bool> _activated = [];
    private VisibleWorld? _visible;
    private Sector[] _sectors = [];
    private IndoorTileGroupId? _indoor;
    private long _doorsRevision = -1;
    private long _questRevision = -1;
    private OfflineQuestSession? Quests { get; init; }
    private OfflineSectorPopulation? _population;
    private IReadOnlyDictionary<SectorCoord, Sector> _loadedSectors = new Dictionary<SectorCoord, Sector>();
    public Func<ushort>? PopulationHeroLevel { get; set; }
    public bool IsNetwork => false;
    public bool IsCurrentSession => true;
    public long Revision { get; private set; }
    public SacredOfflineObjectWorld(IGameplayResourceCatalog resources, WorldDoorStateLayer doorStates)
    {
        (_resources, _doorStates) = (resources, doorStates);
        Objects = new ReadOnlyDictionary<uint, GameplayWorldObject>(_objects);
    }
    public static IGameplayObjectWorld Create(IGameplayResourceCatalog resources, SacredWorldArchive archive) =>
        new SacredOfflineObjectWorld(resources, new WorldDoorStateLayer(archive.ObjectScript.InitialDoors)) { Archive = archive };
    public static SacredOfflineObjectWorld Create(IGameplayResourceCatalog resources, SacredWorldArchive archive,
        GameResStore text, Action<string> log)
    {
        var doors = new WorldDoorStateLayer(archive.ObjectScript.InitialDoors);
        return new(resources, doors)
        {
            Archive = archive,
            Quests = archive.CampaignInfo is { } campaign
                ? new(campaign.ScriptProgram ?? Sacred.Assets.GameBin.SacredCampaignProgram.Load(campaign.Files),
                    text, resources.GetItem, archive.ObjectScript, doors, log) : null
        };
    }
    public IReadOnlyDictionary<uint, GameplayWorldObject> Objects { get; }
    public IReadOnlyDictionary<uint, GoldWorldTriggerState> Triggers =>
        FrozenDictionary<uint, GoldWorldTriggerState>.Empty;
    public WorldDoorStateLayer DoorStates => _doorStates;
    public string InteractionStatus { get; private set; } = "offline";
    public System.Numerics.Vector2? MainQuestTarget => Quests?.MainTarget(_objects.Values);
    public bool IsQuestTarget(GameplayWorldObject obj) => Quests?.IsTarget(obj) == true;
    public void OnCreatureDefeated(GameplayWorldObject obj)
    {
        if (obj.Placement.ScriptDeathCallback is { } callback) Quests?.InvokeObjectCallback(callback, _objects.Values);
    }

    public string DescribeQuest(int number) => Quests?.Describe(number) ?? "No local campaign quests are loaded.";
    public string EnterQuest(int number)
    {
        if (Quests is null) return "No local campaign quests are loaded.";
        return Quests.Enter(number, _objects.Values) ? Quests.Describe(number) : Quests.Status;
    }

    public void Update(VisibleWorld visibleWorld, IndoorTileGroup? indoorGroup)
    {
        var questRevision = Quests?.Revision ?? 0;
        if (_visible is not null && _sectors.SequenceEqual(visibleWorld.Sectors) && _indoor == indoorGroup?.Id &&
            _doorsRevision == _doorStates.Revision && _questRevision == questRevision) return;
        _visible = visibleWorld; _indoor = indoorGroup?.Id; _doorsRevision = _doorStates.Revision;
        _questRevision = questRevision;
        _sectors = visibleWorld.Sectors.ToArray();
        _loadedSectors = _sectors.ToDictionary(sector => sector.Coord);
        if (Archive is { } archive)
            _population ??= new(archive, _resources, _doorStates, () => PopulationHeroLevel?.Invoke() ?? 1);
        _objects.Clear();
        var keys = new HashSet<(uint Type, int X, int Y, byte Surface)>();
        var groups = visibleWorld.Sectors.SelectMany(sector => sector.IndoorTileGroups.Groups).DistinctBy(group => group.Id).ToArray();
        foreach (var placement in visibleWorld.Sectors.SelectMany(Placements)
                     .OrderByDescending(obj => obj.PreciseWorldPosition.HasValue)
                     .Concat(visibleWorld.Sectors.SelectMany(sector => sector.StaticObjects.Objects)))
        {
            if (Quests?.IsRetired(placement.StaticId) == true) continue;
            var scripted = placement.ScriptSurfaceLevel.HasValue;
            if (_resources.GetItem(placement.TypeId) is not { } item || string.IsNullOrWhiteSpace(item.ModelName)) continue;
            var prop = GameplayObjectPlacement.IsModelProp(item);
            if ((!scripted && !prop) || (placement.ScriptSurfaceLevel is > 0 && indoorGroup is null) ||
                !WorldObjectSurfaceVisibility.IsModelVisible(placement, groups, indoorGroup, item.ModelDesc.Category) ||
                !item.ModelDesc.IsCreature && !keys.Add((placement.TypeId, placement.TileWorldX, placement.TileWorldY, placement.ScriptSurfaceLevel ?? 0))) continue;
            var activated = placement.DoorTriggerId is { } trigger ? _doorStates.IsOpen(trigger) : _activated.GetValueOrDefault(placement.StaticId);
            _objects.TryAdd(placement.StaticId, scripted
                ? GameplayObjectPlacement.FromInitialScript(placement, item, activated,
                    pivot => WorldElevationSampler.HeightAt(_sectors, pivot,
                        placement.ScriptSurfaceLevel == 0 && item.ModelDesc.Category == SacredItemCategory.Door ? null : indoorGroup),
                    presentationOnly: !prop)
                : GameplayObjectPlacement.FromAuthored(placement, item, activated));
        }
        Revision++;
    }

    private IEnumerable<StaticWorldObject> Placements(Sector sector)
    {
        foreach (var placement in Archive?.GetAuthoredObjectPresentations(sector) ?? sector.WorldObjects.Objects) yield return placement;
        if (_population is { } population)
            foreach (var creature in population.Get(sector, _loadedSectors)) yield return creature;
        if (Quests is null || Archive is null) yield break;
        foreach (var spawn in Quests.Spawns(sector.Coord))
            yield return Archive.ProjectQuestPlacement(sector, spawn.Placement, spawn.Quest);
    }

    public bool RequestInteraction(uint reference, GameplayInteractionContext context)
    {
        if (!_objects.TryGetValue(reference, out var obj) || !obj.CanInteract || !context.InReach) return false;
        if (obj.Placement.ScriptUseCallback is { } script && Quests is not null)
        {
            Quests.InvokeObjectCallback(script, _objects.Values);
            InteractionStatus = Quests.Status;
            return true;
        }
        if (obj.IsActivated ? !context.CanReset : !context.CanActivate)
        { InteractionStatus = "original motion is unavailable"; return true; }
        if (obj.Definition.ModelDesc.Category == SacredItemCategory.Door && obj.Placement.DoorTriggerId is null)
        { InteractionStatus = "door has no authored trigger"; return true; }
        if (obj.Placement.DoorTriggerId is { } trigger)
        {
            if (_doorStates.IsLocked(trigger)) { InteractionStatus = "door is locked"; return true; }
            if (obj.IsActivated && _doorStates.WouldOverlap(trigger, context.ActorPosition, WorldCollisionResolver.CharacterRadius, context.Surface)) return true;
            if (!_doorStates.TrySetOpen(trigger, !obj.IsActivated)) return true;
        }
        else
        {
            _activated[reference] = !obj.IsActivated;
        }
        _visible = null;
        InteractionStatus = $"object {reference}, {(obj.IsActivated ? "reset" : "activate")}";
        foreach (var pair in _objects.ToArray())
            if (pair.Key == reference || obj.Placement.DoorTriggerId is { } linked && pair.Value.Placement.DoorTriggerId == linked)
                _objects[pair.Key] = pair.Value with { IsActivated = !obj.IsActivated };
        Revision++;
        return true;
    }
    public void Dispose() { _objects.Clear(); _activated.Clear(); }
}
