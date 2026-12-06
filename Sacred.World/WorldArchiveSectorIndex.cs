using Sacred.Core.World;
using Sacred.Core.World.Sector;

namespace Sacred.World;

/// <summary>Indexes authored KEYX coordinates and environment without loading geometry.</summary>
internal sealed class WorldArchiveSectorIndex
{
    private const int SectorW = Sector.TileCount;
    private const int SectorH = Sector.TileCount;

    private const int KeyxAbsoluteBias = 0x19;
    private static readonly SectorCoord BellevueSector = new(52, 38);

    private readonly Dictionary<uint, KeyxSectorRecord> _entriesById = new();
    private readonly Dictionary<SectorCoord, uint> _sectorIdByGrid = new();
    private readonly Dictionary<uint, SectorCoord> _sectorGridById = new();

    private readonly WorldZoneMap _zoneMap;

    public WorldArchiveSectorIndex(byte[] data)
    {
        _zoneMap = LoadKeyx(data);
        StartSector = _sectorIdByGrid.ContainsKey(BellevueSector) ? BellevueSector : FirstSectorOrZero();
    }

    public SectorCoord StartSector { get; }

    public IReadOnlyList<SectorCoord> SectorCoordinates => _sectorIdByGrid.Keys.OrderBy(c => c.Y).ThenBy(c => c.X).ToArray();
    public bool TryGetSectorCoordinate(uint id, out SectorCoord coord) => _sectorGridById.TryGetValue(id, out coord);
    public bool TryGetSectorId(SectorCoord coord, out uint id) => _sectorIdByGrid.TryGetValue(coord, out id);

    public bool TryGetEntry(SectorCoord coord, out KeyxSectorRecord entry)
    {
        if (_sectorIdByGrid.TryGetValue(coord, out var id))
            return _entriesById.TryGetValue(id, out entry);

        entry = default;
        return false;
    }

    public WorldZone GetZone(SectorCoord coord) => _zoneMap.GetZone(coord);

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

    private WorldZoneMap LoadKeyx(byte[] data)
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

        var zoneMap = new WorldZoneMap(_sectorIdByGrid.Select(pair =>
            new KeyValuePair<SectorCoord, WorldZone>(pair.Key, _entriesById[pair.Value].Zone)));
        Console.WriteLine(
            $"World zones loaded: outdoors={zoneMap.OutdoorSectorCount} sectors, caves={zoneMap.CaveSectorCount} sectors.");
        return zoneMap;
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
}
