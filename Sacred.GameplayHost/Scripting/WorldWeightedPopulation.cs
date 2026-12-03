using Sacred.Assets.GameBin;
using Sacred.Assets.GameBin.Balance;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.Core.World.Pathing;
using Sacred.Core.World.Sector;
using Sacred.World;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Shared weighted selection and pack placement from the installed campaign.</summary>
internal sealed class WorldWeightedPopulation(Func<uint, SacredCreatureClass?> getClass,
    Func<int, int, WorldPathTile?> tile, Func<int, int, bool> blocked)
{
    private const int Attempts = 50;
    private static readonly (int X, int Y)[] Directions = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    internal sealed class Spawn(SacredScriptPopulationType type, SacredCreatureClass creatureClass,
        (int X, int Y) cell, int followers)
    {
        public SacredScriptPopulationType Type { get; set; } = type;
        public SacredCreatureClass Class { get; } = creatureClass;
        public (int X, int Y) Cell { get; set; } = cell;
        public bool Leader => Followers >= 0;
        public int Followers { get; set; } = followers;
        public int Group { get; set; }
    }

    public void Generate(SectorCoord sector, bool dungeon, WorldCampaignPopulationFill settings, WorldPopulationWeights weights,
        int hero, SacredPopulationBalance balance, uint? players, SacredRandomSequence random, Action<Spawn, ushort> create,
        Func<int, int>? scaleLevel = null)
    {
        if (!weights.CanSelect) return;
        var origin = (X: sector.X * Sector.TileCount, Y: sector.Y * Sector.TileCount);
        var used = new HashSet<(int X, int Y)>();
        var animalDensity = UsesAnimalDensity(getClass(weights.FirstType));
        var factor = DensityFactor(balance, animalDensity, players);
        var baseLevel = Math.Clamp(hero, settings.MinimumLevel, Math.Max(settings.MinimumLevel, settings.MaximumLevel));
        var level = players is not null ? Level() : (ushort)0;
        var count = Count(settings, hero, factor, random);
        if (players is null) level = Level();
        var placed = new List<Spawn>();
        var groups = new int[3];
        for (var slot = 0; slot < count; slot++)
        {
            if (weights.Draw(random) is not { } row) break;
            if (getClass(row.Type) is not { } creatureClass) continue;
            var followers = LeaderSlots(row.Type, creatureClass, groups, dungeon, random);
            for (var attempt = 0; attempt < Attempts; attempt++)
            {
                var cell = (origin.X + random.Next() % Sector.TileCount, origin.Y + random.Next() % Sector.TileCount);
                if (!Allowed(cell, creatureClass) || !Directions.Any(direction => HasRun(cell, direction)) ||
                    followers >= 0 && placed.Any(spawn => spawn.Leader)) continue;
                used.Add(cell);
                placed.Add(new(row, creatureClass, cell, followers));
                break;
            }
        }

        foreach (var spawn in placed)
        {
            if (spawn.Leader) continue;
            var leader = placed.FirstOrDefault(other => other.Followers > 0 && other.Class == spawn.Class);
            for (var attempt = 0; leader is not null && attempt < Attempts; attempt++)
            {
                var cell = (X: leader.Cell.X + random.Next() % 5 - 2, Y: leader.Cell.Y + random.Next() % 5 - 2);
                if (cell.X < origin.X || cell.X >= origin.X + Sector.TileCount ||
                    cell.Y < origin.Y || cell.Y >= origin.Y + Sector.TileCount || !Allowed(cell, spawn.Class)) continue;
                used.Remove(spawn.Cell);
                used.Add(cell);
                spawn.Cell = cell;
                leader.Followers--;
                if (players is not null)
                {
                    if (leader.Group == 0) leader.Group = 5000 + random.Next() % 5001;
                    spawn.Group = leader.Group;
                }
                break;
            }
            if (players is null || spawn.Group != 0) continue;
            for (var attempt = 0; attempt < Attempts; attempt++)
            {
                var cell = (X: origin.X + random.Next() % Sector.TileCount, Y: origin.Y + random.Next() % Sector.TileCount);
                if (used.Contains(cell) || tile(cell.X, cell.Y) is not { IsBlocked: false } || blocked(cell.X, cell.Y)) continue;
                used.Remove(spawn.Cell);
                used.Add(cell);
                spawn.Cell = cell;
                break;
            }
        }
        foreach (var spawn in placed)
        {
            var variant = Variant(spawn.Type.Type, random);
            if (variant != spawn.Type.Type && getClass(variant) is not null)
                spawn.Type = spawn.Type with { Type = variant };
            create(spawn, level);
        }

        ushort Level()
        {
            var varied = WorldPopulationLevel.Vary(baseLevel, random);
            return (ushort)Math.Clamp(scaleLevel?.Invoke(varied) ?? varied, 1, 300);
        }

        bool Allowed((int X, int Y) cell, SacredCreatureClass creature) =>
            !used.Contains(cell) && tile(cell.X, cell.Y) is { IsBlocked: false } path &&
            (!path.IsTown || ((int)creature & 15) == 0) && !blocked(cell.X, cell.Y);

        bool HasRun((int X, int Y) cell, (int X, int Y) direction)
        {
            for (var step = 1; step <= 3; step++)
            {
                var x = cell.X + direction.X * step;
                var y = cell.Y + direction.Y * step;
                if (tile(x, y) is not { IsBlocked: false } || blocked(x, y)) return false;
            }
            return true;
        }
    }

    public static bool UsesAnimalDensity(SacredCreatureClass? creature) =>
        creature is SacredCreatureClass.Npc or SacredCreatureClass.Horse or SacredCreatureClass.Animal;

    public static double DensityFactor(SacredPopulationBalance balance, bool animals, uint? players) =>
        players is { } count
            ? Math.Pow(Math.Min(count, 4.5), animals ? balance.MultiplayerAnimalDensityExponent : balance.MultiplayerEnemyDensityExponent)
            : animals ? balance.SinglePlayerAnimalDensity : balance.SinglePlayerEnemyDensity;

    public static int MaximumCount(SacredScriptPopulation fill, int density, double factor) =>
        ScaleCount(fill, fill.MaximumCount + fill.MaximumCount * density / 100, factor);

    private static int Count(WorldCampaignPopulationFill settings, int hero, double factor, SacredRandomSequence random)
    {
        var fill = settings.Request;
        var min = fill.MinimumCount + fill.MinimumCount * settings.Density /
            (fill.MinimumCount == fill.MaximumCount ? 200 : 100);
        var max = fill.MaximumCount + fill.MaximumCount * settings.Density / 100;
        var density = hero <= settings.MinimumLevel ? min : hero >= settings.MaximumLevel || max <= min
            ? max : min + random.Next() % (max - min + 1);
        return ScaleCount(fill, density, factor);
    }

    private static int ScaleCount(SacredScriptPopulation fill, int density, double factor) =>
        Math.Clamp(Sector.TileCount * Sector.TileCount * (int)(density * factor) / fill.AreaDivisor, 1,
            Sector.TileCount * Sector.TileCount);

    // Gold 0x47E551 and 0x480D68, after placement and before construction.
    private static uint Variant(uint type, SacredRandomSequence random) => type switch
    {
        516 when random.Next() % 4 == 1 => (random.Next() & 1) == 0 ? 593u : 592u,
        592 when random.Next() % 6 == 1 => (random.Next() & 1) == 0 ? 593u : 516u,
        593 when random.Next() % 6 == 1 => (random.Next() & 1) == 0 ? 516u : 592u,
        513 when random.Next() % 9 == 1 => (random.Next() & 1) == 0 ? 590u : 589u,
        344 when random.Next() % 5 == 0 => 359,
        _ => type
    };

    // Gold's explicit pack branches at 0x47D755..0x47DD6B.
    private static int LeaderSlots(uint type, SacredCreatureClass creature, int[] counters, bool dungeon, SacredRandomSequence random)
    {
        var slots = creature is SacredCreatureClass.Demon or SacredCreatureClass.Human ? Roll(0, 3, 2) : -1;
        if (type is 319 or 320 or 321 or 327 or 140 or 141) slots = Roll(1, 4, 5);
        else if (type is 76 or 118) slots = Roll(1, 4, 2);
        if (type is 512 or 568 or 569 or 570) slots = Roll(2, 2, 3);
        if (type is 326 or 146) return Adjust(4 + random.Next() % 5);
        if (type == 567) return Adjust(3 + random.Next() % 2);
        if (type is 37 or 43 or 48 or 67 or 258 or 342 or 343 or 349 or 212) return Adjust(3 + random.Next() % 4);
        return slots;

        int Adjust(int value) => dungeon ? value / 2 : value;
        int Roll(int group, int minimum, int span)
        {
            var capacity = Adjust(minimum + random.Next() % span);
            if (counters[group]-- > 0) return -1;
            return counters[group] = capacity;
        }
    }

}
