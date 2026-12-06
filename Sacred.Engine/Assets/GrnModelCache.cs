using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Assets.Paks.Models;
using Sacred.Granny.Abstractions;
using Sacred.Granny.Assets;

namespace Sacred.Engine.Assets;

/// <summary>Caches extracted models by archive name and mesh extraction mode.</summary>
internal sealed class GrnModelCache(ModelsPakArchive archive, PrioritizedAssetLoadScheduler scheduler, int initialCapacity)
{
    private readonly Dictionary<string, GrnAsset> _grnModels = new(initialCapacity, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<GrnAsset>> _grnModelLoads = new(initialCapacity, StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _modelLock = new(1, 1);

    public async Task<GrnAsset> LoadAsync(
        string relativePath,
        GrnMeshExtractionMode meshExtractionMode,
        AssetLoadPriority priority,
        CancellationToken cancellationToken = default)
    {
        var key = Path.GetFileName(relativePath);
        var cacheKey = ModelCacheKey(key, meshExtractionMode);

        Task<GrnAsset> loadTask;
        await _modelLock.WaitAsync(cancellationToken);
        try
        {
            if (_grnModels.TryGetValue(cacheKey, out var cached))
                return cached;

            if (_grnModelLoads.TryGetValue(cacheKey, out var existingLoadTask))
            {
                loadTask = existingLoadTask;
            }
            else
            {
                loadTask = scheduler.Schedule(
                    priority,
                    () => LoadAndCacheGrnModelAsync(key, cacheKey, meshExtractionMode));
                _grnModelLoads[cacheKey] = loadTask;
            }
        }
        finally
        {
            _modelLock.Release();
        }

        return await (cancellationToken.CanBeCanceled ? loadTask.WaitAsync(cancellationToken) : loadTask);
    }

    private async Task<GrnAsset> LoadAndCacheGrnModelAsync(
        string key,
        string cacheKey,
        GrnMeshExtractionMode meshExtractionMode)
    {
        GrnAsset asset;
        try
        {
            asset = await archive.LoadModelAsync(key, meshExtractionMode);
        }
        catch
        {
            await _modelLock.WaitAsync();
            try
            {
                _grnModelLoads.Remove(cacheKey);
            }
            finally
            {
                _modelLock.Release();
            }

            throw;
        }

        await _modelLock.WaitAsync();
        try
        {
            if (_grnModels.TryGetValue(cacheKey, out var cached))
                return cached;

            _grnModels.Add(cacheKey, asset);
            return asset;
        }
        finally
        {
            _grnModelLoads.Remove(cacheKey);
            _modelLock.Release();
        }
    }

    public async Task<GrnAsset> LoadAttachmentAsync(
        string relativePath,
        CancellationToken cancellationToken)
    {
        var key = Path.GetFileName(relativePath);
        var cacheKey = ModelCacheKey(key, GrnMeshExtractionMode.PrimarySlice);

        await _modelLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_grnModels.TryGetValue(cacheKey, out var cached))
                return cached;
        }
        finally
        {
            _modelLock.Release();
        }

        var asset = await archive
            .LoadModelAsync(key, GrnMeshExtractionMode.PrimarySlice, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        await _modelLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_grnModels.TryGetValue(cacheKey, out var cached))
                return cached;

            _grnModels.Add(cacheKey, asset);
            return asset;
        }
        finally
        {
            _modelLock.Release();
        }
    }

    private static string ModelCacheKey(string modelName, GrnMeshExtractionMode meshExtractionMode) =>
        $"{meshExtractionMode}:{modelName}";

    public void ClearForShutdown()
    {
        _modelLock.Wait();
        _grnModels.Clear();
        _grnModelLoads.Clear();
    }
}
