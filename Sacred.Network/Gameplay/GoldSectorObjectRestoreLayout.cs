using Sacred.Core.GameBin.Scripts;

namespace Sacred.Network.Gameplay;

/// <summary>Bank 3 section 4's 280-byte records, visited by Gold EnterSector
/// at 0x4946D0. The same rows are present in the interpreter save block.</summary>
public static class GoldSectorObjectRestoreLayout
{
    public const int BankSection = 4;
    public const int Size = SacredScriptSectorRestoreSaveLayout.RecordSize;
    public const int ObjectTypeOffset = SacredScriptSectorRestoreSaveLayout.ObjectTypeOffset;
    public const int XOffset = SacredScriptSectorRestoreSaveLayout.XOffset;
    public const int YOffset = SacredScriptSectorRestoreSaveLayout.YOffset;
    public const int SurfaceOffset = SacredScriptSectorRestoreSaveLayout.SurfaceOffset;
    public const int SectorOffset = SacredScriptSectorRestoreSaveLayout.SectorOffset;
    public const int FacingOffset = SacredScriptSectorRestoreSaveLayout.FacingOffset;
}
