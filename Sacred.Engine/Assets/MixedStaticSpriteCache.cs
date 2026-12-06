using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Assets.Paks.Mixed;
using Sacred.Assets.Paks.Texture;
using Sacred.Core.Pak.Items;
using Sacred.Engine.Graphics.Sprites;

namespace Sacred.Engine.Assets;

/// <summary>Shares queued sprite builds between render polling and asynchronous callers.</summary>
internal sealed class MixedStaticSpriteCache(MixedPakArchive archive, WorldSpriteLoadQueue queue,
    MixedStaticSpriteComposer composer, int initialCapacity)
{
    private readonly Dictionary<StaticSpriteAssetKey, StaticSpriteAsset?> _staticSprites = new(initialCapacity);
    private readonly Dictionary<StaticSpriteAssetKey, TaskCompletionSource<StaticSpriteAsset?>> _staticSpriteLoads =
        new(initialCapacity);
    private readonly SemaphoreSlim _staticSpriteLock = new(1, 1);

    public bool TryGetOrRequest(ItemsPakEntry? item, out StaticSpriteAsset? sprite)
    {
        sprite = null;

        if (ResolveKey(item) is not { } key) return true;

        // Render polling must never queue behind a loader publishing its result.
        if (!_staticSpriteLock.Wait(0))
            return false;

        try
        {
            if (_staticSprites.TryGetValue(key, out sprite))
                return true;

            _ = GetOrQueueLoad(key);
            return false;
        }
        finally
        {
            _staticSpriteLock.Release();
        }
    }

    /// <summary>
    /// Resolves a mixed static sprite before a sector texture is submitted. The
    /// caller never holds the sprite-cache lock while awaiting the file load.
    /// </summary>
    public async Task<StaticSpriteAsset?> GetAsync(ItemsPakEntry? item)
    {
        if (ResolveKey(item) is not { } key) return null;

        Task<StaticSpriteAsset?> load;
        await _staticSpriteLock.WaitAsync();
        try
        {
            if (_staticSprites.TryGetValue(key, out var cached))
                return cached;

            load = GetOrQueueLoad(key);
        }
        finally
        {
            _staticSpriteLock.Release();
        }

        return await load;
    }

    private Task<StaticSpriteAsset?> GetOrQueueLoad(StaticSpriteAssetKey key)
    {
        if (!_staticSpriteLoads.TryGetValue(key, out var completion))
        {
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _staticSpriteLoads.Add(key, completion);
            queue.Enqueue(() => LoadAndCacheStaticSpriteAsync(key));
        }

        return completion.Task;
    }


    private StaticSpriteAssetKey? ResolveKey(ItemsPakEntry? item)
    {
        if (item is not { } entry || entry.ModelDesc.MixedBaseGroupId == 0 ||
            archive.ResolveGroupId(entry.ModelDesc.MixedBaseGroupId) is not { } groupId)
            return null;

        var frameCount = Math.Max(1, (int)entry.ModelDesc.StaticSpriteFrameCount);
        var duration = frameCount > 1 ? entry.ModelDesc.StaticSpriteFrameDuration10Ms : (byte)0;
        return new StaticSpriteAssetKey(groupId, frameCount, duration);
    }

    private async Task<StaticSpriteAsset?> LoadAndCacheStaticSpriteAsync(StaticSpriteAssetKey key)
    {
        try
        {
            var sprite = await composer.BuildAsync(key.GroupId, key.FrameCount, key.FrameDuration10Ms);
            if (sprite is not null)
                SpriteTransparentEdgePadding.Apply(
                    sprite.Rgba,
                    sprite.AtlasWidth,
                    sprite.AtlasHeight,
                    sprite.Width,
                    sprite.Height);
            await _staticSpriteLock.WaitAsync();
            try
            {
                _staticSprites[key] = sprite;
                if (_staticSpriteLoads.Remove(key, out var completion))
                    completion.TrySetResult(sprite);
            }
            finally
            {
                _staticSpriteLock.Release();
            }

            return sprite;
        }
        catch
        {
            await _staticSpriteLock.WaitAsync();
            try
            {
                _staticSprites[key] = null;
                if (_staticSpriteLoads.Remove(key, out var completion))
                    completion.TrySetResult(null);
            }
            finally
            {
                _staticSpriteLock.Release();
            }

            return null;
        }
    }

    public void ClearForShutdown()
    {
        _staticSpriteLock.Wait();
        _staticSprites.Clear();
        _staticSpriteLoads.Clear();
    }

    private readonly record struct StaticSpriteAssetKey(
        uint GroupId,
        int FrameCount,
        byte FrameDuration10Ms);
}
