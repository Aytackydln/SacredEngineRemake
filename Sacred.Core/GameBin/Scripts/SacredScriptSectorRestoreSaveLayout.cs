namespace Sacred.Core.GameBin.Scripts;

/// <summary>Interpreter save sub-block, not a world-bank header. Gold
/// 466F7D writes its marker, then count and native +364 records. 469CFB
/// checks the marker and 469D49 computes count * 280 before importing rows.</summary>
public static class SacredScriptSectorRestoreSaveLayout
{
    public const uint Marker = 0xABCDABCD;
    public const int CountOffset = 4;
    public const int RecordsOffset = 8;
    public const int RecordSize = 280;
    public const int InterpreterVectorOffset = 0x364;
    public const int ObjectTypeOffset = 0;
    public const int XOffset = 4;
    public const int YOffset = 8;
    public const int SurfaceOffset = 12;
    public const int SectorOffset = 16;
    public const int FacingOffset = 20;
    public const int CallbackOffset = 24;
    public const int TriggerNameOffset = 152;
    public const int NameSize = 128;
}
