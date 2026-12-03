using System.Numerics;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Scripting;
using Sacred.World;
using Sacred.World.Objects;

namespace Sacred.GameplayHost.World;

/// <summary>Single-player sector fills from the installed campaign. Generated identities stay
/// stable while the sector streams out and back, so combat and corpses keep their state.</summary>
internal sealed class OfflineSectorPopulation(SacredWorldArchive archive, IGameplayResourceCatalog resources,
    WorldDoorStateLayer doors, Func<ushort> heroLevel)
{
    private readonly Dictionary<SectorCoord, StaticWorldObject[]> _placed = [];

    public IReadOnlyList<StaticWorldObject> Get(Sector sector, IReadOnlyDictionary<SectorCoord, Sector> loaded)
    {
        if (_placed.TryGetValue(sector.Coord, out var previous)) return previous;
        if (archive.CampaignInfo?.Population?.Value is not { } population ||
            !population.Sectors.TryGetValue(sector.Coord, out var settings)) return [];
        return _placed[sector.Coord] = Generate(sector, loaded, population, settings, heroLevel());
    }

    private StaticWorldObject[] Generate(Sector sector, IReadOnlyDictionary<SectorCoord, Sector> loaded,
        WorldCampaignPopulation population, WorldCampaignSectorPopulation settings, int hero)
    {
        var plans = new List<StaticWorldObject>();
        var used = new HashSet<(int X, int Y)>();
        var key = (uint)(sector.Coord.Y * SacredSectorCoordinates.GridWidth + sector.Coord.X);
        var generator = new WorldWeightedPopulation(
            type => resources.GetItem(type) is { } item && item.ModelDesc.IsCreature && !string.IsNullOrWhiteSpace(item.ModelName)
                ? population.Creatures.ResolveTemplate(item)?.Class : null,
            Tile, (x, y) => used.Contains((x, y)) || doors.IsBlocked(x, y, 0));
        for (var index = 0; index < settings.Fills.Count; index++)
        {
            var fill = settings.Fills[index];
            var random = new SacredRandomSequence(unchecked(key * 0x9E3779B9u + (uint)index * 0x85EBCA6Bu));
            var weights = new WorldPopulationWeights(fill.Request.Types);
            generator.Generate(sector.Coord, sector.Zone == WorldZone.Cave, fill, weights, hero, population.Balance, null, random,
                (spawn, level) =>
                {
                    var (x, y) = spawn.Cell;
                    var placement = new WorldObjectScriptPlacement(0, spawn.Type.Type, x, y, 0)
                    {
                        PreciseWorldPosition = new Vector2(x, y) + new Vector2(.5f),
                        FacingDegrees = (ushort)(random.Next() % 361),
                        CreatureAggression = spawn.Type.IsHostile ? 1 : 0,
                        CreatureBehavior = spawn.Type.IsHostile ? 1u : 0,
                        CreatureAssignedLevel = level
                    };
                    var reference = 0x40000000u | (key << 16) | (uint)plans.Count;
                    plans.Add(archive.ProjectQuestPlacement(sector, placement, null) with { StaticId = reference });
                    used.Add((x, y));
                });
        }
        return plans.ToArray();

        Sacred.Core.World.Pathing.WorldPathTile? Tile(int x, int y) => x >= 0 && y >= 0 &&
            loaded.TryGetValue(new(x / Sector.TileCount, y / Sector.TileCount), out var source)
                ? source.Pathing[x % Sector.TileCount, y % Sector.TileCount] : null;
    }
}
