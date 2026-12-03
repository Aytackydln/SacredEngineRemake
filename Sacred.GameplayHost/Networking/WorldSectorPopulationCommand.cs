using System.Diagnostics;
using Sacred.Assets.Executable;
using Sacred.Assets.GameBin;
using Sacred.Assets.GameBin.Balance;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Scripting;

namespace Sacred.GameplayHost.Networking;

/// <summary>Shared FillSector timing and bandwidth filtering. The host supplies
/// the weighted creature factory when it owns the sector instruction.</summary>
public sealed class WorldSectorPopulationCommand(SacredPopulationDefinitions? definitions,
    SacredPopulationBalance? balance)
{
    private readonly HashSet<ushort> _weatherWithoutGroundFog = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Func<uint>? _clockOverride;
    public Func<uint> ClockMilliseconds
    {
        get => _clockOverride ?? ReadClock;
        init => _clockOverride = value;
    }
    private uint ReadClock() => unchecked((uint)_clock.ElapsedMilliseconds);
    internal static uint ReadPerformanceClock() =>
        unchecked((uint)((Int128)Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency));
    internal Action<WorldScriptExecutionContext, SacredScriptCommand, SacredScriptPopulation, WorldPopulationWeights>? Fill { get; set; }
    internal void UsePerformanceClock(Func<uint> clock) => _clockOverride = clock;
    public int ExecutedCommands { get; private set; }
    public int ClearedSchedules { get; private set; }

    public bool SupportsFilteredEmpty(SacredScriptCommand command, uint connectionSetting, WorldScriptSectorEnvironment sector)
    {
        var input = SacredScriptPopulationReader.Read(command);
        return connectionSetting == 1 && definitions is not null && balance is not null &&
            input.Targets(sector.Coordinate) && FilteredEmpty(input, connectionSetting);
    }

    internal bool SupportsEntry(SacredScriptCommand command, uint connectionSetting, WorldScriptSectorEnvironment sector)
    {
        var input = SacredScriptPopulationReader.Read(command);
        return balance is not null && input.Targets(sector.Coordinate) &&
            (TimerBlocks(sector, ClockMilliseconds(), recordGroundFog: false) ||
             GetWeights(input, connectionSetting) is { } weights && (!weights.CanSelect || Fill is not null));
    }

    internal int ReserveForEntry(SacredScriptCommand command, uint connectionSetting, WorldScriptSectorEnvironment preview,
        Func<WorldScriptCreatureWorld> createWorld)
    {
        var clock = ClockMilliseconds();
        if (balance is null || TimerBlocks(preview, clock, recordGroundFog: false)) return 0;
        var input = SacredScriptPopulationReader.Read(command);
        var weights = GetWeights(input, connectionSetting);
        if (weights is null || !input.Targets(preview.Coordinate)) return 0;
        preview.SetPopulationTimestamp(clock);
        if (!weights.CanSelect || input.AreaDivisor <= 0) return 0;
        var world = createWorld();
        var animals = WorldWeightedPopulation.UsesAnimalDensity(world.PopulationClass(weights.FirstType));
        var factor = WorldWeightedPopulation.DensityFactor(balance, animals, world.PopulationPlayers);
        return 4 * WorldWeightedPopulation.MaximumCount(input, preview.Value.MonsterMaxCount, factor);
    }

    internal string EntryBlocker(SacredScriptCommand command, uint connectionSetting, WorldScriptSectorEnvironment sector)
    {
        var input = SacredScriptPopulationReader.Read(command);
        if (!input.Targets(sector.Coordinate)) return $"FillRegion targets sector ({input.SectorX}, {input.SectorY}); its environment and schedule must be loaded.";
        if (balance is null) return "FillRegion requires original Balance.bin timing.";
        return WeightedBlocker(GetWeights(input, connectionSetting));
    }

    public void Execute(WorldScriptExecutionContext context, SacredScriptCommand command, uint connectionSetting)
    {
        var input = SacredScriptPopulationReader.Read(command);
        var sector = context.CurrentSector ?? throw new InvalidDataException("FillRegion requires a current sector.");
        if (!input.Targets(sector.Coordinate))
            throw new InvalidDataException("FillRegion targets another sector; its loaded environment/schedule is required.");
        if (balance is null) throw new InvalidDataException("FillRegion requires original Balance.bin timing.");
        var clock = ClockMilliseconds();
        if (context.IsEnteringSector && TimerBlocks(sector, clock, recordGroundFog: true))
        {
            ExecutedCommands++;
            return;
        }
        var weights = GetWeights(input, connectionSetting);
        if (weights is null || weights.CanSelect && Fill is null)
            throw new InvalidDataException(WeightedBlocker(weights));
        if (context.IsEnteringSector) sector.SetPopulationTimestamp(clock);
        ClearedSchedules++;
        if (weights.CanSelect && input.AreaDivisor > 0) Fill!(context, command, input, weights);
        ExecutedCommands++;
    }

    private bool TimerBlocks(WorldScriptSectorEnvironment sector, uint milliseconds, bool recordGroundFog)
    {
        var environment = sector.Value;
        var groundFog = false;
        if (!_weatherWithoutGroundFog.Contains(sector.Sector))
        {
            for (var i = 0; i < 4; i++)
                groundFog |= ((byte)environment.WeatherValid & 1 << i) != 0 && environment.Weather[i].Type == SectorWeatherKind.GroundFog;
            if (!groundFog && recordGroundFog) _weatherWithoutGroundFog.Add(sector.Sector);
        }
        // 0x47CC8C returns while the timer is at or below the threshold, before clearing or spawning.
        var threshold = environment.PopulationTimestampMilliseconds / 1000 + (groundFog || sector.IsDungeon ? 1u : 0u) == 0
            ? balance!.FirstThresholdSeconds : balance!.SubsequentThresholdSeconds;
        return unchecked((uint)(int)threshold) >= milliseconds / 1000;
    }

    private bool FilteredEmpty(SacredScriptPopulation input, uint connectionSetting) =>
        GetWeights(input, connectionSetting) is { CanSelect: false };

    private WorldPopulationWeights? GetWeights(SacredScriptPopulation input, uint connectionSetting) =>
        input.Types.Count != 0 && connectionSetting == 1 && definitions is null
            ? null : new(input.Types, connectionSetting == 1 ? definitions : null);

    private static string WeightedBlocker(WorldPopulationWeights? weights) => weights is null
        ? "FillRegion requires original bandwidth exclusion definitions."
        : $"FillRegion has {weights.Count} surviving rows with total weight {weights.Total}; native population placement/equipment services are required.";
}
