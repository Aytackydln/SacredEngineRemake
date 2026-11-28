using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World;

namespace Sacred.Assets.World;

/// <summary>Gold's bin/merc.bin load and postprocessing for the exported placement table.</summary>
public static class SacredMercenaryPlacementArchive
{
    public static byte[] ReadResolved(string path, SacredSectorIndex sectors)
    {
        if (!File.Exists(path)) return [];
        var file = File.ReadAllBytes(path);
        var data = file.AsSpan(0, file.Length - file.Length % SacredMercenaryPlacementLayout.Size).ToArray();
        var grid = sectors.CreateGrid();
        for (var offset = 0; offset < data.Length; offset += SacredMercenaryPlacementLayout.Size)
        {
            var bytes = data.AsSpan(offset, SacredMercenaryPlacementLayout.Size);
            var record = MemoryMarshal.Read<SacredMercenaryPlacementLayout>(bytes);
            if (sectors.TryGetSector(grid.GetSector(record.TileX, record.TileY), out var sector))
                BinaryPrimitives.WriteUInt32LittleEndian(bytes[SacredMercenaryPlacementLayout.RegionOffset..], sector.Environment.Region);
        }
        return data;
    }
}
