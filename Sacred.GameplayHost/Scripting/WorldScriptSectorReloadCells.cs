using System.Buffers.Binary;
using Sacred.Core.World;
using Sacred.Core.World.Sector;

namespace Sacred.GameplayHost.Scripting;

internal static class WorldScriptSectorReloadCells
{
    public static bool HasWorldObjectLinks(ReadOnlySpan<byte> outdoorTiles)
    {
        for (var index = 0; index < Sector.TileCount * Sector.TileCount; index++)
        {
            var headOffset = index * WldxTileRecord.Size + WldxTileRecord.WorldObjectChainHeadOffset;
            if (BinaryPrimitives.ReadUInt32LittleEndian(outdoorTiles[headOffset..]) != 0) return true;
        }
        return false;
    }

    public static int OutdoorOffset(int x, int y, in KeyxSectorRecord entry, string outsideSector)
    {
        var localX = x - SacredSectorCoordinates.ToTileOrigin(entry.RawX);
        var localY = y - SacredSectorCoordinates.ToTileOrigin(entry.RawY);
        if ((uint)localX >= Sector.TileCount || (uint)localY >= Sector.TileCount)
            throw new InvalidDataException(outsideSector);
        return (localY * Sector.TileCount + localX) * WldxTileRecord.Size;
    }
}
