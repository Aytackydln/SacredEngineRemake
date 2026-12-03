using Sacred.Assets.GameBin;
using Sacred.Assets.GameBin.Balance;
using Sacred.Assets.Paks.Creature;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World.Sector;

namespace Sacred.World;

/// <summary>Selected campaign data and authored map labels.</summary>
public sealed record WorldCampaignInfo(
    SacredCampaignFiles Files,
    int FunctionCount,
    int PositionCount,
    int QuestCodeLength,
    int QuestPoolCodeLength,
    IReadOnlyList<SacredMapLabel> MapLabels)
{
    public SacredCampaignProgram? ScriptProgram { get; init; }
    public Lazy<WorldCampaignPopulation?>? Population { get; init; }
}

public sealed record WorldCampaignPopulation(
    IReadOnlyDictionary<SectorCoord, WorldCampaignSectorPopulation> Sectors,
    SacredPopulationBalance Balance, CreaturePakArchive Creatures);

public sealed record WorldCampaignSectorPopulation(
    IReadOnlyList<WorldCampaignPopulationFill> Fills);

public sealed record WorldCampaignPopulationFill(
    SacredScriptPopulation Request, int Density, int MinimumLevel, int MaximumLevel);
