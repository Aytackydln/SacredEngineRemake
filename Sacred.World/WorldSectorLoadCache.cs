using Sacred.Core.World;
using Sacred.Core.World.Sector;

namespace Sacred.World;

/// <summary>Shares sector tasks and associates indoor grids under the same load lock.</summary>
internal sealed class WorldSectorLoadCache(WldxLoader loader, WorldSectorDecoder decoder)
{
    private const int SectorW = Sector.TileCount;
    private const int SectorH = Sector.TileCount;

    private readonly Dictionary<SectorCoord, Task<Sector>> _sectorLoadTasks = new();
    private readonly Dictionary<SectorCoord, Sector> _loadedSectors = new();
    private readonly List<IndoorTileGroup> _loadedIndoorGroups = [];
    private readonly object _sectorLoadTaskLock = new();
    private readonly object _sectorLoadLock = new();

    /// <summary>Releases decoded sector data between offline batches. No sector loads may be in flight.</summary>
    public void Clear()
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

    public Task<Sector> LoadAsync(SectorCoord coord, KeyxSectorRecord entry)
    {
        Task<Sector> loadTask;
        lock (_sectorLoadTaskLock)
        {
            if (!_sectorLoadTasks.TryGetValue(coord, out loadTask!))
            {
                loadTask = Task.Run(() => LoadSector(coord, entry));
                _sectorLoadTasks.Add(coord, loadTask);
            }
        }

        return loadTask;
    }

    private Sector LoadSector(SectorCoord coord, KeyxSectorRecord entry)
    {
        lock (_sectorLoadLock)
        {
            return LoadAndAssociateSector(coord, entry);
        }
    }

    private Sector LoadAndAssociateSector(SectorCoord coord, KeyxSectorRecord entry)
    {
        var payload = loader.LoadSector(entry.Id, entry);
        var sector = decoder.Decode(coord, entry, payload);
        AssociateLoadedIndoorGroups(sector);
        if (payload.IndoorGroups.Count > 0)
            Console.WriteLine($"Sector loaded: {coord.X},{coord.Y}, indoor groups={payload.IndoorGroups.Count}.");
        if (sector.WorldObjects.Count > 0)
            Console.WriteLine($"Sector loaded: {coord.X},{coord.Y}, world objects={sector.WorldObjects.Count}.");
        return sector;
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
}
