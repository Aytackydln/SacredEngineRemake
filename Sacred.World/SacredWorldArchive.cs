using Sacred.Assets.World.Floor;
using Sacred.Assets.World.Static;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.Core.World.Stairs;
using Sacred.World.Objects;
using Sacred.World.Particles;
using Sacred.World.Portals;

namespace Sacred.World;

public sealed class SacredWorldArchive : IDisposable
{
    private readonly FloorPakArchive _floorPak;
    private readonly StaticPakArchive _staticPak;
    private readonly WldxLoader _wldxLoader;
    private readonly WorldArchiveSectorIndex _index;
    private readonly WorldSectorLoadCache _sectors;
    private readonly WorldScriptObjectProjection _scriptObjects;
    private bool _disposed;

    private SacredWorldArchive(byte[] keyxData, FileStream wldxStream, FloorPakArchive floorPak, StaticPakArchive staticPak,
        SacredStairsMap stairsMap, WorldParticleScriptIndex particleScript, WorldObjectScriptIndex objectScript)
    {
        _floorPak = floorPak;
        _staticPak = staticPak;
        _wldxLoader = new(wldxStream);
        StairsMap = stairsMap;
        ParticleScript = particleScript;
        ObjectScript = objectScript;
        _index = new(keyxData);
        _scriptObjects = new(objectScript);
        var decoder = new WorldSectorDecoder(new(floorPak), new(staticPak), _scriptObjects, new(staticPak), stairsMap);
        _sectors = new(_wldxLoader, decoder);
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

    public SectorCoord StartSector => _index.StartSector;
    public SacredStairsMap StairsMap { get; }
    public WorldParticleScriptIndex ParticleScript { get; }
    public WorldObjectScriptIndex ObjectScript { get; }
    public WorldPortalScriptIndex Portals { get; internal set; } = WorldPortalScriptIndex.Empty;
    public WorldCampaignInfo? CampaignInfo { get; internal set; }

    internal StaticObjectRecord? ReadStaticRecord(uint id) => _staticPak.Get(id);
    public IReadOnlyList<SectorCoord> SectorCoordinates => _index.SectorCoordinates;
    public bool TryGetSectorCoordinate(uint id, out SectorCoord coord) => _index.TryGetSectorCoordinate(id, out coord);
    internal bool TryGetSectorId(SectorCoord coord, out uint id) => _index.TryGetSectorId(coord, out id);
    public Task<Sector?> TryLoadSectorById(uint id) => _index.TryGetSectorCoordinate(id, out var coord)
        ? TryLoadSector(coord) : Task.FromResult<Sector?>(null);

    /// <summary>Releases decoded sector data between offline batches. No sector loads may be in flight.</summary>
    public void ClearLoadedSectorCache() => _sectors.Clear();

    public WorldZone GetZone(float worldX, float worldY) => _index.GetZone(ToSectorCoordinate(worldX, worldY));
    public bool TryGetMinimapTextureName(SectorCoord coord, out string textureName) => _index.TryGetMinimapTextureName(coord, out textureName);

    /// <summary>Reads the authored KEYX environment region without loading sector geometry.</summary>
    public byte? GetRegion(float worldX, float worldY) => GetEnvironment(ToSectorCoordinate(worldX, worldY))?.Region;

    /// <summary>Original KEYX weather and population data without loading geometry.</summary>
    public SectorEnvironmentLayout? GetEnvironment(SectorCoord coord) =>
        _index.TryGetEntry(coord, out var entry) ? entry.Environment : null;

    private static SectorCoord ToSectorCoordinate(float worldX, float worldY) =>
        new((int)MathF.Floor(worldX / Sector.TileCount), (int)MathF.Floor(worldY / Sector.TileCount));

    public async Task<Sector?> TryLoadSector(SectorCoord coord)
    {
        if (!_index.TryGetEntry(coord, out var entry))
            return null;

        return await _sectors.LoadAsync(coord, entry).ConfigureAwait(false);
    }

    internal IEnumerable<StaticWorldObject> GetSectorObjectPresentations(Sector sector) =>
        _scriptObjects.GetSectorObjectPresentations(sector);

    public IEnumerable<StaticWorldObject> GetAuthoredObjectPresentations(Sector sector) =>
        _scriptObjects.GetAuthoredObjectPresentations(sector);

    public StaticWorldObject ProjectQuestPlacement(Sector sector, WorldObjectScriptPlacement placement, int? questNumber) =>
        _scriptObjects.ProjectQuestPlacement(sector, placement, questNumber);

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
