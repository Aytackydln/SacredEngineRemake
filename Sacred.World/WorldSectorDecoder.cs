using Sacred.Core.World;
using Sacred.Core.World.Elevation;
using Sacred.Core.World.Lighting;
using Sacred.Core.World.Pathing;
using Sacred.Core.World.Sector;
using Sacred.Core.World.Stairs;
using Sacred.World.Objects;

namespace Sacred.World;

/// <summary>Projects outdoor and indoor WLDX payloads into a sector's layers.</summary>
internal sealed class WorldSectorDecoder(WorldFloorOverlayReader floors, WorldStaticObjectReader objects,
    WorldScriptObjectProjection scriptObjects, WorldIndoorGroupReader indoor, SacredStairsMap stairsMap)
{
    private const int SectorW = Sector.TileCount;
    private const int SectorH = Sector.TileCount;

    public Sector Decode(SectorCoord coord, KeyxSectorRecord entry, WldxSectorPayload payload)
    {
        var sector = DecodeOutdoor(coord, entry, payload.OutdoorTiles);
        indoor.Read(sector.IndoorTileGroups, coord, payload.IndoorGroups, sector.StaticObjects.Objects);
        return sector;
    }

    private Sector DecodeOutdoor(SectorCoord coord, KeyxSectorRecord entry, byte[] tiles)
    {
        var ground = new TileLayer(SectorW, SectorH);
        var floorOverlays = new FloorOverlayLayer(SectorW, SectorH);
        var liquidSurfaces = new LiquidSurfaceLayer();
        var staticObjects = new StaticObjectLayer();
        var worldObjects = new WorldObjectLayer();
        var stairsCells = new StairsCellLayer();
        var indoorTileGroups = new IndoorTileGroupLayer();
        var pathing = new WorldPathingLayer(SectorW, SectorH);
        var indoorAnchors = new IndoorAnchorLayer(SectorW, SectorH);
        var anchorDeltas = new TileAnchorDeltaLayer(SectorW, SectorH);
        var staticHeads = new TileStaticChainLayer(SectorW, SectorH);
        var visualElevation = new TerrainVisualElevationLayer(SectorW, SectorH);
        var elevation = new TerrainElevationLayer(SectorW, SectorH);
        var bakedLight = new TerrainBakedLightLayer(SectorW, SectorH);
        var staticTileVisits = new List<StaticTileVisit>();
        var worldObjectTileVisits = new List<StaticTileVisit>();
        for (var y = 0; y < SectorH; y++)
        for (var x = 0; x < SectorW; x++)
        {
            var tileOffset = (y * SectorW + x) * WldxTileRecord.Size;
            var tile = WldxTileRecord.FromBytes(tiles.AsSpan(tileOffset, WldxTileRecord.Size));
            ground[x, y] = tile.GroundTileId;
            pathing[x, y] = new WorldPathTile(tile.PathFlags, tile.Properties);
            anchorDeltas[x, y] = (tile.IndoorAnchorDeltaX, tile.IndoorAnchorDeltaY);
            staticHeads[x, y] = tile.StaticChainHeadId;
            if (tile.PathFlags.HasFlag(WorldPathFlags.Indoor))
                indoorAnchors[x, y] = (coord.X * SectorW + x + tile.IndoorAnchorDeltaX,
                    coord.Y * SectorH + y + tile.IndoorAnchorDeltaY);
            visualElevation[x, y] = new TerrainVisualElevationTile(
                tile.VisualElevationLeft,
                tile.VisualElevationTop,
                tile.VisualElevationRight,
                tile.VisualElevationBottom);
            elevation[x, y] = new TerrainElevationTile(
                tile.ElevationNorthWest,
                tile.ElevationNorthEast,
                tile.ElevationSouthWest,
                tile.ElevationSouthEast);
            bakedLight[x, y] = new TerrainBakedLightTile(
                tile.BakedBrightnessNorthWest,
                tile.BakedBrightnessNorthEast,
                tile.BakedBrightnessSouthWest,
                tile.BakedBrightnessSouthEast);
            if (tile.StaticChainHeadId != 0)
            {
                var worldX = coord.X * SectorW + x;
                var worldY = coord.Y * SectorH + y;
                staticTileVisits.Add(new StaticTileVisit(worldX + worldY, worldY, worldX, tile.StaticChainHeadId)
                {
                    IndoorAnchor = tile.PathFlags.HasFlag(WorldPathFlags.Indoor)
                        ? (worldX + tile.IndoorAnchorDeltaX, worldY + tile.IndoorAnchorDeltaY)
                        : null
                });
            }

            if (tile.WorldObjectChainHeadId != 0)
            {
                var worldX = coord.X * SectorW + x;
                var worldY = coord.Y * SectorH + y;
                worldObjectTileVisits.Add(new StaticTileVisit(worldX + worldY, worldY, worldX, tile.WorldObjectChainHeadId)
                {
                    IndoorAnchor = tile.PathFlags.HasFlag(WorldPathFlags.Indoor)
                        ? (worldX + tile.IndoorAnchorDeltaX, worldY + tile.IndoorAnchorDeltaY)
                        : null
                });
            }

            floors.ReadChain(floorOverlays, x, y, tile.FloorChainHeadId);
            LoadLiquidSurface(liquidSurfaces, x, y, tile, entry);
        }

        objects.ReadChains(staticObjects, staticTileVisits);
        objects.ReadChains(worldObjects, worldObjectTileVisits);
        scriptObjects.AddPlacements(worldObjects, coord, indoorAnchors);
        LoadStairsCells(stairsCells, coord);
        return new Sector(
            coord,
            entry.EnvironmentFlags,
            ground,
            floorOverlays,
            liquidSurfaces,
            staticObjects,
            worldObjects,
            stairsCells,
            indoorTileGroups,
            pathing,
            visualElevation,
            elevation,
            bakedLight) { IndoorAnchors = indoorAnchors, TileAnchorDeltas = anchorDeltas, StaticChainHeads = staticHeads };
    }

    private void LoadStairsCells(StairsCellLayer layer, SectorCoord coord)
    {
        var worldX = coord.X * SectorW;
        var worldY = coord.Y * SectorH;
        foreach (var cell in stairsMap.EnumerateCells(worldX, worldY, SectorW, SectorH))
            layer.Add(cell);
    }

    private static void LoadLiquidSurface(
        LiquidSurfaceLayer liquidSurfaces,
        int x,
        int y,
        WldxTileRecord tile,
        KeyxSectorRecord entry)
    {
        if (!tile.Properties.IsLiquid)
            return;

        var styleId = tile.Properties.TerrainSurface switch
        {
            WldxTerrainSurface.LiquidA => entry.LiquidStyleA,
            WldxTerrainSurface.LiquidB => entry.LiquidStyleB,
            _ => throw new InvalidOperationException("A non-liquid WLDX tile reached liquid loading."),
        };
        liquidSurfaces.Add(new LiquidSurface(
            x,
            y,
            tile.Properties,
            styleId,
            tile.VisualElevationLeft,
            tile.VisualElevationTop,
            tile.VisualElevationRight,
            tile.VisualElevationBottom));
    }
}
