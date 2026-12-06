using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Assets.Paks.Texture;

namespace Sacred.Engine.Assets;

/// <summary>Shares scheduled texture loads and retains decoded results in a bounded LRU.</summary>
internal sealed class TextureAssetCache(PrioritizedAssetLoadScheduler scheduler, int maxCacheEntries)
{
    private sealed record Entry(TextureAsset Asset, LinkedListNode<string> Node);

    private readonly Dictionary<string, Entry> _cache = new(maxCacheEntries, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<TextureAsset>> _loads = new(maxCacheEntries, StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _lru = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<TextureAsset> LoadAsync(ITextureSource archive, string textureName, AssetLoadPriority priority,
        CancellationToken cancellationToken)
    {
        Task<TextureAsset> loadTask;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(textureName, out var cached))
            {
                _lru.Remove(cached.Node);
                _lru.AddFirst(cached.Node);
                return cached.Asset;
            }

            if (_loads.TryGetValue(textureName, out var existingLoadTask))
            {
                loadTask = existingLoadTask;
            }
            else
            {
                loadTask = scheduler.Schedule(
                    priority,
                    () => LoadAndCacheAsync(archive, textureName));
                _loads[textureName] = loadTask;
            }
        }
        finally
        {
            _gate.Release();
        }

        return await (cancellationToken.CanBeCanceled ? loadTask.WaitAsync(cancellationToken) : loadTask)
            .ConfigureAwait(false);
    }

    private async Task<TextureAsset> LoadAndCacheAsync(ITextureSource archive, string textureName)
    {
        TextureAsset asset;
        try
        {
            asset = await archive.LoadTextureAsync(textureName).ConfigureAwait(false);
        }
        catch
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _loads.Remove(textureName);
            }
            finally
            {
                _gate.Release();
            }

            throw;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(textureName, out var cached))
                return cached.Asset;

            var node = new LinkedListNode<string>(textureName);
            _lru.AddFirst(node);
            _cache[textureName] = new Entry(asset, node);
            EvictOldEntries();

            return asset;
        }
        finally
        {
            _loads.Remove(textureName);
            _gate.Release();
        }
    }

    private void EvictOldEntries()
    {
        while (_cache.Count > maxCacheEntries && _lru.Last is { } last)
        {
            _cache.Remove(last.Value);
            _lru.RemoveLast();
        }
    }

    public void Release(string textureName, TextureAsset asset)
    {
        // Called after the pixels have reached upload buffers, including from the copy worker.
        // Missing this opportunistic trim is harmless: the bounded LRU will evict it later.
        if (!_gate.Wait(0))
            return;
        try
        {
            if (!_cache.TryGetValue(textureName, out var cached) ||
                !ReferenceEquals(cached.Asset, asset))
            {
                return;
            }

            _cache.Remove(textureName);
            _lru.Remove(cached.Node);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void ClearForShutdown()
    {
        _gate.Wait();
        _cache.Clear();
        _loads.Clear();
        _lru.Clear();
    }
}
