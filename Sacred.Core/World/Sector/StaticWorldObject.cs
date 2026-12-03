using System.Numerics;
using Sacred.Core.Pak.Creature;

namespace Sacred.Core.World.Sector;

public readonly record struct StaticWorldObject(
    uint StaticId,
    uint TypeId,
    StaticObjectFlags Flags,
    ushort SectorId,
    int ProjectedX,
    int ProjectedY,
    uint NextStaticId,
    short SurfaceRenderLayer,
    byte HeightLevelId,
    byte SpriteParam2E,
    byte SpriteParam2F,
    byte OrientationOrFrame,
    byte AnimationFrameDurationTicks,
    byte AnimationFrameCount,
    int TileDepth,
    int TileWorldY,
    int TileWorldX,
    int ChainDepth,
    int InsertionOrder)
{
    /// <summary>Full tile-space pivot from a world operand or the native creature tile conversion.</summary>
    public Vector2? PreciseWorldPosition { get; init; }

    /// <summary>Use the tile center for a model with no resolved native pivot.</summary>
    public bool UsesTileCellPosition { get; init; }

    /// <summary>Instance facing override from a compiled CreateObj or CreateNPC operand.</summary>
    public ushort? ScriptFacingDegrees { get; init; }

    /// <summary>Authored CreateNPC equipment types in script order.</summary>
    public IReadOnlyList<uint>? ScriptEquipmentTypes { get; init; }
    public ushort? ScriptCreatureLevel { get; init; }
    public ushort? ScriptCreatureAssignedLevel { get; init; }
    public int ScriptCreatureAggression { get; init; } = -1;
    public uint ScriptCreatureBehavior { get; init; }
    public SacredAuthoredNpcOverheads? ScriptNpcOverheads { get; init; }
    /// <summary>Original script object identity and, for Res: names, the creature's display name.</summary>
    public string? ScriptName { get; init; }
    public int? ScriptQuestNumber { get; init; }
    public string? ScriptDeathCallback { get; init; }
    public string? ScriptUseCallback { get; init; }

    /// <summary>Script trigger identity shared by linked door models.</summary>
    public uint? DoorTriggerId { get; init; }

    /// <summary>Owning building anchor from the outdoor WLDX tile's 0x1C/0x1D offsets.</summary>
    public (int X, int Y)? IndoorAnchor { get; init; }
    /// <summary>Static.pak 0x33 geometric height in steps of 28 native units, independent of HeightLevelId's grid index.</summary>
    public byte GeometricHeightLayer { get; init; }

    /// <summary>Floor level from a compiled script placement; absent on Static.pak objects.</summary>
    public byte? ScriptSurfaceLevel { get; init; }

    public byte MiniObjectSourceXOrAtlasColumns => SpriteParam2E;
    public byte MiniObjectSourceYOrAtlasRows => SpriteParam2F;
    public byte MiniObjectSourceSize => OrientationOrFrame;
    public byte MiniObjectFrameDurationTicks => AnimationFrameDurationTicks;
    public byte MiniObjectFrameCount => AnimationFrameCount;
    public bool UsesAlternateSurface => Flags.HasFlag(StaticObjectFlags.AlternateSurface);
    public bool IsExcludedFromNormalRender =>
        Flags.HasFlag(StaticObjectFlags.Byte00000010) ||
        Flags.HasFlag(StaticObjectFlags.Byte00000080) ||
        Flags.HasFlag(StaticObjectFlags.Byte00000200);
}
