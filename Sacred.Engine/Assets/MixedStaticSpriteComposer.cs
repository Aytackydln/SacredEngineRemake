using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Sacred.Assets.Paks.Mixed;
using Sacred.Assets.Paks.Texture;
using Sacred.Engine.Graphics.Sprites;

namespace Sacred.Engine.Assets;

internal sealed class MixedStaticSpriteComposer(MixedPakArchive archive, Func<string, Task<TextureAsset>> loadTexture)
{
    public async Task<StaticSpriteAsset?> BuildAsync(uint baseGroupId, int frameCount, byte frameDuration10Ms)
    {
        var frames = new StaticSpriteAsset[frameCount];
        for (var frameIndex = 0; frameIndex < frames.Length; frameIndex++)
        {
            var groupId = checked(baseGroupId + (uint)frameIndex);
            var frame = await BuildStaticSpriteFrameAsync(groupId);
            if (frame is null)
                return null;

            frames[frameIndex] = frame;
        }

        if (frames.Length == 1)
            return frames[0];

        var minX = frames.Min(static frame => -frame.AnchorX);
        var minY = frames.Min(static frame => -frame.AnchorY);
        var maxX = frames.Max(static frame => -frame.AnchorX + frame.Width);
        var maxY = frames.Max(static frame => -frame.AnchorY + frame.Height);
        var width = Math.Max(1, maxX - minX);
        var height = Math.Max(1, maxY - minY);
        var atlasColumns = TextureFrameAtlasLayout.CalculateColumns(width, height, frames.Length);
        var atlasRows = TextureFrameAtlasLayout.CalculateRows(frames.Length, atlasColumns);
        var atlasWidth = checked(width * atlasColumns);
        var atlasHeight = checked(height * atlasRows);
        var rgba = new byte[checked(atlasWidth * atlasHeight * 4)];

        for (var frameIndex = 0; frameIndex < frames.Length; frameIndex++)
        {
            var frame = frames[frameIndex];
            var destX = frameIndex % atlasColumns * width - frame.AnchorX - minX;
            var destY = frameIndex / atlasColumns * height - frame.AnchorY - minY;
            for (var y = 0; y < frame.Height; y++)
            {
                Buffer.BlockCopy(
                    frame.Rgba,
                    y * frame.Width * 4,
                    rgba,
                    ((destY + y) * atlasWidth + destX) * 4,
                    frame.Width * 4);
            }
        }

        return new StaticSpriteAsset(
            baseGroupId,
            width,
            height,
            -minX,
            -minY,
            rgba,
            frames.Length,
            frameDuration10Ms * 0.01f,
            frames[0].PlacementX,
            frames[0].PlacementY);
    }

    private async Task<StaticSpriteAsset?> BuildStaticSpriteFrameAsync(uint groupId)
    {
        var group = archive.GetGroupInfo(groupId);
        if (group is null || group.Pieces.Count == 0)
            return null;
        var pieces = group.Pieces;

        var blits = new List<StaticSpriteBlit>();
        int? minX = null;
        int? minY = null;
        int? maxX = null;
        int? maxY = null;

        foreach (var piece in pieces)
        {
            if (string.IsNullOrWhiteSpace(piece.AtlasName))
                continue;

            TextureAsset atlas;
            try
            {
                atlas = await loadTexture(piece.AtlasName);
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or NotSupportedException)
            {
                continue;
            }

            var sourceLeft = Math.Clamp((int)MathF.Round(MathF.Min(piece.Uv0, piece.Uv2) * atlas.Width), 0, atlas.Width);
            var sourceTop = Math.Clamp((int)MathF.Round(MathF.Min(piece.Uv1, piece.Uv3) * atlas.Height), 0, atlas.Height);
            var sourceRight = Math.Clamp((int)MathF.Round(MathF.Max(piece.Uv0, piece.Uv2) * atlas.Width), 0, atlas.Width);
            var sourceBottom = Math.Clamp((int)MathF.Round(MathF.Max(piece.Uv1, piece.Uv3) * atlas.Height), 0, atlas.Height);
            if (sourceRight <= sourceLeft || sourceBottom <= sourceTop)
                continue;

            var destLeft = Math.Min(piece.Left, piece.Right);
            var destTop = Math.Min(piece.Top, piece.Bottom);
            var destRight = Math.Max(piece.Left, piece.Right);
            var destBottom = Math.Max(piece.Top, piece.Bottom);
            if (destRight <= destLeft || destBottom <= destTop)
                continue;

            blits.Add(new StaticSpriteBlit(
                atlas,
                sourceLeft,
                sourceTop,
                sourceRight,
                sourceBottom,
                destLeft,
                destTop,
                destRight,
                destBottom));

            minX = minX is null ? destLeft : Math.Min(minX.Value, destLeft);
            minY = minY is null ? destTop : Math.Min(minY.Value, destTop);
            maxX = maxX is null ? destRight : Math.Max(maxX.Value, destRight);
            maxY = maxY is null ? destBottom : Math.Max(maxY.Value, destBottom);
        }

        if (blits.Count == 0 || minX is null || minY is null || maxX is null || maxY is null)
            return null;

        var width = Math.Max(1, maxX.Value - minX.Value);
        var height = Math.Max(1, maxY.Value - minY.Value);
        var rgba = new byte[width * height * 4];

        var compositionStarted = Stopwatch.GetTimestamp();
        foreach (var blit in blits)
        {
            BlitTextureRegion(
                blit.Atlas,
                rgba,
                width,
                height,
                blit.SourceLeft,
                blit.SourceTop,
                blit.SourceRight,
                blit.SourceBottom,
                blit.DestLeft - minX.Value,
                blit.DestTop - minY.Value,
                blit.DestRight - blit.DestLeft,
                blit.DestBottom - blit.DestTop);
        }
        StaticSpriteCompositionStatistics.Record(compositionStarted, blits.Count);

        return new StaticSpriteAsset(
            groupId,
            width,
            height,
            -minX.Value,
            -minY.Value,
            rgba,
            placementX: group.PlacementX,
            placementY: group.PlacementY);
    }

    private static void BlitTextureRegion(
        TextureAsset source,
        byte[] dest,
        int destWidth,
        int destHeight,
        int sourceLeft,
        int sourceTop,
        int sourceRight,
        int sourceBottom,
        int destX,
        int destY,
        int width,
        int height)
    {
        for (var y = 0; y < height; y++)
        {
            var dy = destY + y;
            if (dy < 0 || dy >= destHeight)
                continue;

            var sy = sourceTop + y * (sourceBottom - sourceTop) / height;
            for (var x = 0; x < width; x++)
            {
                var dx = destX + x;
                if (dx < 0 || dx >= destWidth)
                    continue;

                var sx = sourceLeft + x * (sourceRight - sourceLeft) / width;
                var si = (sy * source.Width + sx) * 4;
                var alpha = source.Rgba8[si + 3];
                if (alpha == 0)
                    continue;

                var di = (dy * destWidth + dx) * 4;
                if (alpha == 255 || dest[di + 3] == 0)
                {
                    dest[di + 0] = source.Rgba8[si + 0];
                    dest[di + 1] = source.Rgba8[si + 1];
                    dest[di + 2] = source.Rgba8[si + 2];
                    dest[di + 3] = alpha;
                    continue;
                }

                var destAlpha = dest[di + 3];
                var inverse = 255 - alpha;
                var outAlpha = alpha + destAlpha * inverse / 255;
                if (outAlpha == 0)
                    continue;

                var destFactor = destAlpha * inverse / 255;
                dest[di + 0] = (byte)((source.Rgba8[si + 0] * alpha + dest[di + 0] * destFactor) / outAlpha);
                dest[di + 1] = (byte)((source.Rgba8[si + 1] * alpha + dest[di + 1] * destFactor) / outAlpha);
                dest[di + 2] = (byte)((source.Rgba8[si + 2] * alpha + dest[di + 2] * destFactor) / outAlpha);
                dest[di + 3] = (byte)outAlpha;
            }
        }
    }

    private sealed record StaticSpriteBlit(
        TextureAsset Atlas,
        int SourceLeft,
        int SourceTop,
        int SourceRight,
        int SourceBottom,
        int DestLeft,
        int DestTop,
        int DestRight,
        int DestBottom);
}
