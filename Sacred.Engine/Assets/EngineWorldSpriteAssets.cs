using System.Threading.Tasks;
using Sacred.Assets.Paks.Mixed;
using Sacred.Assets.Paks.Texture;
using Sacred.Particles;

namespace Sacred.Engine.Assets;

/// <summary>Owns the world-sprite queue and its static, particle, and animated texture loaders.</summary>
internal sealed class EngineWorldSpriteAssets
{
    private readonly EngineAssetCatalog _catalog;
    private readonly WorldSpriteLoadQueue _loadQueue = new();
    private readonly MixedStaticSpriteCache _staticSprites;
    private readonly MiniObjectSpriteLoader _miniObjectSprites;
    private readonly WorldParticleSpriteLoader _worldParticleSprites;
    private readonly StaticShadowAtlasLoader _staticShadowAtlas;
    private readonly TextureFrameSequenceCache _textureSequences;

    public EngineWorldSpriteAssets(EngineAssetCatalog catalog, MixedPakArchive mixedPak, EngineTextureAssets textures, int initialCapacity)
    {
        _catalog = catalog;
        _staticSprites = new(mixedPak, _loadQueue,
            new MixedStaticSpriteComposer(mixedPak, name => textures.LoadTextureAsync(name)), initialCapacity);
        _miniObjectSprites = new(textureId => textures.LoadTextureAsync(textureId, AssetLoadPriority.Visible), _loadQueue);
        _worldParticleSprites = new(textureName => textures.LoadTextureAsync(textureName, AssetLoadPriority.Background), _loadQueue);
        _staticShadowAtlas = new(textureName => textures.LoadTextureAsync(textureName, AssetLoadPriority.Background), _loadQueue);
        _textureSequences = new(name => textures.LoadTerrainTextureAsync(name));
    }

    public bool TryGetStaticSpriteOrRequest(uint typeId, out StaticSpriteAsset? sprite) =>
        _staticSprites.TryGetOrRequest(_catalog.GetItem(typeId), out sprite);

    public Task<StaticSpriteAsset?> GetStaticSpriteAsync(uint typeId) => _staticSprites.GetAsync(_catalog.GetItem(typeId));

    public bool TryGetMiniObjectSpriteOrRequest(
        uint typeId,
        byte sourceX,
        byte sourceY,
        byte sourceSize,
        byte animationFrameDurationTicks,
        byte animationFrameCount,
        out StaticSpriteAsset? sprite)
    {
        sprite = null;
        var item = _catalog.GetItem(typeId);
        return item is null || _miniObjectSprites.TryGetOrRequest(
            item.Value,
            sourceX,
            sourceY,
            sourceSize,
            animationFrameDurationTicks,
            animationFrameCount,
            out sprite);
    }

    /// <summary>Waits for the static or mini-object source used by a static-world record.</summary>
    public async Task<StaticSpriteAsset?> GetStaticWorldSpriteAsync(
        uint typeId,
        byte sourceX,
        byte sourceY,
        byte sourceSize,
        byte animationFrameDurationTicks,
        byte animationFrameCount)
    {
        var sprite = await GetStaticSpriteAsync(typeId);
        if (sprite is not null)
            return sprite;

        var item = _catalog.GetItem(typeId);
        return item is null
            ? null
            : await _miniObjectSprites.GetAsync(
                item.Value,
                sourceX,
                sourceY,
                sourceSize,
                animationFrameDurationTicks,
                animationFrameCount);
    }

    public bool TryGetWorldParticleSpriteOrRequest(
        ParticleSpriteReference reference,
        out StaticSpriteAsset? sprite) =>
        _worldParticleSprites.TryGetOrRequest(reference, out sprite);

    public bool TryGetStaticShadowAtlasOrRequest(out StaticSpriteAsset? atlas) =>
        _staticShadowAtlas.TryGetOrRequest(out atlas);

    public bool TryGetTextureFrameSequenceOrRequest(string frameNameFormat, int frameCount, out TextureFrameSequenceAsset? sequence) =>
        _textureSequences.TryGetOrRequest(frameNameFormat, frameCount, out sequence);

    public void StopQueue() => _loadQueue.Dispose();

    public void ClearForShutdown()
    {
        _staticSprites.ClearForShutdown();
        _miniObjectSprites.Clear();
        _worldParticleSprites.Clear();
        _staticShadowAtlas.Clear();
        _textureSequences.ClearForShutdown();
    }
}
