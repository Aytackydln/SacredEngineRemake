using Sacred.Core.World;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>0x637AF0's compared ground QuestItem/Container physical re-placement.
/// The caller walks references in order and commits the returned chain successor.
/// Other flags, elevated surfaces and special terrain retain explicit boundaries.</summary>
public static class WorldScriptGroundObjectSectorReload
{
    internal static bool Supports(GoldObjectBaseState basis) =>
        basis.Surface == 0 && ((basis.Flags & ~0x10000u) == 0x201 || basis.Flags == 0x10200);

    public static uint Next(GoldObjectBaseState basis, WldxTileRecord tile, uint currentHead)
    {
        // The unpublished ground container in the portal destination takes the
        // same 0x637AF0 reinsertion on a blocker-B tile.
        var supportedTile = tile.Properties.Behavior == WldxTileBehavior.None ||
            basis.Flags == 0x10201 && tile.Properties.Behavior == WldxTileBehavior.MovementBlockerB;
        if (!Supports(basis) || !supportedTile)
            throw new NotSupportedException($"Ground object reload requires its compared placement. " +
                $"Ref {basis.ObjectReference}, type {basis.ObjectType}, sector {basis.Sector}, position {basis.X},{basis.Y},{basis.Surface}, " +
                $"flags 0x{basis.Flags:X}, tile behavior {tile.Properties.Behavior}.");
        return currentHead != basis.ObjectReference ? currentHead : 0;
    }
}
