using System.Runtime.InteropServices;
using Sacred.Core.Binary;

namespace Sacred.Core.GameBin.Scripts;

/// <summary>One bin/merc.bin record. Gold 0x4702F3..0x47032E preserves the
/// coordinates and trailing word, and resolves the first word from the KEYX region.</summary>
[StructLayout(LayoutKind.Explicit, Size = Size)]
public readonly struct SacredMercenaryPlacementLayout
{
    public const int Size = 0x10;
    public const int RegionOffset = 0x00;
    public const int XOffset = 0x04;
    public const int YOffset = 0x08;
    public const int Word0COffset = 0x0C;

    [FieldOffset(RegionOffset)] public readonly uint Region;
    [FieldOffset(XOffset)] public readonly int TileX;
    [FieldOffset(YOffset)] public readonly int TileY;
    [FieldOffset(Word0COffset), BinaryUnknown] public readonly uint Word0C;
}
