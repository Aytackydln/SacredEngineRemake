using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Assets.Paks.Texture;
using Sacred.Engine.Graphics.Sprites;

namespace Sacred.Engine.Assets;

internal sealed class TextureFrameSequenceCache(Func<string, Task<TextureAsset>> loadFrame)
{
    private readonly Dictionary<string, TextureFrameSequenceAsset?> _textureFrameSequences =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<TextureFrameSequenceAsset?>> _textureFrameSequenceLoads =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _textureFrameSequenceLock = new(1, 1);

    public bool TryGetOrRequest(
        string frameNameFormat,
        int frameCount,
        out TextureFrameSequenceAsset? sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(frameNameFormat);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);

        var key = TextureFrameSequenceCacheKey(frameNameFormat, frameCount);
        sequence = null;
        // A missed non-blocking poll is retried by the terrain snapshot builder next frame.
        if (!_textureFrameSequenceLock.Wait(0))
            return false;

        try
        {
            if (_textureFrameSequences.TryGetValue(key, out sequence))
                return true;

            if (!_textureFrameSequenceLoads.ContainsKey(key))
            {
                // This method only orchestrates individually scheduled texture loads. Starting it
                // directly avoids consuming a shared thread-pool worker merely to await them.
                _textureFrameSequenceLoads[key] =
                    LoadAndCacheTextureFrameSequenceAsync(key, frameNameFormat, frameCount);
            }

            return false;
        }
        finally
        {
            _textureFrameSequenceLock.Release();
        }
    }

    private async Task<TextureFrameSequenceAsset?> LoadAndCacheTextureFrameSequenceAsync(
        string key,
        string frameNameFormat,
        int frameCount)
    {
        try
        {
            var sequence = await BuildTextureFrameSequenceAsync(frameNameFormat, frameCount).ConfigureAwait(false);
            await _textureFrameSequenceLock.WaitAsync().ConfigureAwait(false);
            try
            {
                _textureFrameSequences[key] = sequence;
            }
            finally
            {
                _textureFrameSequenceLoads.Remove(key);
                _textureFrameSequenceLock.Release();
            }

            return sequence;
        }
        catch
        {
            await _textureFrameSequenceLock.WaitAsync().ConfigureAwait(false);
            try
            {
                _textureFrameSequenceLoads.Remove(key);
                _textureFrameSequences[key] = null;
            }
            finally
            {
                _textureFrameSequenceLock.Release();
            }

            return null;
        }
    }

    private async Task<TextureFrameSequenceAsset> BuildTextureFrameSequenceAsync(
        string frameNameFormat,
        int frameCount)
    {
        TextureAsset? firstFrame = null;
        byte[]? atlas = null;
        var frameByteCount = 0;
        var atlasWidth = 0;
        var atlasColumns = 1;

        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var frameName = string.Format(CultureInfo.InvariantCulture, frameNameFormat, frameIndex);
            var frame = await loadFrame(frameName).ConfigureAwait(false);
            if (firstFrame is null)
            {
                firstFrame = frame;
                frameByteCount = checked(frame.Width * frame.Height * 4);
                atlasColumns = TextureFrameAtlasLayout.CalculateColumns(frame.Width, frame.Height, frameCount);
                var atlasRows = TextureFrameAtlasLayout.CalculateRows(frameCount, atlasColumns);
                atlasWidth = checked(frame.Width * atlasColumns);
                atlas = new byte[checked(atlasWidth * frame.Height * atlasRows * 4)];
            }
            else if (frame.Width != firstFrame.Width || frame.Height != firstFrame.Height)
            {
                throw new InvalidDataException(
                    $"Texture frame '{frame.Name}' is {frame.Width}x{frame.Height}; " +
                    $"sequence '{frameNameFormat}' starts at {firstFrame.Width}x{firstFrame.Height}.");
            }

            if (frame.Rgba8.Length != frameByteCount)
                throw new InvalidDataException($"Texture frame '{frame.Name}' has an invalid decoded byte count.");

            var frameColumn = frameIndex % atlasColumns;
            var frameRow = frameIndex / atlasColumns;
            for (var y = 0; y < frame.Height; y++)
            {
                frame.Rgba8.AsSpan(y * frame.Width * 4, frame.Width * 4).CopyTo(
                    atlas!.AsSpan(
                        ((frameRow * frame.Height + y) * atlasWidth + frameColumn * frame.Width) * 4,
                        frame.Width * 4));
            }
        }

        return new TextureFrameSequenceAsset(
            TextureFrameSequenceCacheKey(frameNameFormat, frameCount),
            firstFrame!.Width,
            firstFrame.Height,
            frameCount,
            atlas!);
    }

    private static string TextureFrameSequenceCacheKey(string frameNameFormat, int frameCount) =>
        $"{frameCount}:{frameNameFormat}";

    public void ClearForShutdown()
    {
        _textureFrameSequenceLock.Wait();
        _textureFrameSequences.Clear();
        _textureFrameSequenceLoads.Clear();
    }
}
