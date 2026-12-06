using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Sacred.Assets.Paks.Texture;
using Sacred.Engine.Rendering;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.Granny.Diagnostics;
using Sacred.Shaders;
using Sacred.World.Geometry;

namespace Sacred.Engine.Graphics.Sprites;

/// <summary>Writes the painter-ordered static stream and its frame-local batch ranges.</summary>
internal static class Dx12StaticSpriteInstanceWriter
{
    private const float PainterDepthScale = 1.0f / 4096.0f;
    private static readonly int SpriteInstanceStride = Marshal.SizeOf<StaticSpriteInstance>();

    public static unsafe WorldSpriteBatch Write(ReadOnlySpan<TerrainStaticSprite> staticSpan,
        int staticStartInstance, StaticSpriteInstance* instances, StaticSpriteShadowInstance* shadowInstances,
        Dx12SpriteFrameState state, Dx12SpriteTextureCache textureCache, SacredCamera camera,
        WorldScreenTransform screenTransform, PlayerOcclusionProbe playerOcclusion,
        uint? highlightedStaticObjectId, int renderWidth, int renderHeight)
    {
        var cutouts = textureCache.Cutouts;
        var instanceCount = staticStartInstance;
        int? highlightedStaticInstance = null;
        var highlightedStaticIsUnlit = false;
        var staticRanges = state.StaticRanges;
        var submissions = state.Submissions;
        staticRanges.Clear();
        submissions.Clear();
        StaticSpriteAsset? slotAsset = null;
        var slotAssetSlot = 0u;
        var rangeWriter = new Dx12StaticSpriteRangeWriter(staticRanges);
        var shadowWriter = new Dx12SpriteShadowWriter(textureCache, screenTransform, renderWidth, renderHeight, shadowInstances);
        var cutoutCount = 0;
        var quadPixels = 0.0;
        var originalQuadPixels = 0.0;

        for (var index = 0; index < staticSpan.Length; index++)
        {
            ref readonly var sprite = ref staticSpan[index];
            var asset = sprite.Sprite;
            var textureSlot = 0u;
            if (!sprite.IsEmbeddedInTerrain)
            {
                // Runs of sprites share an atlas; a resident asset's slot cannot change inside one build.
                if (ReferenceEquals(asset, slotAsset))
                    textureSlot = slotAssetSlot;
                else if (textureCache.TryGetStaticSlot(asset, out textureSlot))
                {
                    slotAsset = asset;
                    slotAssetSlot = textureSlot;
                }
                else
                    continue;
            }

            var drawPosition = screenTransform.ToScreen(sprite.IsoX, sprite.IsoY);
            var drawWidth = screenTransform.Scale(sprite.RenderWidth);
            var drawHeight = screenTransform.Scale(sprite.RenderHeight);
            var spriteVisible = !sprite.IsEmbeddedInTerrain &&
                                SpriteViewport.Intersects(
                                    drawPosition.X,
                                    drawPosition.Y,
                                    drawWidth,
                                    drawHeight,
                                    renderWidth,
                                    renderHeight);

            var shadow = shadowWriter.Project(sprite);
            if (!spriteVisible && !shadow.Visible)
                continue;

            shadowWriter.ObservePainterOrder(shadow.HasShadow);

            if (spriteVisible)
            {
                originalQuadPixels += StaticCutoutBinding.VisibleArea(drawPosition, drawWidth, drawHeight, renderWidth, renderHeight);
                if (cutouts.TryGet(sprite, drawWidth, drawHeight, out var cutout))
                {
                    var rectangle = cutout.Rectangle;
                    drawPosition += new Vector2(drawWidth * rectangle.X, drawHeight * rectangle.Y);
                    drawWidth *= rectangle.Z;
                    drawHeight *= rectangle.W;
                    textureSlot = cutout.Slot;
                    cutoutCount++;
                }
                quadPixels += StaticCutoutBinding.VisibleArea(drawPosition, drawWidth, drawHeight, renderWidth, renderHeight);
                var requiresAlphaBlend = sprite.RequiresAlphaBlend;
                var isPostModel = sprite.RequiresPostModelPass;
                SacredTextureChannelEncoding? particleEncoding = sprite.IsParticleSprite && !sprite.IsGroundDecal && !sprite.IsPortalBillboard
                    ? asset.ChannelEncoding
                    : null;
                rangeWriter.Add(instanceCount, new StaticSpriteRangeKey(sprite.IsUnlit, requiresAlphaBlend,
                    isPostModel, sprite.IsFrontLayer, sprite.UsesSpriteDepth, particleEncoding));
                if (sprite.StaticObjectId == highlightedStaticObjectId)
                {
                    highlightedStaticInstance = instanceCount;
                    highlightedStaticIsUnlit = sprite.IsUnlit;
                }
                submissions.Add(new StaticSpriteSubmission(instanceCount, sprite));
                if (sprite.IsParticleSprite) AnimationPerformance.RecordParticleUpload(SpriteInstanceStride);
                instances[instanceCount++] = new StaticSpriteInstance(
                    drawPosition.X,
                    drawPosition.Y,
                    drawWidth,
                    drawHeight,
                    CalculateSceneDepth(camera, sprite),
                    textureSlot,
                    (uint)asset.FrameCount,
                    (uint)sprite.ParticleAtlasCell,
                    sprite.TransposeTexture ? 1u : 0u,
                    sprite.IsMixedLightEmitter ? 1u : 0u,
                    sprite.IsParticleSprite ? 1u | sprite.ParticleBlendFlags : 0u,
                    sprite.AllowsPlayerOcclusionFade ? 1u : 0u,
                    asset.AnimationPeriodSeconds,
                    sprite.IsParticleSprite ? ((sprite.ParticleColor >> 16) & 255) / 255.0f : sprite.Opacity,
                    sprite.IsParticleSprite ? ((sprite.ParticleColor >> 8) & 255) / 255.0f : sprite.Opacity,
                    sprite.IsParticleSprite ? (sprite.ParticleColor & 255) / 255.0f : sprite.Opacity,
                    sprite.Opacity,
                    (uint)asset.AtlasColumns,
                    (uint)asset.AtlasRows) { ParticleRotation = sprite.ParticleRotation,
                        DepthSpan = sprite.UsesSpriteDepth || (sprite.ParticleBlendFlags & 8192u) != 0
                            ? -sprite.RenderHeight / (24f * 4096f) : 0f,
                        CornerColor0 = sprite.ParticleCorners?.Color0 ?? 0,
                        CornerColor1 = sprite.ParticleCorners?.Color1 ?? 0,
                        CornerColor2 = sprite.ParticleCorners?.Color2 ?? 0,
                        CornerColor3 = sprite.ParticleCorners?.Color3 ?? 0 };
            }

            if (shadow.Visible)
                shadowWriter.Write(shadow, sprite.IsIndoorSurface);
        }

        rangeWriter.Complete(instanceCount);
        return new WorldSpriteBatch(
            staticStartInstance,
            instanceCount - staticStartInstance,
            instanceCount,
            0,
            shadowWriter.Count,
            shadowWriter.TextureSlot,
            shadowWriter.AtlasTexelSize,
            shadowWriter.LegacyDrawCallCount,
            highlightedStaticInstance,
            highlightedStaticIsUnlit,
            staticRanges,
            playerOcclusion)
        {
            Submissions = submissions,
            CutoutCount = cutoutCount,
            QuadPixels = quadPixels,
            OriginalQuadPixels = originalQuadPixels
        };
    }

    private static float CalculateSceneDepth(SacredCamera camera, TerrainStaticSprite sprite)
    {
        var depthKey = sprite.UsesSpriteDepth
            ? WorldSpriteDepth.FromIsoY(sprite.IsoY, sprite.HeightLevel)
            : sprite.ParticleDepthKey ?? WorldPainterDepth.FromTile(
            sprite.TileWorldX,
            sprite.TileWorldY,
            sprite.ChainDepth);
        var centerDepthKey = WorldPainterDepth.FromWorld(camera.ViewCenter);
        return Math.Clamp(0.50f - (depthKey - centerDepthKey) * PainterDepthScale, 0.20f, 0.72f);
    }
}
