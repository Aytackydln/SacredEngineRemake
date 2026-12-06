using System;
using System.Collections.Generic;
using Sacred.Core.World.Sector;
using Sacred.Engine.Rendering;
using Sacred.Shaders;
using Sacred.World.Geometry;

namespace Sacred.Engine.Graphics.Sprites;

/// <summary>Writes resident liquid sprites and their contiguous sector draw ranges.</summary>
internal static class Dx12LiquidInstanceWriter
{
    public static unsafe int Write(int renderWidth, int renderHeight, ReadOnlySpan<TerrainLiquidSprite> liquidSpan,
        List<LiquidSpriteDrawRange> ranges, Dx12SpriteTextureCache textureCache, WorldScreenTransform screenTransform,
        StaticSpriteInstance* instances)
    {
        var instanceCount = 0;
        var rangeStart = 0;
        SectorCoord? rangeSector = null;

        for (var index = 0; index < liquidSpan.Length; index++)
        {
            ref readonly var sprite = ref liquidSpan[index];
            if (rangeSector != sprite.SectorCoord)
            {
                if (rangeSector is not null && instanceCount > rangeStart)
                {
                    ranges.Add(new LiquidSpriteDrawRange(
                        rangeSector.Value,
                        rangeStart,
                        instanceCount - rangeStart));
                }

                rangeSector = sprite.SectorCoord;
                rangeStart = instanceCount;
            }

            var animation = sprite.Animation;
            if (!textureCache.TryGetLiquidSlot(animation, out var textureSlot))
                continue;

            var drawPosition = screenTransform.ToScreen(sprite.IsoX, sprite.IsoY);
            var drawWidth = screenTransform.Scale(sprite.Width);
            var drawHeight = screenTransform.Scale(sprite.Height);
            if (!SpriteViewport.Intersects(
                    drawPosition.X,
                    drawPosition.Y,
                    drawWidth,
                    drawHeight,
                    renderWidth,
                    renderHeight))
            {
                continue;
            }

            instances[instanceCount++] = new StaticSpriteInstance(
                drawPosition.X,
                drawPosition.Y,
                drawWidth,
                drawHeight,
                1.0f,
                textureSlot,
                (uint)animation.FrameCount,
                sprite.TextureVariant,
                0,
                0,
                0,
                0,
                sprite.AnimationPeriodSeconds,
                sprite.AlphaLeft / 255.0f,
                sprite.AlphaTop / 255.0f,
                sprite.AlphaRight / 255.0f,
                sprite.AlphaBottom / 255.0f,
                (uint)animation.AtlasColumns,
                (uint)animation.AtlasRows);
        }

        if (rangeSector is not null && instanceCount > rangeStart)
        {
            ranges.Add(new LiquidSpriteDrawRange(
                rangeSector.Value,
                rangeStart,
                instanceCount - rangeStart));
        }

        return instanceCount;
    }
}
