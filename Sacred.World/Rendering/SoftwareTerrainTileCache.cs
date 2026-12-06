using Sacred.Assets.Paks.Texture;
using Sacred.Assets.Paks.Tiles;

namespace Sacred.World.Rendering;

/// <summary>Resolves terrain tile IDs to shared decoded atlas tiles.</summary>
internal sealed class SoftwareTerrainTileCache(ITextureSource textures, TilesPakArchive tiles)
{
    private const int SourceTileWidth = 100;
    private const int SourceTileHeight = 50;
    private static readonly (int X, int Y)[] TilePositions =
    [
        (0, 0), (104, 0), (52, 25), (156, 25),
        (0, 50), (104, 50), (52, 75), (156, 75),
        (0, 100), (104, 100), (52, 125), (156, 125),
        (0, 150), (104, 150), (52, 175), (156, 175),
        (0, 200), (104, 200)
    ];

    private readonly Dictionary<uint, Task<TerrainTileSource?>> _tileSourceLoads = [];
    public Task<TerrainTileSource?> GetAsync(uint tileId)
    {
        lock (_tileSourceLoads)
        {
            if (_tileSourceLoads.TryGetValue(tileId, out var load))
                return load;
            load = LoadTileSourceAsync(tileId);
            _tileSourceLoads.Add(tileId, load);
            return load;
        }
    }

    private async Task<TerrainTileSource?> LoadTileSourceAsync(uint tileId)
    {
        var definition = tiles.Get(tileId);
        if (definition is null || string.IsNullOrWhiteSpace(definition.Value.FileName))
            return null;
        try
        {
            var texture = await textures.LoadTextureAsync(definition.Value.FileName).ConfigureAwait(false);
            var position = TilePositions[(int)(definition.Value.TileNumber % TilePositions.Length)];
            return position.X + SourceTileWidth <= texture.Width && position.Y + SourceTileHeight <= texture.Height
                ? new TerrainTileSource(texture, position.X, position.Y)
                : null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    public sealed record TerrainTileSource(TextureAsset Texture, int SourceX, int SourceY);
}
