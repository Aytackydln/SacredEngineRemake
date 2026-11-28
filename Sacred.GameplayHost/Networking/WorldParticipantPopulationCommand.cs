using System.Diagnostics;
using Sacred.Assets.Executable;
using Sacred.Assets.GameBin;
using Sacred.Assets.GameBin.Balance;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Scripting;

namespace Sacred.GameplayHost.Networking;

/// <summary>FillRegion's timer return and empty-list path. After the timer
/// expires, surviving weighted entries require the full placement/equipment factory.</summary>
public sealed class WorldParticipantPopulationCommand(SacredPopulationDefinitions? definitions,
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
    public int ExecutedCommands { get; private set; }
    public int ClearedSchedules { get; private set; }

    public bool SupportsFilteredEmpty(SacredScriptCommand command, uint connectionSetting, WorldScriptSectorEnvironment sector)
    {
        var input = SacredScriptPopulationReader.Read(command);
        return connectionSetting == 1 && definitions is not null && balance is not null &&
            Targets(input, sector) && FilteredEmpty(input, connectionSetting);
    }

    internal bool SupportsEntry(SacredScriptCommand command, uint connectionSetting, WorldScriptSectorEnvironment sector)
    {
        var input = SacredScriptPopulationReader.Read(command);
        return balance is not null && Targets(input, sector) &&
            (TimerBlocks(sector, ClockMilliseconds(), recordGroundFog: false) || FilteredEmpty(input, connectionSetting));
    }

    public void Execute(WorldScriptExecutionContext context, SacredScriptCommand command, uint connectionSetting)
    {
        var input = SacredScriptPopulationReader.Read(command);
        var sector = context.CurrentSector ?? throw new InvalidDataException("FillRegion requires a current sector.");
        if (!Targets(input, sector))
            throw new InvalidDataException("FillRegion targets another sector; its loaded environment/schedule is required.");
        if (balance is null) throw new InvalidDataException("FillRegion requires original Balance.bin timing.");
        var clock = ClockMilliseconds();
        if (context.IsEnteringSector && TimerBlocks(sector, clock, recordGroundFog: true))
        {
            ExecutedCommands++;
            return;
        }
        if (!FilteredEmpty(input, connectionSetting))
            throw new InvalidDataException("FillRegion has unfiltered weighted types; native population placement/equipment services are required.");
        if (context.IsEnteringSector) sector.SetPopulationTimestamp(clock);
        // The native local schedule (+0x5A0) starts empty on load, and this path
        // clears it before the zero-weight guard. It cannot enqueue any spawns.
        ClearedSchedules++;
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
        var threshold = environment.PopulationTimestampMilliseconds / 1000 + (groundFog ? 1u : 0u) == 0
            ? balance!.FirstThresholdSeconds : balance!.SubsequentThresholdSeconds;
        return unchecked((uint)(int)threshold) >= milliseconds / 1000;
    }

    private static bool Targets(SacredScriptPopulation input, WorldScriptSectorEnvironment sector) =>
        input.SectorX is null || input.SectorX == sector.Coordinate.X && input.SectorY == sector.Coordinate.Y;

    private bool FilteredEmpty(SacredScriptPopulation input, uint connectionSetting) =>
        input.Types.Count == 0 || (connectionSetting == 1 && definitions is not null && input.Types.All(row => definitions.Excluded(row.Type)));
}
