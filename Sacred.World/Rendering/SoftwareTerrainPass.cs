using System.Numerics;
using Sacred.Core.World.Sector;
using Sacred.World.Geometry;

namespace Sacred.World.Rendering;

internal sealed class SoftwareTerrainPass(SoftwareTerrainTileCache tiles)
{
    private const int RenderTileWidth = 96;
    private const int RenderTileHeight = 48;

    public async Task<RenderResult> RenderAsync(IReadOnlyList<Sector> sectors, Vector2 centerIso,
        int width, int height, float zoom, CancellationToken cancellationToken)
    {
        var draws = BuildDraws(sectors, centerIso, width, height, zoom);
        var tileIds = draws
            .SelectMany(static draw => draw.SecondaryTileId == 0
                ? new[] { draw.PrimaryTileId }
                : new[] { draw.PrimaryTileId, draw.SecondaryTileId })
            .Distinct()
            .ToArray();
        await Task.WhenAll(tileIds.Select(tiles.GetAsync)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var canvas = new RgbaCanvas(width, height, 12, 15, 17);
        var rendered = 0;
        var missing = 0;
        foreach (var draw in draws)
        {
            var primary = await tiles.GetAsync(draw.PrimaryTileId).ConfigureAwait(false);
            if (primary is null)
            {
                missing++;
                continue;
            }

            SoftwareTerrainTileCache.TerrainTileSource? secondary = null;
            if (draw.SecondaryTileId != 0)
                secondary = await tiles.GetAsync(draw.SecondaryTileId).ConfigureAwait(false);
            canvas.DrawTerrainDiamond(
                primary.Texture,
                primary.SourceX,
                primary.SourceY,
                secondary?.Texture,
                secondary?.SourceX ?? 0,
                secondary?.SourceY ?? 0,
                draw.ScreenX,
                draw.ScreenY,
                RenderTileWidth * zoom,
                RenderTileHeight * zoom);
            rendered++;
        }

        return new(canvas, draws.Count, rendered, missing);
    }

    private static List<WorldTileDraw> BuildDraws(
        IReadOnlyList<Sector> sectors,
        Vector2 centerIso,
        int width,
        int height,
        float zoom)
    {
        var ground = new List<WorldTileDraw>(sectors.Count * Sector.TileCount * Sector.TileCount);
        var floors = new List<WorldTileDraw>();
        foreach (var sector in sectors)
        {
            var sectorOriginX = sector.Coord.X * Sector.TileCount;
            var sectorOriginY = sector.Coord.Y * Sector.TileCount;
            for (var localY = 0; localY < Sector.TileCount; localY++)
            for (var localX = 0; localX < Sector.TileCount; localX++)
            {
                var worldX = sectorOriginX + localX;
                var worldY = sectorOriginY + localY;
                var iso = IsometricProjection.WorldToIso(worldX, worldY);
                var screenX = width * 0.5f + (iso.X - centerIso.X) * zoom;
                var screenY = height * 0.5f + (iso.Y - centerIso.Y) * zoom;
                if (screenX >= width || screenY >= height ||
                    screenX + RenderTileWidth * zoom <= 0 || screenY + RenderTileHeight * zoom <= 0)
                {
                    continue;
                }

                ground.Add(new WorldTileDraw(
                    worldX + worldY,
                    worldY,
                    0,
                    screenX,
                    screenY,
                    sector.Ground[localX, localY],
                    0));
                foreach (var floor in sector.FloorOverlays[localX, localY])
                {
                    floors.Add(new WorldTileDraw(
                        worldX + worldY,
                        worldY,
                        floor.ChainDepth,
                        screenX,
                        screenY,
                        floor.PrimaryTileId,
                        floor.SecondaryTileId));
                }
            }
        }

        ground.Sort(CompareDraws);
        floors.Sort(CompareDraws);
        ground.AddRange(floors);
        return ground;
    }

    private static int CompareDraws(WorldTileDraw left, WorldTileDraw right)
    {
        var depth = left.Depth.CompareTo(right.Depth);
        if (depth != 0)
            return depth;
        var worldY = left.WorldY.CompareTo(right.WorldY);
        return worldY != 0 ? worldY : left.ChainDepth.CompareTo(right.ChainDepth);
    }

    private readonly record struct WorldTileDraw(
        int Depth,
        int WorldY,
        int ChainDepth,
        float ScreenX,
        float ScreenY,
        uint PrimaryTileId,
        uint SecondaryTileId);

    public readonly record struct RenderResult(RgbaCanvas Canvas, int Candidates, int Rendered, int Missing);
}
