using Sacred.Core.World;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

public readonly record struct WorldScriptElevatedObjectLinks(uint Floor, uint NextOnTile, uint TileHead);

/// <summary>Compared 0x637AF0 elevated Container physical re-placement. The
/// caller resolves the original floor/indoor cell and inserts in reference order.
/// Base state, authored values and all other physical state remain unchanged.</summary>
public static class WorldScriptElevatedObjectSectorReload
{
    public static WorldScriptElevatedObjectLinks Reinsert(GoldObjectBaseState basis, uint previousFloor,
        WldxTileRecord tile, uint currentHead, uint floor)
    {
        if ((basis.Flags & ~0x10000u) != 0x201 || basis.Surface == 0 || floor == 0 ||
            (previousFloor != 0 && previousFloor != floor) ||
            tile.Properties.Behavior is not (WldxTileBehavior.None or WldxTileBehavior.MovementBlockerB))
            throw new NotSupportedException($"Elevated Container reload requires its compared indoor floor and absent/matching link. " +
                $"Ref {basis.ObjectReference}, type {basis.ObjectType}, sector {basis.Sector}, " +
                $"position {basis.X},{basis.Y},{basis.Surface}, flags 0x{basis.Flags:X}, floor {floor}, previous floor {previousFloor}, tile behavior {tile.Properties.Behavior}.");
        return new(floor,currentHead != basis.ObjectReference ? currentHead : 0,basis.ObjectReference);
    }
}
