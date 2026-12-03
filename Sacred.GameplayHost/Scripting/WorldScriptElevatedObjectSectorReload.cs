using Sacred.Core.World;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

public readonly record struct WorldScriptElevatedObjectLinks(uint Floor, uint NextOnTile, uint TileHead);

/// <summary>Compared 0x637AF0 elevated Container physical re-placement. The
/// caller resolves the original floor/indoor cell and inserts in reference order.
/// Base state, authored values and all other physical state remain unchanged.</summary>
public static class WorldScriptElevatedObjectSectorReload
{
    internal static GoldObjectBaseState ResolveGroundSurface(GoldObjectBaseState basis, WldxTileRecord tile,
        WorldScriptIndoorSurfaces? surfaces, int x, int y)
    {
        if (basis.Surface != 0 || basis.Flags != 0x10201 || tile.Properties.Behavior != WldxTileBehavior.MovementBlockerA ||
            surfaces is null)
            return basis;
        // The native reload probes the first floor when the ground placement is blocked.
        var firstFloor = surfaces.Child(surfaces.FindParent(x, y), 1);
        return PromotesToFirstFloor(tile.Properties.Behavior, surfaces.IndoorCell(x, y, firstFloor) is not null)
            ? basis with { Surface = 1 } : basis;
    }

    internal static bool PromotesToFirstFloor(WldxTileBehavior ground, bool hasFirstFloor) =>
        ground == WldxTileBehavior.MovementBlockerA && hasFirstFloor;

    internal static bool SupportsFloor(WldxTileBehavior? behavior) => behavior is WldxTileBehavior.None or
        WldxTileBehavior.MovementBlockerA or WldxTileBehavior.MovementBlockerB or WldxTileBehavior.Unmapped03;

    public static WorldScriptElevatedObjectLinks Reinsert(GoldObjectBaseState basis, uint previousFloor,
        WldxTileRecord tile, uint currentHead, uint floor)
    {
        if ((basis.Flags & ~0x10000u) != 0x201 || basis.Surface == 0 || floor == 0 ||
            (previousFloor != 0 && previousFloor != floor) ||
            !SupportsFloor(tile.Properties.Behavior))
            throw new NotSupportedException($"Elevated Container reload requires its compared indoor floor and absent/matching link. " +
                $"Ref {basis.ObjectReference}, type {basis.ObjectType}, sector {basis.Sector}, " +
                $"position {basis.X},{basis.Y},{basis.Surface}, flags 0x{basis.Flags:X}, floor {floor}, previous floor {previousFloor}, tile behavior {tile.Properties.Behavior}.");
        return new(floor,currentHead != basis.ObjectReference ? currentHead : 0,basis.ObjectReference);
    }
}
