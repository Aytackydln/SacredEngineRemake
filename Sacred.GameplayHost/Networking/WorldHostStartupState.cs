using System.Diagnostics;
using Sacred.Assets.Executable;
using Sacred.Assets.GameBin.Balance;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;

namespace Sacred.GameplayHost.Networking;

/// <summary>Generated state belongs to its live initialization session. Completed
/// bytecode does not establish callbacks, complete banks, upload or actor readiness.</summary>
public sealed record WorldHostStartupState(WorldScriptExecutionContext Execution,
    WorldScriptTriggerRegistry Triggers, WorldScriptObjectWorld Objects,
    WorldScriptCreatureBlueprint? PendingCreature)
{
    public WorldHostSectorRestoreSource? SectorRestoreSource { get; internal init; }
    internal ReadOnlyMemory<byte> MercenaryPlacements { get; init; }
    internal SacredSectorIndex SectorIndex { get; init; } = null!;
    internal SacredSectorGrid SectorGrid { get; init; } = null!;
    internal Lazy<SacredAmbientPopulationDefinitions> AmbientPopulation { get; init; } = null!;
    internal Lazy<SacredPopulationDefinitions> PopulationDefinitions { get; init; } = null!;
    internal Lazy<SacredPopulationBalance> PopulationBalance { get; init; } = null!;
    internal Stopwatch PopulationClock { get; } = Stopwatch.StartNew();
}
