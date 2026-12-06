using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Assets.Paks.Texture;

namespace Sacred.Engine.Assets;

/// <summary>Supplies decoded textures with their priority and retention policies.</summary>
internal sealed class EngineTextureAssets(TexturePakArchive archive, PrioritizedAssetLoadScheduler scheduler)
{
    private readonly TextureAssetCache _textures = new(scheduler, 64);
    private readonly TextureAssetCache _modelTextures = new(scheduler, 128);
    internal TexturePakArchive Archive { get; } = archive;
    internal ITextureSource? SourceOverride { get; set; }

    public Task<TextureAsset> LoadTextureAsync(string textureName, CancellationToken cancellationToken = default) =>
        LoadTextureAsync(textureName, AssetLoadPriority.Visible, cancellationToken);

    internal Task<TextureAsset> LoadTextureAsync(string textureName, AssetLoadPriority priority,
        CancellationToken cancellationToken = default) =>
        _textures.LoadAsync(SourceOverride ?? Archive, textureName, priority, cancellationToken);

    public Task<TextureAsset> LoadTextureAsync(uint textureId, CancellationToken cancellationToken = default) =>
        LoadTextureAsync(textureId, AssetLoadPriority.Visible, cancellationToken);

    internal Task<TextureAsset> LoadTerrainTextureAsync(string textureName, CancellationToken cancellationToken = default) =>
        LoadTextureAsync(textureName, AssetLoadPriority.Background, cancellationToken);

    internal Task<TextureAsset> LoadTextureAsync(uint textureId, AssetLoadPriority priority,
        CancellationToken cancellationToken = default) =>
        Archive.TryGetTextureName(textureId, out var textureName)
            ? LoadTextureAsync(textureName, priority, cancellationToken)
            : Task.FromException<TextureAsset>(new FileNotFoundException($"Texture entry #{textureId} was not found."));

    public Task<TextureAsset> LoadModelTextureAsync(string textureName, CancellationToken cancellationToken = default) =>
        _modelTextures.LoadAsync(SourceOverride ?? Archive, textureName, AssetLoadPriority.Critical, cancellationToken);

    public void ReleaseModelTexture(string textureName, TextureAsset asset) => _modelTextures.Release(textureName, asset);

    public void ClearForShutdown()
    {
        _textures.ClearForShutdown();
        _modelTextures.ClearForShutdown();
    }
}
