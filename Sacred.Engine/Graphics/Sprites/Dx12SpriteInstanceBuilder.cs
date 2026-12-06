using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Sacred.Core.World.Sector;
using Sacred.Engine.Graphics.Frames;
using Sacred.Engine.Rendering;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.Shaders;
using Sacred.World.Geometry;
using Vortice.Direct3D12;

namespace Sacred.Engine.Graphics.Sprites;

/// <summary>Builds compact frame-local GPU streams for sprites and their atlas-backed shadows.</summary>
internal sealed class Dx12SpriteInstanceBuilder
{
    private static readonly int SpriteInstanceStride = Marshal.SizeOf<StaticSpriteInstance>();
    private static readonly int ShadowInstanceStride = Marshal.SizeOf<StaticSpriteShadowInstance>();

    private readonly ID3D12Device _device;
    private readonly Dx12SpriteTextureCache _textureCache;
    private readonly Dx12SpriteFrameState[] _frameStates;
    private IReadOnlyList<LiquidSpriteDrawRange> _activeLiquidRanges = Array.Empty<LiquidSpriteDrawRange>();

    public Dx12SpriteInstanceBuilder(
        ID3D12Device device,
        Dx12SpriteTextureCache textureCache,
        int frameCount)
    {
        _device = device;
        _textureCache = textureCache;
        _frameStates = new Dx12SpriteFrameState[frameCount];
        for (var index = 0; index < frameCount; index++)
            _frameStates[index] = new Dx12SpriteFrameState();
    }

    public int CandidateLiquidSpriteCount { get; private set; }
    public int VisibleLiquidSpriteCount { get; private set; }
    public int CandidateStaticSpriteCount { get; private set; }
    public int VisibleStaticSpriteCount { get; private set; }
    public int VisibleStaticShadowCount { get; private set; }
    public int LegacyShadowDrawCallCount { get; private set; }
    public int CutoutCount { get; private set; }
    public double QuadPixels { get; private set; }
    public double OriginalQuadPixels { get; private set; }

    public unsafe WorldSpriteBatch Prepare(
        SacredCamera camera,
        SceneModel? playerModel,
        IReadOnlyList<TerrainLiquidSprite> liquidSprites,
        IReadOnlyList<TerrainStaticSprite> staticSprites,
        uint? highlightedStaticObjectId,
        Dx12FrameContext frame,
        int renderWidth,
        int renderHeight,
        ulong spriteRevision)
    {
        var state = _frameStates[frame.Index];
        var playerOcclusion = Dx12PlayerOcclusionProbeFactory.Create(
            camera,
            playerModel,
            renderWidth,
            renderHeight);
        CandidateLiquidSpriteCount = liquidSprites.Count;
        CandidateStaticSpriteCount = staticSprites.Count;
        if (state.Matches(
                spriteRevision,
                _textureCache.ResidencyRevision,
                camera.ViewCenter,
                camera.ViewportZoom,
                renderWidth,
                renderHeight,
                playerOcclusion,
                highlightedStaticObjectId))
        {
            _activeLiquidRanges = state.LiquidRanges;
            ApplyCounts(state.Batch, state.LiquidInstanceCount);
            return state.Batch;
        }

        state.LiquidRanges.Clear();
        _activeLiquidRanges = state.LiquidRanges;
        if (liquidSprites.Count == 0 && staticSprites.Count == 0)
        {
            state.Remember(
                spriteRevision,
                _textureCache.ResidencyRevision,
                camera.ViewCenter,
                camera.ViewportZoom,
                renderWidth,
                renderHeight,
                playerOcclusion,
                highlightedStaticObjectId,
                WorldSpriteBatch.Empty,
                0);
            ApplyCounts(WorldSpriteBatch.Empty, 0);
            return WorldSpriteBatch.Empty;
        }

        var screenTransform = IsometricProjection.CreateScreenTransform(
            camera.ViewCenter,
            camera.ViewportZoom,
            renderWidth,
            renderHeight);
        frame.EnsureSpriteInstanceCapacity(
            SpriteInstanceStride,
            liquidSprites.Count + staticSprites.Count);
        if (staticSprites.Count > 0)
        {
            frame.EnsureStaticShadowInstanceCapacity(
                ShadowInstanceStride,
                staticSprites.Count);
        }

        var instances = (StaticSpriteInstance*)frame.SpriteInstanceBufferMapped;
        var shadowInstances = staticSprites.Count > 0
            ? (StaticSpriteShadowInstance*)frame.StaticShadowInstanceBufferMapped
            : null;
        // Hot loops below: iterate spans (no interface calls) and read each loop-invariant member once.
        var liquidSpan = ReadOnlyListSpan.Of(liquidSprites);
        var staticSpan = ReadOnlyListSpan.Of(staticSprites);
        var liquidCount = Dx12LiquidInstanceWriter.Write(renderWidth, renderHeight, liquidSpan, state.LiquidRanges,
            _textureCache, screenTransform, instances);
        var batch = Dx12StaticSpriteInstanceWriter.Write(staticSpan, liquidCount, instances, shadowInstances,
            state, _textureCache, camera, screenTransform, playerOcclusion, highlightedStaticObjectId, renderWidth, renderHeight);
        state.Remember(
            spriteRevision,
            _textureCache.ResidencyRevision,
            camera.ViewCenter,
            screenTransform.Zoom,
            renderWidth,
            renderHeight,
            playerOcclusion,
            highlightedStaticObjectId,
            batch,
            liquidCount);
        ApplyCounts(batch, liquidCount);
        return batch;
    }

    public bool TryGetLiquidRange(SectorCoord coord, out LiquidSpriteDrawRange range)
    {
        foreach (var candidate in _activeLiquidRanges)
        {
            if (candidate.Coord != coord)
                continue;
            range = candidate;
            return true;
        }

        range = default;
        return false;
    }

    private void ApplyCounts(WorldSpriteBatch batch, int liquidInstanceCount)
    {
        VisibleLiquidSpriteCount = liquidInstanceCount;
        VisibleStaticSpriteCount = batch.OpaqueStaticInstanceCount + batch.TransparentStaticInstanceCount;
        VisibleStaticShadowCount = batch.ShadowInstanceCount;
        LegacyShadowDrawCallCount = batch.LegacyShadowDrawCallCount;
        CutoutCount = batch.CutoutCount;
        QuadPixels = batch.QuadPixels;
        OriginalQuadPixels = batch.OriginalQuadPixels;
    }
}
