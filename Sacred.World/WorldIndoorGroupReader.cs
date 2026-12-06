using Sacred.Assets.World.Static;
using Sacred.Core.World;
using Sacred.Core.World.Elevation;
using Sacred.Core.World.Pathing;
using Sacred.Core.World.Sector;

namespace Sacred.World;

/// <summary>Decodes indoor tile grids and resolves their authored floors.</summary>
internal sealed class WorldIndoorGroupReader(StaticPakArchive archive)
{
    public void Read(IndoorTileGroupLayer layer,
        SectorCoord ownerCoord,
        IReadOnlyList<WldxIndoorGroupPayload> payloads, IReadOnlyList<StaticWorldObject> staticObjects)
    {
        for (var groupIndex = 0; groupIndex < payloads.Count; groupIndex++)
        {
            var payload = payloads[groupIndex];
            var pathing = new WorldPathingLayer(payload.Width, payload.Height);
            var presence = new IndoorTilePresenceLayer(payload.Width, payload.Height);
            var elevation = new TerrainElevationLayer(payload.Width, payload.Height);
            var triggers = new List<IndoorTriggerTile>();

            for (var localY = 0; localY < payload.Height; localY++)
            for (var localX = 0; localX < payload.Width; localX++)
            {
                var tileOffset = (localY * payload.Width + localX) * WldxTileRecord.Size;
                var tileBytes = payload.Tiles.AsSpan(tileOffset, WldxTileRecord.Size);
                var tile = WldxTileRecord.FromBytes(tileBytes);
                var pathTile = new WorldPathTile(tile.PathFlags, tile.Properties);
                pathing[localX, localY] = pathTile;
                presence[localX, localY] = WldxTileRecord.HasAuthoredData(tileBytes);
                elevation[localX, localY] = new TerrainElevationTile(tile.ElevationNorthWest,
                    tile.ElevationNorthEast, tile.ElevationSouthWest, tile.ElevationSouthEast);

                // Indoor doors and stairs can omit the runtime Trigger flag.
                if (pathTile.IsEntrance || pathTile.Properties.SurfaceLevelDelta != 0 ||
                    tile.PathFlags.HasFlag(WorldPathFlags.Trigger))
                {
                    triggers.Add(new IndoorTriggerTile(
                        payload.WorldX + localX,
                        payload.WorldY + localY,
                        pathing[localX, localY])
                    {
                        DestinationDeltaX = tile.IndoorAnchorDeltaX,
                        DestinationDeltaY = tile.IndoorAnchorDeltaY
                    });
                }
            }

            byte surfaceLevel = 1;
            for (var previousIndex = 0; previousIndex < groupIndex; previousIndex++)
            {
                var previous = payloads[previousIndex];
                if (previous.WorldX == payload.WorldX && previous.WorldY == payload.WorldY &&
                    previous.Width == payload.Width && previous.Height == payload.Height)
                {
                    surfaceLevel++;
                }
            }

            var surface = WorldIndoorSurfaceResolver.ResolveFloor(archive, staticObjects, payload, groupIndex + 1);
            layer.Add(new IndoorTileGroup(
                new IndoorTileGroupId(ownerCoord, groupIndex),
                payload.WorldX,
                payload.WorldY,
                payload.Width,
                payload.Height,
                payload.Kind,
                surface?.Level ?? surfaceLevel,
                pathing,
                presence,
                triggers)
            {
                Elevation = elevation,
                BaseHeight = surface?.Height ?? 0,
                BuildingAnchor = surface?.Anchor
            });
        }
    }
}
