using System;
using System.Collections.Generic;
using System.Numerics;
using Sacred.Engine.Graphics.Frames;
using Sacred.Engine.Graphics.Lighting;
using Sacred.Engine.Graphics.Minimap;
using Sacred.Engine.Graphics.Models;
using Sacred.Engine.Graphics.Particles;
using Sacred.Engine.Graphics.Sprites;
using Sacred.Engine.Graphics.Swapchain;
using Sacred.Engine.Graphics.Terrain;
using Sacred.Engine.Rendering;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.Shaders;
using Sacred.World.Geometry;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.Mathematics;

namespace Sacred.Engine.Graphics;

/// <summary>Records the ordered world-rendering passes into one Direct3D 12 command list.</summary>
internal sealed class Dx12WorldCommandRecorder
{
    public Dx12GpuParticlePass? GpuParticles { get; set; }
    public Dx12WeatherPass? Weather { get; set; }
    private const float MinimumHighlightNits = 1000.0f;
    private readonly ID3D12GraphicsCommandList _commandList;
    private readonly Dx12TerrainCommandPass _terrain;
    private readonly Dx12SpritePass _sprites;
    private readonly Dx12SurfaceLightMapPass _surfaceLights;
    private readonly Dx12WorldShadowPass _shadows;
    private readonly Dx12PlayerOcclusionMapPass _playerOcclusionMap;
    private readonly Dx12LightHaloPass _lightHalos;
    private readonly Dx12FrameWorldLights _frameWorldLights = new();
    private readonly Dx12ModelPass _models;
    private readonly Dx12WorldPainterPass _worldPainter;
    private readonly Dx12DebugOverlay _debugOverlay;
    private readonly Dx12MinimapPass _minimap;

    public Dx12WorldCommandRecorder(
        ID3D12GraphicsCommandList commandList,
        ID3D12DescriptorHeap srvHeap,
        int srvDescriptorSize,
        Dx12SectorTextureCache sectorTextures,
        Dx12TerrainDebugPass terrainDebug,
        Dx12SpritePass sprites,
        Dx12SurfaceLightMapPass surfaceLights,
        Dx12ShadowMap shadowMap,
        Dx12PlayerOcclusionMapPass playerOcclusionMap,
        Dx12LightHaloPass lightHalos,
        Dx12ModelPass models,
        Dx12DebugOverlay debugOverlay,
        Dx12MinimapPass minimap)
    {
        _commandList = commandList;
        _sprites = sprites;
        _surfaceLights = surfaceLights;
        _shadows = new(commandList, shadowMap, sprites, models);
        _terrain = new(commandList, srvHeap.GetGPUDescriptorHandleForHeapStart(), srvDescriptorSize,
            sectorTextures, terrainDebug, sprites, surfaceLights);
        _playerOcclusionMap = playerOcclusionMap;
        _lightHalos = lightHalos;
        _models = models;
        _worldPainter = new Dx12WorldPainterPass(sprites, models);
        _debugOverlay = debugOverlay;
        _minimap = minimap;
    }

    public void Record(
        SacredCamera camera,
        IReadOnlyList<TerrainSectorComposition> sectorImages,
        IReadOnlyList<TerrainLiquidSprite> liquidSprites,
        IReadOnlyList<TerrainStaticSprite> staticSprites,
        IReadOnlyList<TerrainWorldLight> worldLights,
        SceneState scene,
        ulong worldSpriteRevision,
        Dx12FrameContext frame,
        ID3D12Resource sceneColor,
        CpuDescriptorHandle renderTarget,
        ResourceStates initialColorState,
        ResourceStates finalColorState,
        CpuDescriptorHandle depthStencil,
        ID3D12DescriptorHeap[] shaderVisibleDescriptorHeaps,
        ID3D12RootSignature rootSignature,
        ID3D12PipelineState terrainPipeline,
        ID3D12PipelineState liquidCoverPipeline,
        ID3D12PipelineState shadowOverlayPipeline,
        Dx12SceneColorProfile displayProfile,
        int renderWidth,
        int renderHeight)
    {
        Dx12TextureUploader.Transition(
            _commandList,
            sceneColor,
            initialColorState,
            ResourceStates.RenderTarget);

        _commandList.RSSetViewports(new Viewport(0, 0, renderWidth, renderHeight, 0.0f, 1.0f));
        _commandList.RSSetScissorRects(new RawRect(0, 0, renderWidth, renderHeight));
        _commandList.OMSetRenderTargets(renderTarget, null);
        _commandList.ClearRenderTargetView(renderTarget, new Color4(0.0f, 0.0f, 0.0f, 1.0f));
        _commandList.SetDescriptorHeaps(1, shaderVisibleDescriptorHeaps);

        var stageStart = FrameProfiler.Begin();
        var spriteBatch = _sprites.PrepareInstances(
            camera,
            scene.Models.Count > 0 ? scene.Models[0] : null,
            liquidSprites,
            staticSprites,
            scene.Debug.HoveredStaticObjectId,
            frame,
            renderWidth,
            renderHeight,
            worldSpriteRevision);
        FrameProfiler.End(FrameStage.SpriteInstances, stageStart);
        stageStart = FrameProfiler.Begin();
        var frameWorldLights = _frameWorldLights.Prepare(worldLights, camera, scene.Lighting);
        var lightHaloInstanceCount = _lightHalos.PrepareInstances(
            camera,
            frameWorldLights,
            scene.Lighting,
            playerLightWorldPosition: null,
            frame,
            renderWidth,
            renderHeight,
            worldSpriteRevision);
        FrameProfiler.End(FrameStage.LightInstances, stageStart);
        _worldPainter.HasSpriteEffect = _lightHalos.HasSource;
        _worldPainter.BeforeSprite = source =>
        {
            if (!_lightHalos.HasSource(source)) return;
            _commandList.OMSetRenderTargets(renderTarget, null);
            _lightHalos.RecordSource(source, scene.Lighting.NightBlend,
                displayProfile.ParticleColorMultiplier, frame, renderWidth, renderHeight);
            _commandList.OMSetRenderTargets(renderTarget, depthStencil);
        };
        _sprites.SetParticleColorMultiplier(displayProfile.ParticleColorMultiplier);
        var surfaceLightCount = _lightHalos.SurfaceLightCount;
        stageStart = FrameProfiler.Begin();
        _surfaceLights.Record(
            surfaceLightCount,
            scene.Lighting.NightBlend,
            frame,
            renderWidth,
            renderHeight);
        _playerOcclusionMap.Record(spriteBatch.PlayerOcclusion, renderWidth, renderHeight);
        FrameProfiler.End(FrameStage.LightMaps, stageStart);
        _commandList.OMSetRenderTargets(renderTarget, null);

        // Terrain and sprites use this exact transform for the whole frame. Independently
        // deriving it per pass opens moving seams at float rounding boundaries.
        var screenTransform = IsometricProjection.CreateScreenTransform(
            camera.ViewCenter,
            camera.ViewportZoom,
            renderWidth,
            renderHeight);

        stageStart = FrameProfiler.Begin();
        _terrain.Record(sectorImages, scene, frame, sceneColor, shaderVisibleDescriptorHeaps, rootSignature,
            terrainPipeline, liquidCoverPipeline, displayProfile, renderWidth, screenTransform, renderHeight);
        FrameProfiler.End(FrameStage.RecordTerrain, stageStart);

        // Native Floor sprites precede the Shadows queue; Floor2 and Objects follow it.
        stageStart = FrameProfiler.Begin();
        _commandList.OMSetRenderTargets(renderTarget, depthStencil);
        _commandList.ClearDepthStencilView(depthStencil, ClearFlags.Depth, 1.0f, 0, 0, []);
        _worldPainter.RecordFloor(spriteBatch, camera, scene, displayProfile, frame, renderWidth, renderHeight);
        FrameProfiler.End(FrameStage.RecordFloor, stageStart);

        stageStart = FrameProfiler.Begin();
        _shadows.Record(spriteBatch, camera, scene, frame, renderTarget, rootSignature, shadowOverlayPipeline,
            renderWidth, renderHeight);
        FrameProfiler.End(FrameStage.RecordShadows, stageStart);
        _commandList.OMSetRenderTargets(renderTarget, depthStencil);
        _commandList.ClearDepthStencilView(depthStencil, ClearFlags.Depth, 1.0f, 0, 0, []);
        // Sprites and models share the native tile traversal below. Ordinary
        // scenery paints in that order without changing the model depth buffer.
        _terrain.RecordDepthDiagnostics(sectorImages, scene, screenTransform, frame, sceneColor, displayProfile,
            renderTarget, depthStencil, shaderVisibleDescriptorHeaps, renderWidth, renderHeight);

        stageStart = FrameProfiler.Begin();
        _worldPainter.Record(spriteBatch, camera, scene, displayProfile, frame, renderWidth, renderHeight);
        _worldPainter.RecordFront(spriteBatch, scene, displayProfile, frame, renderWidth, renderHeight);
        FrameProfiler.End(FrameStage.RecordObjects, stageStart);

        // GPU particles use the same depth-tested pipeline as CPU particle sprites.
        stageStart = FrameProfiler.Begin();
        _commandList.OMSetRenderTargets(renderTarget, depthStencil);
        GpuParticles?.Draw(_commandList,displayProfile,renderWidth,renderHeight,_models.GpuTimings!);
        FrameProfiler.End(FrameStage.RecordParticles, stageStart);

        // Effects without a visible source sprite retain their overlay fallback.
        stageStart = FrameProfiler.Begin();
        _commandList.OMSetRenderTargets(renderTarget, null);
        _lightHalos.Record(
            lightHaloInstanceCount,
            scene.Lighting.NightBlend,
            displayProfile.ParticleColorMultiplier,
            frame,
            renderWidth,
            renderHeight);
        FrameProfiler.End(FrameStage.RecordLightHalos, stageStart);

        stageStart = FrameProfiler.Begin();
        if (spriteBatch.HighlightedStaticInstance is not null)
        {
            _commandList.SetGraphicsRootSignature(rootSignature);
            _commandList.SetPipelineState(liquidCoverPipeline);
            _commandList.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _commandList.SetGraphicsRootDescriptorTable(
                WorldQuadShaderLayout.SurfaceLightMapRootParameter,
                _surfaceLights.ShaderResourceHandle);
            _debugOverlay.RecordSceneDim(
                renderWidth,
                renderHeight,
                displayProfile.SceneWhiteScale);

            _commandList.OMSetRenderTargets(renderTarget, depthStencil);
            var highlightNits = MathF.Max(
                MinimumHighlightNits,
                displayProfile.UnlitSpriteScale * 1.5f);
            _sprites.RecordHighlightedStatic(
                spriteBatch,
                highlightNits,
                frame,
                renderWidth,
                renderHeight);
        }
        FrameProfiler.End(FrameStage.RecordHighlight, stageStart);

        stageStart = FrameProfiler.Begin();
        _commandList.OMSetRenderTargets(renderTarget, null);
        Weather?.Record(_commandList, scene.Weather, camera, sceneColor.Description.Format, renderWidth, renderHeight, frame);
        FrameProfiler.End(FrameStage.RecordWeather, stageStart);
        Dx12TextureUploader.Transition(
            _commandList,
            sceneColor,
            ResourceStates.RenderTarget,
            finalColorState);
    }


    public void RecordUi(
        SceneState scene,
        ID3D12RootSignature rootSignature,
        ID3D12PipelineState terrainPipeline,
        Dx12SceneColorProfile displayProfile,
        int outputWidth,
        int outputHeight)
    {
        _commandList.SetGraphicsRootSignature(rootSignature);
        _commandList.SetPipelineState(terrainPipeline);
        _commandList.SetGraphicsRootDescriptorTable(
            WorldQuadShaderLayout.SurfaceLightMapRootParameter,
            _surfaceLights.ShaderResourceHandle);
        if (scene.Debug.OverlaysVisible && !scene.Debug.SuppressDebugReadout)
            _debugOverlay.RecordDebugOverlay(outputWidth, outputHeight, displayProfile.UiWhiteScale);
        if (scene.Minimap.IsVisible)
            _minimap.Record(
                rootSignature,
                terrainPipeline,
                outputWidth,
                outputHeight,
                displayProfile.UiWhiteScale);
    }

}
