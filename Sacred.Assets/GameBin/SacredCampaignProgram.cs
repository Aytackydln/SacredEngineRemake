using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World.Stairs;

namespace Sacred.Assets.GameBin;

/// <summary>Original bytecode and tables for one selected campaign.</summary>
public sealed class SacredCampaignProgram
{
    private SacredCampaignProgram(SacredCampaignFiles files)
    {
        StartupCode = File.ReadAllBytes(files.StartCodePath);
        FunctionCode = File.ReadAllBytes(files.FunctionCodePath);
        Vectors = File.ReadAllBytes(files.VectorsPath);
        Definitions = File.ReadAllBytes(files.DefPosPath);
        Functions = SacredScriptFunctionReader.Read(Vectors.Span, FunctionCode.Length);
        Quests = SacredScriptQuestReader.Read(Vectors.Span);
        Positions = SacredDefPosPosition.ReadMany(Definitions.Span);
        Dialogs = SacredScriptDialogReader.Read(Definitions.Span);
    }

    public ReadOnlyMemory<byte> StartupCode { get; }
    public ReadOnlyMemory<byte> FunctionCode { get; }
    public ReadOnlyMemory<byte> Vectors { get; }
    public ReadOnlyMemory<byte> Definitions { get; }
    public IReadOnlyList<SacredScriptFunction> Functions { get; }
    public IReadOnlyList<SacredScriptQuestDefinition> Quests { get; }
    public IReadOnlyList<SacredDefPosPosition> Positions { get; }
    public IReadOnlyList<SacredScriptDialog> Dialogs { get; }

    public static SacredCampaignProgram Load(SacredCampaignFiles files) => new(files);
}
