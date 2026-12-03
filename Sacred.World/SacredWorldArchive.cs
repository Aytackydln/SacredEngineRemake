using Sacred.Assets.World.Floor;
using Sacred.Assets.World.Static;
using Sacred.Core.World;
using Sacred.Core.World.Elevation;
using Sacred.Core.World.Lighting;
using Sacred.Core.World.Pathing;
using Sacred.Core.World.Sector;
using Sacred.Core.World.Stairs;
using Sacred.World.Objects;
using Sacred.World.Particles;
using Sacred.World.Portals;

namespace Sacred.World;

public sealed class SacredWorldArchive : IDisposable
{
    private const int SectorW = Sector.TileCount;
    private const int SectorH = Sector.TileCount;

    private const int KeyxAbsoluteBias = 0x19;
    private const int FloorChainMaxDepth = 128;
    private const int StaticChainMaxDepth = 4096;
    private static readonly SectorCoord BellevueSector = new(52, 38);

    private readonly FloorPakArchive _floorPak;
    private readonly StaticPakArchive _staticPak;
    internal StaticObjectRecord? ReadStaticRecord(uint id) => _staticPak.Get(id);
    private readonly WldxLoader _wldxLoader;
    private readonly Dictionary<uint, KeyxSectorRecord> _entriesById = new();
    private readonly Dictionary<SectorCoord, uint> _sectorIdByGrid = new();
    private readonly Dictionary<uint, SectorCoord> _sectorGridById = new();

    private readonly Dictionary<SectorCoord, Task<Sector>> _sectorLoadTasks = new();
    private readonly Dictionary<SectorCoord, Sector> _loadedSectors = new();
    private readonly List<IndoorTileGroup> _loadedIndoorGroups = [];
    private readonly object _sectorLoadTaskLock = new();
    private readonly object _sectorLoadLock = new();
    private bool _disposed;
    private WorldZoneMap _zoneMap = null!;

    public SectorCoord StartSector { get; private set; }
    public SacredStairsMap StairsMap { get; }
    public WorldParticleScriptIndex ParticleScript { get; }
    public WorldObjectScriptIndex ObjectScript { get; }
    public WorldPortalScriptIndex Portals { get; internal set; } = WorldPortalScriptIndex.Empty;
    public WorldCampaignInfo? CampaignInfo { get; internal set; }
    public IReadOnlyList<SectorCoord> SectorCoordinates => _sectorIdByGrid.Keys.OrderBy(c => c.Y).ThenBy(c => c.X).ToArray();
    public bool TryGetSectorCoordinate(uint id, out SectorCoord coord) => _sectorGridById.TryGetValue(id, out coord);
    internal bool TryGetSectorId(SectorCoord coord, out uint id) => _sectorIdByGrid.TryGetValue(coord, out id);
    public Task<Sector?> TryLoadSectorById(uint id) => _sectorGridById.TryGetValue(id, out var coord)
        ? TryLoadSector(coord) : Task.FromResult<Sector?>(null);

    /// <summary>Releases decoded sector data between offline batches. No sector loads may be in flight.</summary>
    public void ClearLoadedSectorCache()
    {
        lock (_sectorLoadTaskLock)
        {
            if (_sectorLoadTasks.Values.Any(task => !task.IsCompleted))
                throw new InvalidOperationException("Wait for sector loads before clearing the sector cache.");
            lock (_sectorLoadLock)
            {
                _sectorLoadTasks.Clear();
                _loadedSectors.Clear();
                _loadedIndoorGroups.Clear();
            }
        }
    }

    public WorldZone GetZone(float worldX, float worldY) =>
        _zoneMap.GetZone(new SectorCoord(
            (int)MathF.Floor(worldX / SectorW),
            (int)MathF.Floor(worldY / SectorH)));

    public bool TryGetMinimapTextureName(SectorCoord coord, out string textureName)
    {
        if (!_sectorIdByGrid.ContainsKey(coord))
        {
            textureName = string.Empty;
            return false;
        }

        textureName = $"MINIMAP{coord.X:D3}{coord.Y:D3}.TGA";
        return true;
    }

    /// <summary>Reads the authored KEYX environment region without loading sector geometry.</summary>
    public byte? GetRegion(float worldX, float worldY)
    {
        var coord = new SectorCoord((int)MathF.Floor(worldX / SectorW), (int)MathF.Floor(worldY / SectorH));
        return _sectorIdByGrid.TryGetValue(coord, out var id) ? _entriesById[id].Environment.Region : null;
    }

    /// <summary>Original KEYX weather and population data without loading geometry.</summary>
    public SectorEnvironmentLayout? GetEnvironment(SectorCoord coord) =>
        _sectorIdByGrid.TryGetValue(coord, out var id) ? _entriesById[id].Environment : null;

    private SacredWorldArchive(
        byte[] keyxData,
        FileStream wldxStream,
        FloorPakArchive floorPak,
        StaticPakArchive staticPak,
        SacredStairsMap stairsMap,
        WorldParticleScriptIndex particleScript,
        WorldObjectScriptIndex objectScript)
    {
        _floorPak = floorPak;
        _staticPak = staticPak;
        _wldxLoader = new WldxLoader(wldxStream);
        StairsMap = stairsMap;
        ParticleScript = particleScript;
        ObjectScript = objectScript;
        LoadKeyx(keyxData);
        StartSector = _sectorIdByGrid.ContainsKey(BellevueSector)
            ? BellevueSector
            : FirstSectorOrZero();
    }

    internal static SacredWorldArchive Create(
        byte[] keyxData,
        FileStream wldxStream,
        FloorPakArchive floorPak,
        StaticPakArchive staticPak,
        SacredStairsMap stairsMap,
        WorldParticleScriptIndex? particleScript = null, WorldObjectScriptIndex? objectScript = null) =>
        new(keyxData, wldxStream, floorPak, staticPak, stairsMap,
            particleScript ?? WorldParticleScriptIndex.Empty, objectScript ?? WorldObjectScriptIndex.Empty);

    public async Task<Sector?> TryLoadSector(SectorCoord coord)
    {
        if (!_sectorIdByGrid.TryGetValue(coord, out var sectorId))
            return null;

        Task<Sector> loadTask;
        lock (_sectorLoadTaskLock)
        {
            if (!_sectorLoadTasks.TryGetValue(coord, out loadTask!))
            {
                var entry = _entriesById[sectorId];
                loadTask = Task.Run(() => LoadSector(coord, sectorId, entry));
                _sectorLoadTasks.Add(coord, loadTask);
            }
        }

        return await loadTask.ConfigureAwait(false);
    }

    private Sector LoadSector(SectorCoord coord, uint sectorId, KeyxSectorRecord entry)
    {
        lock (_sectorLoadLock)
        {
            var payload = _wldxLoader.LoadSector(sectorId, entry);
            var sector = CreateSector(coord, entry, payload.OutdoorTiles);
            LoadIndoorTileGroups(sector.IndoorTileGroups, coord, payload.IndoorGroups, sector.StaticObjects.Objects);
            AssociateLoadedIndoorGroups(sector);
            if (payload.IndoorGroups.Count > 0)
                Console.WriteLine($"Sector loaded: {coord.X},{coord.Y}, indoor groups={payload.IndoorGroups.Count}.");
            if (sector.WorldObjects.Count > 0)
                Console.WriteLine($"Sector loaded: {coord.X},{coord.Y}, world objects={sector.WorldObjects.Count}.");
            return sector;
        }
    }

    private void AssociateLoadedIndoorGroups(Sector newlyLoadedSector)
    {
        foreach (var group in _loadedIndoorGroups)
            if (Intersects(group, newlyLoadedSector.Coord))
                newlyLoadedSector.IndoorTileGroups.Add(group);

        foreach (var group in newlyLoadedSector.IndoorTileGroups.Groups)
        {
            if (_loadedIndoorGroups.All(existing => existing.Id != group.Id))
                _loadedIndoorGroups.Add(group);
            foreach (var loadedSector in _loadedSectors.Values)
                if (Intersects(group, loadedSector.Coord))
                    loadedSector.IndoorTileGroups.Add(group);
        }

        _loadedSectors[newlyLoadedSector.Coord] = newlyLoadedSector;
    }

    private static bool Intersects(IndoorTileGroup group, SectorCoord coord) =>
        group.WorldX < (coord.X + 1) * SectorW && group.WorldX + group.Width > coord.X * SectorW &&
        group.WorldY < (coord.Y + 1) * SectorH && group.WorldY + group.Height > coord.Y * SectorH;

    private Sector CreateSector(SectorCoord coord, KeyxSectorRecord entry, byte[] tiles)
    {
        var ground = new TileLayer(SectorW, SectorH);
        var floorOverlays = new FloorOverlayLayer(SectorW, SectorH);
        var liquidSurfaces = new LiquidSurfaceLayer();
        var staticObjects = new StaticObjectLayer();
        var worldObjects = new WorldObjectLayer();
        var stairsCells = new StairsCellLayer();
        var indoorTileGroups = new IndoorTileGroupLayer();
        var pathing = new WorldPathingLayer(SectorW, SectorH);
        var indoorAnchors = new IndoorAnchorLayer(SectorW, SectorH);
        var anchorDeltas = new TileAnchorDeltaLayer(SectorW, SectorH);
        var staticHeads = new TileStaticChainLayer(SectorW, SectorH);
        var visualElevation = new TerrainVisualElevationLayer(SectorW, SectorH);
        var elevation = new TerrainElevationLayer(SectorW, SectorH);
        var bakedLight = new TerrainBakedLightLayer(SectorW, SectorH);
        var staticTileVisits = new List<StaticTileVisit>();
        var worldObjectTileVisits = new List<StaticTileVisit>();
        for (var y = 0; y < SectorH; y++)
        for (var x = 0; x < SectorW; x++)
        {
                var tileOffset = (y * SectorW + x) * WldxTileRecord.Size;
                var tile = WldxTileRecord.FromBytes(tiles.AsSpan(tileOffset, WldxTileRecord.Size));
                ground[x, y] = tile.GroundTileId;
                pathing[x, y] = new WorldPathTile(tile.PathFlags, tile.Properties);
                anchorDeltas[x, y] = (tile.IndoorAnchorDeltaX, tile.IndoorAnchorDeltaY);
                staticHeads[x, y] = tile.StaticChainHeadId;
                if (tile.PathFlags.HasFlag(WorldPathFlags.Indoor))
                    indoorAnchors[x, y] = (coord.X * SectorW + x + tile.IndoorAnchorDeltaX,
                        coord.Y * SectorH + y + tile.IndoorAnchorDeltaY);
                visualElevation[x, y] = new TerrainVisualElevationTile(
                    tile.VisualElevationLeft,
                    tile.VisualElevationTop,
                    tile.VisualElevationRight,
                    tile.VisualElevationBottom);
                elevation[x, y] = new TerrainElevationTile(
                    tile.ElevationNorthWest,
                    tile.ElevationNorthEast,
                    tile.ElevationSouthWest,
                    tile.ElevationSouthEast);
                bakedLight[x, y] = new TerrainBakedLightTile(
                    tile.BakedBrightnessNorthWest,
                    tile.BakedBrightnessNorthEast,
                    tile.BakedBrightnessSouthWest,
                    tile.BakedBrightnessSouthEast);
                if (tile.StaticChainHeadId != 0)
                {
                    var worldX = coord.X * SectorW + x;
                    var worldY = coord.Y * SectorH + y;
                    staticTileVisits.Add(new StaticTileVisit(worldX + worldY, worldY, worldX, tile.StaticChainHeadId)
                    {
                        IndoorAnchor = tile.PathFlags.HasFlag(WorldPathFlags.Indoor)
                            ? (worldX + tile.IndoorAnchorDeltaX, worldY + tile.IndoorAnchorDeltaY)
                            : null
                    });
                }

                if (tile.WorldObjectChainHeadId != 0)
                {
                    var worldX = coord.X * SectorW + x;
                    var worldY = coord.Y * SectorH + y;
                    worldObjectTileVisits.Add(new StaticTileVisit(worldX + worldY, worldY, worldX, tile.WorldObjectChainHeadId)
                    {
                        IndoorAnchor = tile.PathFlags.HasFlag(WorldPathFlags.Indoor)
                            ? (worldX + tile.IndoorAnchorDeltaX, worldY + tile.IndoorAnchorDeltaY)
                            : null
                    });
                }

                LoadFloorOverlayChain(floorOverlays, x, y, tile.FloorChainHeadId);
                LoadLiquidSurface(liquidSurfaces, x, y, tile, entry);
        }

        LoadStaticObjectChains(staticObjects, staticTileVisits);
        LoadStaticObjectChains(worldObjects, worldObjectTileVisits);
        LoadScriptWorldObjects(worldObjects, coord, indoorAnchors);
        LoadStairsCells(stairsCells, coord);
        return new Sector(
            coord,
            entry.EnvironmentFlags,
            ground,
            floorOverlays,
            liquidSurfaces,
            staticObjects,
            worldObjects,
            stairsCells,
            indoorTileGroups,
            pathing,
            visualElevation,
            elevation,
            bakedLight) { IndoorAnchors = indoorAnchors, TileAnchorDeltas = anchorDeltas, StaticChainHeads = staticHeads };
    }

    private void LoadScriptWorldObjects(WorldObjectLayer worldObjects, SectorCoord coord,
        IndoorAnchorLayer indoorAnchors)
    {
        foreach (var placement in ObjectScript.GetPlacements(coord))
            worldObjects.Add(CreateScriptWorldObject(placement, coord, indoorAnchors, worldObjects.Count));
    }

    internal IEnumerable<StaticWorldObject> GetSectorObjectPresentations(Sector sector) =>
        ObjectScript.GetSectorPresentations(sector.Coord)
            .Select((placement, index) => CreateScriptWorldObject(placement, sector.Coord, sector.IndoorAnchors, index));

    public IEnumerable<StaticWorldObject> GetAuthoredObjectPresentations(Sector sector) =>
        sector.WorldObjects.Objects.Concat(GetSectorObjectPresentations(sector));

    public StaticWorldObject ProjectQuestPlacement(Sector sector, WorldObjectScriptPlacement placement, int? questNumber) =>
        CreateScriptWorldObject(placement, sector.Coord, sector.IndoorAnchors, 0) with { ScriptQuestNumber = questNumber };

    private static StaticWorldObject CreateScriptWorldObject(WorldObjectScriptPlacement placement, SectorCoord coord,
        IndoorAnchorLayer? indoorAnchors, int order) =>
        new StaticWorldObject(
                0x80000000u | placement.ScriptOffset, placement.TypeId, StaticObjectFlags.None, 0,
                0, 0, 0, 1, (byte)Math.Clamp(placement.WorldZ, 0, byte.MaxValue),
                0, 0, 0, 0, 0, 0, placement.WorldY, placement.WorldX, 0, order)
                {
                    PreciseWorldPosition = placement.PreciseWorldPosition,
                    UsesTileCellPosition = placement.UsesTileCellPosition,
                    ScriptFacingDegrees = placement.FacingDegrees,
                    ScriptEquipmentTypes = placement.EquipmentTypes,
                    ScriptCreatureLevel = placement.CreatureLevel,
                    ScriptCreatureAssignedLevel = placement.CreatureAssignedLevel,
                    ScriptCreatureAggression = placement.CreatureAggression,
                    ScriptCreatureBehavior = placement.CreatureBehavior,
                    ScriptNpcOverheads = placement.NpcOverheads,
                    ScriptName = placement.ScriptName,
                    ScriptDeathCallback = placement.DeathCallback,
                    ScriptUseCallback = placement.UseCallback,
                    DoorTriggerId = placement.Door?.Id,
                    IndoorAnchor = indoorAnchors?[placement.WorldX - coord.X * SectorW,
                        placement.WorldY - coord.Y * SectorH],
                    ScriptSurfaceLevel = (byte)Math.Clamp(placement.WorldZ, 0, byte.MaxValue)
                };
    private void LoadIndoorTileGroups(IndoorTileGroupLayer layer,
        SectorCoord ownerCoord,
        IReadOnlyList<WldxIndoorGroupPayload> payloads, IReadOnlyList<StaticWorldObject> staticObjects)
    {
        for (var groupIndex = 0; groupIndex < payloads.Count; groupIndex++)
        {
            var payload = payloads[groupIndex];
            var pathing = new WorldPathingLayer(payload.Width, payload.Height);
            var presence = new IndoorTilePresenceLayer(payload.Width, payload.Height);
            var elevation = new TerrainElevationLayer(payload.Width, payload.Height);
            var triggers = new List<IndoorTriggerTile>();

            for (var localY = 0; localY < payload.Height; localY++)
            for (var localX = 0; localX < payload.Width; localX++)
            {
                var tileOffset = (localY * payload.Width + localX) * WldxTileRecord.Size;
                var tileBytes = payload.Tiles.AsSpan(tileOffset, WldxTileRecord.Size);
                var tile = WldxTileRecord.FromBytes(tileBytes);
                var pathTile = new WorldPathTile(tile.PathFlags, tile.Properties);
                pathing[localX, localY] = pathTile;
                presence[localX, localY] = WldxTileRecord.HasAuthoredData(tileBytes);
                elevation[localX, localY] = new TerrainElevationTile(tile.ElevationNorthWest,
                    tile.ElevationNorthEast, tile.ElevationSouthWest, tile.ElevationSouthEast);

                // Indoor doors and stairs can omit the runtime Trigger flag.
                if (pathTile.IsEntrance || pathTile.Properties.SurfaceLevelDelta != 0 ||
                    tile.PathFlags.HasFlag(WorldPathFlags.Trigger))
                {
                    triggers.Add(new IndoorTriggerTile(
                        payload.WorldX + localX,
                        payload.WorldY + localY,
                        pathing[localX, localY])
                    {
                        DestinationDeltaX = tile.IndoorAnchorDeltaX,
                        DestinationDeltaY = tile.IndoorAnchorDeltaY
                    });
                }
            }

            byte surfaceLevel = 1;
            for (var previousIndex = 0; previousIndex < groupIndex; previousIndex++)
            {
                var previous = payloads[previousIndex];
                if (previous.WorldX == payload.WorldX && previous.WorldY == payload.WorldY &&
                    previous.Width == payload.Width && previous.Height == payload.Height)
                {
                    surfaceLevel++;
                }
            }

            var surface = WorldIndoorSurfaceResolver.ResolveFloor(_staticPak, staticObjects, payload, groupIndex + 1);
            layer.Add(new IndoorTileGroup(
                new IndoorTileGroupId(ownerCoord, groupIndex),
                payload.WorldX,
                payload.WorldY,
                payload.Width,
                payload.Height,
                payload.Kind,
                surface?.Level ?? surfaceLevel,
                pathing,
                presence,
                triggers)
            {
                Elevation = elevation,
                BaseHeight = surface?.Height ?? 0,
                BuildingAnchor = surface?.Anchor
            });
        }
    }

    private void LoadStairsCells(StairsCellLayer layer, SectorCoord coord)
    {
        var worldX = coord.X * SectorW;
        var worldY = coord.Y * SectorH;
        foreach (var cell in StairsMap.EnumerateCells(worldX, worldY, SectorW, SectorH))
            layer.Add(cell);
    }

    private void LoadFloorOverlayChain(FloorOverlayLayer floorOverlays, int x, int y, uint floorId)
    {
        HashSet<uint>? seen = null;
        var depth = 0;
        while (floorId != 0 && depth < FloorChainMaxDepth)
        {
            seen ??= [];
            if (!seen.Add(floorId))
                break;

            var record = _floorPak.Get(floorId);
            if (record is null)
                break;

            if (record.Value.PrimaryTileId != 0)
            {
                floorOverlays.Add(x, y, new FloorOverlay(
                    record.Value.Unknown0,
                    record.Value.TileOrBlendRef,
                    record.Value.PrimaryTileId,
                    record.Value.SecondaryTileId,
                    record.Value.Unknown8,
                    depth));
            }

            floorId = record.Value.NextFloorId;
            depth++;
        }
    }

    private void LoadStaticObjectChains(StaticObjectLayer staticObjects, List<StaticTileVisit> staticTileVisits)
    {
        LoadObjectChains(staticObjects.Add, () => staticObjects.Count, staticTileVisits);
    }

    private void LoadStaticObjectChains(WorldObjectLayer worldObjects, List<StaticTileVisit> staticTileVisits)
    {
        LoadObjectChains(worldObjects.Add, () => worldObjects.Count, staticTileVisits);
    }

    private void LoadObjectChains(
        Action<StaticWorldObject> addObject,
        Func<int> getInsertionOrder,
        List<StaticTileVisit> staticTileVisits)
    {
        staticTileVisits.Sort(static (left, right) =>
        {
            var depth = left.Depth.CompareTo(right.Depth);
            if (depth != 0)
                return depth;

            // Native drawLine walks left to right on a diagonal (tile index -= 63).
            return left.WorldX.CompareTo(right.WorldX);
        });

        var reached = new HashSet<uint>();
        foreach (var visit in staticTileVisits)
        {
            var localSeen = new HashSet<uint>();
            var staticId = visit.StaticHeadId;
            var depth = 0;
            while (staticId != 0 && depth < StaticChainMaxDepth)
            {
                if (!localSeen.Add(staticId))
                    break;

                var record = _staticPak.Get(staticId);
                if (record is null)
                    break;

                if (!reached.Add(staticId))
                    break;

                addObject(new StaticWorldObject(
                    staticId,
                    record.Value.TypeId,
                    record.Value.Flags,
                    record.Value.SectorId,
                    record.Value.ProjectedX,
                    record.Value.ProjectedY,
                    record.Value.NextStaticId,
                    record.Value.SurfaceVisibilityState,
                    record.Value.HeightLevelId,
                    record.Value.SpriteParam2E,
                    record.Value.SpriteParam2F,
                    record.Value.OrientationOrFrame,
                    record.Value.AnimationFrameDurationTicks,
                    record.Value.AnimationFrameCount,
                    visit.Depth,
                    visit.WorldY,
                    visit.WorldX,
                    depth,
                    getInsertionOrder())
                {
                    IndoorAnchor = visit.IndoorAnchor,
                    GeometricHeightLayer = record.Value.GeometricHeightLayer
                });

                staticId = record.Value.NextStaticId;
                depth++;
            }
        }
    }

    private static void LoadLiquidSurface(
        LiquidSurfaceLayer liquidSurfaces,
        int x,
        int y,
        WldxTileRecord tile,
        KeyxSectorRecord entry)
    {
        if (!tile.Properties.IsLiquid)
            return;

        var styleId = tile.Properties.TerrainSurface switch
        {
            WldxTerrainSurface.LiquidA => entry.LiquidStyleA,
            WldxTerrainSurface.LiquidB => entry.LiquidStyleB,
            _ => throw new InvalidOperationException("A non-liquid WLDX tile reached liquid loading."),
        };
        liquidSurfaces.Add(new LiquidSurface(
            x,
            y,
            tile.Properties,
            styleId,
            tile.VisualElevationLeft,
            tile.VisualElevationTop,
            tile.VisualElevationRight,
            tile.VisualElevationBottom));
    }

    private void LoadKeyx(byte[] data)
    {
        if (data.Length < KeyxSectorRecord.FileHeaderSize)
            throw new InvalidDataException("sectors.keyx is too small to contain a header.");

        var count = ReadEntryCount(data);
        var rawEntries = new List<KeyxSectorRecord>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = KeyxSectorRecord.FileHeaderSize + i * KeyxSectorRecord.Size;
            if (offset + KeyxSectorRecord.Size > data.Length)
                break;

            rawEntries.Add(KeyxSectorRecord.FromBytes(data.AsSpan(offset, KeyxSectorRecord.Size)));
        }

        var scale = InferKeyxPositionScale(rawEntries);
        foreach (var entry in rawEntries)
        {
            var originX = RoundToSectorOrigin((entry.RawX + KeyxAbsoluteBias) * scale);
            var originY = RoundToSectorOrigin((entry.RawY + KeyxAbsoluteBias) * scale);
            var coord = new SectorCoord(originX / SectorW, originY / SectorH);

            _entriesById[entry.Id] = entry;
            _sectorIdByGrid[coord] = entry.Id;
            _sectorGridById[entry.Id] = coord;
        }

        _zoneMap = new WorldZoneMap(_sectorIdByGrid.Select(pair =>
            new KeyValuePair<SectorCoord, WorldZone>(pair.Key, _entriesById[pair.Value].Zone)));
        Console.WriteLine(
            $"World zones loaded: outdoors={_zoneMap.OutdoorSectorCount} sectors, caves={_zoneMap.CaveSectorCount} sectors.");
    }

    private static int ReadEntryCount(byte[] data)
    {
        var count32 = BitConverter.ToUInt32(data, 4);
        var count16 = BitConverter.ToUInt16(data, 4);
        var maxCount = Math.Max(0, (data.Length - KeyxSectorRecord.FileHeaderSize) / KeyxSectorRecord.Size);
        if (count32 <= maxCount)
            return (int)count32;
        if (count16 <= maxCount)
            return count16;

        throw new InvalidDataException($"Cannot determine sectors.keyx entry count. count16={count16}, count32={count32}, max={maxCount}");
    }

    private static float InferKeyxPositionScale(List<KeyxSectorRecord> entries)
    {
        var diffs = new List<int>();
        CollectDiffs(entries, static entry => entry.RawX, diffs);
        CollectDiffs(entries, static entry => entry.RawY, diffs);
        if (diffs.Count == 0)
            throw new InvalidDataException("Cannot infer KEYX absolute-position scale from sector positions.");

        var min = diffs[0];
        foreach (var diff in diffs)
            if (diff < min)
                min = diff;

        return SectorW / (float)min;
    }

    private static void CollectDiffs(
        List<KeyxSectorRecord> entries,
        Func<KeyxSectorRecord, int> selectValue,
        List<int> diffs)
    {
        var values = new SortedSet<int>();
        foreach (var entry in entries)
            values.Add(selectValue(entry));

        int? previous = null;
        foreach (var value in values)
        {
            if (previous is { } p && value > p)
                diffs.Add(value - p);
            previous = value;
        }
    }

    private static int RoundToSectorOrigin(float value) =>
        (int)MathF.Round(value / SectorW) * SectorW;

    private SectorCoord FirstSectorOrZero()
    {
        foreach (var coord in _sectorIdByGrid.Keys)
            return coord;

        return new SectorCoord(3200, 2600);
    }

    private readonly record struct StaticTileVisit(int Depth, int WorldY, int WorldX, uint StaticHeadId)
    {
        public (int X, int Y)? IndoorAnchor { get; init; }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _wldxLoader.Dispose();
        _floorPak.Dispose();
        _staticPak.Dispose();
    }
}
