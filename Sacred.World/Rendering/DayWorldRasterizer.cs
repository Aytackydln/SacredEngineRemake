using System.Numerics;
using Sacred.Assets.Paks.Texture;
using Sacred.Assets.Paks.Tiles;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.World.Geometry;

namespace Sacred.World.Rendering;

/// <summary>Builds a deterministic daytime terrain view without a graphics device.</summary>
public sealed class DayWorldRasterizer(
    SacredWorldArchive world,
    ITextureSource textures,
    TilesPakArchive tiles,
    WorldStaticSpriteProvider? staticSprites = null)
{
    private readonly SoftwareTerrainPass _terrain = new(new SoftwareTerrainTileCache(textures, tiles));
    private readonly SoftwareStaticSpritePass? _staticSprites = staticSprites is null ? null : new(textures, staticSprites);
    public bool DrawCenterMarker { get; set; } = true;

    public async Task<DayWorldRenderResult> RenderAsync(
        Vector2 worldCenter,
        int width = 1280,
        int height = 720,
        float zoom = 0.75f,
        CancellationToken cancellationToken = default,
        IndoorTileGroup? activeIndoorGroup = null)
    {
        ValidateViewport(width, height, zoom);

        var centerSector = new SectorCoord(
            (int)MathF.Floor(worldCenter.X / Sector.TileCount),
            (int)MathF.Floor(worldCenter.Y / Sector.TileCount));
        var sectorLoads = new List<Task<Sector?>>(9);
        for (var deltaY = -1; deltaY <= 1; deltaY++)
        for (var deltaX = -1; deltaX <= 1; deltaX++)
            sectorLoads.Add(world.TryLoadSector(new SectorCoord(centerSector.X + deltaX, centerSector.Y + deltaY)));

        var sectors = (await Task.WhenAll(sectorLoads).ConfigureAwait(false))
            .Where(static sector => sector is not null)
            .Select(static sector => sector!)
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();

        var centerIso = IsometricProjection.WorldToIso(worldCenter) + IsometricProjection.TileAnchorOffset;
        var terrainResult = await _terrain.RenderAsync(sectors, centerIso, width, height, zoom, cancellationToken)
            .ConfigureAwait(false);
        var canvas = terrainResult.Canvas;

        var liquidResult = await new WorldLiquidRasterizer(textures)
            .RenderAsync(canvas, sectors, centerIso, width, height, zoom)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var staticResult = _staticSprites is null
            ? default
            : await _staticSprites.RenderAsync(
                    canvas, sectors, centerIso, width, height, zoom, activeIndoorGroup, cancellationToken)
                .ConfigureAwait(false);
        if (DrawCenterMarker)
            canvas.DrawCross(width / 2, height / 2, 6, 255, 224, 128);
        return new DayWorldRenderResult(
            canvas.ToImage(),
            sectors.Length,
            terrainResult.Candidates,
            terrainResult.Rendered,
            terrainResult.Missing,
            staticResult.Candidates,
            staticResult.Rendered,
            staticResult.Missing,
            liquidResult.Candidates,
            liquidResult.Rendered);
    }

    private static void ValidateViewport(int width, int height, float zoom)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (!float.IsFinite(zoom) || zoom <= 0.0f)
            throw new ArgumentOutOfRangeException(nameof(zoom));
    }
}

public sealed record DayWorldRenderResult(
    RgbaImage Image,
    int LoadedSectors,
    int CandidateTiles,
    int RenderedTiles,
    int MissingTiles,
    int StaticCandidateObjects,
    int StaticRenderedObjects,
    int StaticMissingObjects,
    int LiquidCandidateTiles,
    int LiquidRenderedTiles);
