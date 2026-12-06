using Sacred.Assets.World.Floor;
using Sacred.Core.World.Sector;

namespace Sacred.World;

internal sealed class WorldFloorOverlayReader(FloorPakArchive archive)
{
    private const int FloorChainMaxDepth = 128;

    public void ReadChain(FloorOverlayLayer floorOverlays, int x, int y, uint floorId)
    {
        HashSet<uint>? seen = null;
        var depth = 0;
        while (floorId != 0 && depth < FloorChainMaxDepth)
        {
            seen ??= [];
            if (!seen.Add(floorId))
                break;

            var record = archive.Get(floorId);
            if (record is null)
                break;

            if (record.Value.PrimaryTileId != 0)
            {
                floorOverlays.Add(x, y, new FloorOverlay(
                    record.Value.Unknown0,
                    record.Value.TileOrBlendRef,
                    record.Value.PrimaryTileId,
                    record.Value.SecondaryTileId,
                    record.Value.Unknown8,
                    depth));
            }

            floorId = record.Value.NextFloorId;
            depth++;
        }
    }
}
