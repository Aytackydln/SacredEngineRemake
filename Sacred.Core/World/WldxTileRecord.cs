using System.Runtime.InteropServices;
using Sacred.Core.World.Pathing;

namespace Sacred.Core.World;

[Flags]
public enum WldxTileFlags : byte
{
    None = 0,
    /// <summary>Full movement blocker that cannot be flown over.</summary>
    MovementBlockerA = 0x01,
    /// <summary>Ground movement blocker that can be flown over.</summary>
    MovementBlockerB = 0x02,

    Entrance = 0x08,
}

/// <summary>Exact navigation selector in the low nibble of WLDX tile byte 0x1F.</summary>
public enum WldxTileBehavior : byte
{
    None = 0x00,
    MovementBlockerA = 0x01,
    MovementBlockerB = 0x02,
    /// <summary>Used on indoor cells such as the container floor in sector 2847. Gold accepts it during floor reinsertion.</summary>
    Unmapped03 = 0x03,
    StairsUp = 0x05,
    StairsDown = 0x06,
    StairsUpTwoLevels = 0x07,
    StairsDownTwoLevels = 0x08,
    IndoorEntry = 0x09,
    IndoorExit = 0x0A,
}

/// <summary>
/// Packed terrain-surface value stored in the high nibble of a WLDX tile's byte 0x1F.
/// Sacred.exe selects terrain behavior, materials, and footsteps from exact composite values.
/// </summary>
public enum WldxTerrainSurface : byte
{
    Default = 0x00,
    Surface10 = 0x10,
    Surface20 = 0x20,
    Surface30 = 0x30,
    Surface40 = 0x40,
    Surface50 = 0x50,
    Surface60 = 0x60,
    Surface70 = 0x70,
    /// <summary>
    /// Bit shared by both authored liquid surface values. It is not sufficient
    /// by itself: 0xB0 and higher combinations are non-liquid material values.
    /// </summary>
    LiquidFamilyMarker = 0x80,
    LiquidA = LiquidFamilyMarker | Surface10,
    LiquidB = LiquidFamilyMarker | Surface20,
    SurfaceB0 = 0xB0,
    SurfaceC0 = 0xC0,
    SurfaceD0 = 0xD0,
    SurfaceE0 = 0xE0,
    SurfaceF0 = 0xF0,
}

/// <summary>Packed low-nibble behavior flags and high-nibble terrain-surface value.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1, Size = 1)]
public readonly record struct WldxTileProperties
{
    public const byte TileFlagsMask = 0x0F;
    public const byte TerrainSurfaceMask = 0xF0;

    private readonly byte _value;

    public WldxTileFlags TileFlags => (WldxTileFlags)(_value & TileFlagsMask);
    public WldxTileBehavior Behavior => (WldxTileBehavior)(_value & TileFlagsMask);
    public WldxTerrainSurface TerrainSurface => (WldxTerrainSurface)(_value & TerrainSurfaceMask);

    /// <summary>
    /// Visual track selector at Demo 0x5A7962 / Gold 0x6392AE. It is independent
    /// of the footstep sound slot; other sand/stone codes do not leave tracks.
    /// </summary>
    public TerrainFootprintKind FootprintKind => TerrainSurface switch
    {
        WldxTerrainSurface.Surface10 => TerrainFootprintKind.Desert,
        WldxTerrainSurface.Surface20 => TerrainFootprintKind.Snow,
        WldxTerrainSurface.Surface50 => TerrainFootprintKind.Swamp,
        WldxTerrainSurface.LiquidA or WldxTerrainSurface.LiquidB => TerrainFootprintKind.Water,
        _ => TerrainFootprintKind.None
    };

    /// <summary>Native footstep sound slot selected by the complete terrain code.</summary>
    public TerrainFootstepKind FootstepKind => TerrainSurface switch
    {
        WldxTerrainSurface.Surface10 or WldxTerrainSurface.SurfaceC0 or WldxTerrainSurface.SurfaceF0 => TerrainFootstepKind.Sand,
        WldxTerrainSurface.Surface20 => TerrainFootstepKind.Snow,
        WldxTerrainSurface.Surface50 => TerrainFootstepKind.Swamp,
        WldxTerrainSurface.Surface60 or WldxTerrainSurface.Surface70 or WldxTerrainSurface.LiquidFamilyMarker or WldxTerrainSurface.SurfaceB0 or WldxTerrainSurface.SurfaceD0 => TerrainFootstepKind.Stone,
        WldxTerrainSurface.LiquidA or WldxTerrainSurface.LiquidB => TerrainFootstepKind.Water,
        WldxTerrainSurface.SurfaceE0 => TerrainFootstepKind.Wood,
        _ => TerrainFootstepKind.Grass,
    };

    /// <summary>
    /// Whether the complete low-nibble value is one of Sacred's two movement blockers.
    /// Door composites 0x09 and 0x0A reuse these bits but remain traversable.
    /// </summary>
    public bool BlocksMovement => Behavior is WldxTileBehavior.MovementBlockerA or WldxTileBehavior.MovementBlockerB;
    public bool IsEntrance => Behavior is WldxTileBehavior.IndoorEntry or WldxTileBehavior.IndoorExit;
    public bool IsEntranceBoundary => Behavior is WldxTileBehavior.IndoorExit;
    /// <summary>Native cCreature::ChLayerOnPatch applies these exact stair selectors.</summary>
    public int SurfaceLevelDelta => Behavior switch
    {
        WldxTileBehavior.StairsUp => 1,
        WldxTileBehavior.StairsDown => -1,
        WldxTileBehavior.StairsUpTwoLevels => 2,
        WldxTileBehavior.StairsDownTwoLevels => -2,
        _ => 0
    };
    public bool IsLiquid => TerrainSurface is WldxTerrainSurface.LiquidA or WldxTerrainSurface.LiquidB;

    public override string ToString() => $"0x{_value:X2}";
}

/// <summary>One 0x20-byte outdoor or indoor tile record in a decompressed WLDX payload.</summary>
[StructLayout(LayoutKind.Explicit, Size = Size)]
public readonly record struct WldxTileRecord
{
    public const int Size = 0x20;
    public const int WorldObjectChainHeadOffset = 0x08;
    public const int PathFlagsOffset = 0x1E;

    /// <summary>Ground-tile definition identifier.</summary>
    [FieldOffset(0x00)] public readonly uint GroundTileId;
    /// <summary>Head identifier of the linked Static.pak object chain.</summary>
    [FieldOffset(0x04)] public readonly uint StaticChainHeadId;
    /// <summary>Native cPatchIso.wobj: head of the dynamic world-object chain.</summary>
    [FieldOffset(WorldObjectChainHeadOffset)] public readonly uint WorldObjectChainHeadId;
    /// <summary>Head identifier of the linked Floor.pak overlay chain.</summary>
    [FieldOffset(0x0C)] public readonly uint FloorChainHeadId;
    /// <summary>
    /// Signed visual Y offset at the left/south-west terrain vertex. On liquid tiles,
    /// Sacred.exe also converts its negative magnitude to per-corner liquid opacity.
    /// </summary>
    [FieldOffset(0x10)] public readonly sbyte VisualElevationLeft;
    /// <summary>Signed visual Y offset at the top/north-west terrain vertex.</summary>
    [FieldOffset(0x11)] public readonly sbyte VisualElevationTop;
    /// <summary>Signed visual Y offset at the right/north-east terrain vertex.</summary>
    [FieldOffset(0x12)] public readonly sbyte VisualElevationRight;
    /// <summary>Signed visual Y offset at the bottom/south-east terrain vertex.</summary>
    [FieldOffset(0x13)] public readonly sbyte VisualElevationBottom;
    // Verified by exact corner continuity across adjacent WLDX tiles. Values are
    // authored in steps of 0x14, with 0xFF representing an unoccluded vertex.
    /// <summary>Baked terrain brightness at the south-west corner.</summary>
    [FieldOffset(0x14)] public readonly byte BakedBrightnessSouthWest;
    /// <summary>Baked terrain brightness at the north-west corner.</summary>
    [FieldOffset(0x15)] public readonly byte BakedBrightnessNorthWest;
    /// <summary>Baked terrain brightness at the north-east corner.</summary>
    [FieldOffset(0x16)] public readonly byte BakedBrightnessNorthEast;
    /// <summary>Baked terrain brightness at the south-east corner.</summary>
    [FieldOffset(0x17)] public readonly byte BakedBrightnessSouthEast;
    // Verified by exact corner continuity across adjacent elevated WLDX tiles.
    /// <summary>Signed terrain elevation at the south-west corner, in 2.5 native world units per sample.</summary>
    [FieldOffset(0x18)] public readonly sbyte ElevationSouthWest;
    /// <summary>Signed terrain elevation at the north-west corner, in 2.5 native world units per sample.</summary>
    [FieldOffset(0x19)] public readonly sbyte ElevationNorthWest;
    /// <summary>Signed terrain elevation at the north-east corner, in 2.5 native world units per sample.</summary>
    [FieldOffset(0x1A)] public readonly sbyte ElevationNorthEast;
    /// <summary>Signed terrain elevation at the south-east corner, in 2.5 native world units per sample.</summary>
    [FieldOffset(0x1B)] public readonly sbyte ElevationSouthEast;
    /// <summary>
    /// Signed X delta to the authored anchor tile of a multi-tile indoor surface.
    /// In indoor navigation grids it also shifts the destination of a stair transition.
    /// On outdoor tiles with the Indoor flag, adding this to world X resolves
    /// the parent building anchor used for static-object visibility selection.
    /// </summary>
    [FieldOffset(0x1C)] public readonly sbyte IndoorAnchorDeltaX;
    /// <summary>
    /// Signed Y delta to the authored anchor tile of a multi-tile indoor surface;
    /// in indoor navigation grids it also shifts the destination of a stair transition.
    /// paired with 0x1C to resolve an outdoor tile's parent building.
    /// Adding this value to the tile's world Y resolves the shared anchor.
    /// </summary>
    [FieldOffset(0x1D)] public readonly sbyte IndoorAnchorDeltaY;
    /// <summary>
    /// Authored per-tile world flags, including indoor areas, towns, triggers,
    /// and runtime movement blocking. Gold script-position validity (0x472B25/0x472BAA)
    /// rejects masks 0x01 and 0x08 before consulting the exact +0x1F behavior selectors.
    /// </summary>
    [FieldOffset(PathFlagsOffset)] public readonly WorldPathFlags PathFlags;
    /// <summary>
    /// Packed tile-behavior flags in the low nibble and terrain-surface value in the high nibble.
    /// </summary>
    [FieldOffset(0x1F)] public readonly WldxTileProperties Properties;

    public static WldxTileRecord FromBytes(ReadOnlySpan<byte> data)
    {
        // Cast the first record-sized span through the explicit FieldOffset layout.
        return MemoryMarshal.Cast<byte, WldxTileRecord>(data)[0];
    }

    /// <summary>
    /// Whether a sparse indoor-grid cell contains an authored record. The complete serialized
    /// record is checked so bytes whose purpose is not mapped yet cannot be discarded.
    /// </summary>
    public static bool HasAuthoredData(ReadOnlySpan<byte> data) =>
        data[..Size].IndexOfAnyExcept((byte)0) >= 0;
}
