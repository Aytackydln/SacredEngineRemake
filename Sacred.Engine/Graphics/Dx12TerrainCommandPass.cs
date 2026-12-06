using System.Collections.Generic;
using System.Numerics;
using Sacred.Engine.Graphics.Frames;
using Sacred.Engine.Graphics.Lighting;
using Sacred.Engine.Graphics.Sprites;
using Sacred.Engine.Graphics.Swapchain;
using Sacred.Engine.Graphics.Terrain;
using Sacred.Engine.Rendering;
using Sacred.Engine.Scene;
using Sacred.Shaders;
using Sacred.World.Geometry;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D12;

namespace Sacred.Engine.Graphics;

/// <summary>Records terrain, its per-sector liquid layers, and terrain diagnostics.</summary>
internal sealed class Dx12TerrainCommandPass(
    ID3D12GraphicsCommandList _commandList, GpuDescriptorHandle _srvHeapStart, int _srvDescriptorSize,
    Dx12SectorTextureCache _sectorTextures, Dx12TerrainDebugPass _terrainDebug, Dx12SpritePass _sprites,
    Dx12SurfaceLightMapPass _surfaceLights)
{
    private readonly WorldQuadShaderConstantsUpdater _worldQuadConstants = new();

    public unsafe void Record(IReadOnlyList<TerrainSectorComposition> sectorImages, SceneState scene, Dx12FrameContext frame,
        ID3D12Resource sceneColor, ID3D12DescriptorHeap[] shaderVisibleDescriptorHeaps, ID3D12RootSignature rootSignature,
        ID3D12PipelineState terrainPipeline, ID3D12PipelineState liquidCoverPipeline, Dx12SceneColorProfile displayProfile,
        int renderWidth, WorldScreenTransform screenTransform, int renderHeight)
    {
        var constants = stackalloc float[WorldQuadShaderLayout.RootConstantsCount];
        foreach (var image in sectorImages)
        {
            if (!_sectorTextures.TryGet(image.Coord, out var texture))
                continue;

            var drawPosition = screenTransform.ToScreen(image.IsoX, image.IsoY);
            var drawWidth = screenTransform.Scale(image.Width);
            var drawHeight = screenTransform.Scale(image.Height);
            RecordTerrainLayer(
                texture.BaseSrvSlot,
                drawPosition.X,
                drawPosition.Y,
                drawWidth,
                drawHeight,
                scene.Lighting.WorldSurfaceAmbientColour,
                false,
                constants,
                rootSignature,
                terrainPipeline,
                liquidCoverPipeline,
                displayProfile.SceneWhiteScale,
                renderWidth,
                renderHeight);

            if (_sprites.TryGetLiquidRange(image.Coord, out var liquidRange))
            {
                _sprites.RecordLiquid(
                    liquidRange,
                    scene.Lighting.WorldSurfaceAmbientColour,
                    displayProfile.SceneWhiteScale,
                    frame,
                    renderWidth,
                    renderHeight);
            }

            if (texture.HasLiquidCover)
            {
                RecordTerrainLayer(
                    texture.LiquidCoverSrvSlot,
                    drawPosition.X,
                    drawPosition.Y,
                    drawWidth,
                    drawHeight,
                    scene.Lighting.WorldSurfaceAmbientColour,
                    true,
                    constants,
                    rootSignature,
                    terrainPipeline,
                    liquidCoverPipeline,
                    displayProfile.SceneWhiteScale,
                    renderWidth,
                    renderHeight);
            }

            if (scene.Debug.BlockedAreasVisible && image.HasBlockedAreaDebugData)
            {
                _terrainDebug.Record(_commandList, image, image.BlockedAreaDebugTiles,
                    image.BlockedAreaDebugOffsetX, image.BlockedAreaDebugOffsetY,
                    screenTransform, frame, sceneColor.Description.Format,
                    displayProfile.SceneWhiteScale, renderWidth, renderHeight);
                _commandList.SetDescriptorHeaps(1, shaderVisibleDescriptorHeaps);
            }
        }
    }

    public void RecordDepthDiagnostics(IReadOnlyList<TerrainSectorComposition> sectorImages, SceneState scene,
        WorldScreenTransform screenTransform, Dx12FrameContext frame, ID3D12Resource sceneColor,
        Dx12SceneColorProfile displayProfile, CpuDescriptorHandle renderTarget, CpuDescriptorHandle depthStencil,
        ID3D12DescriptorHeap[] shaderVisibleDescriptorHeaps, int renderWidth, int renderHeight)
    {
        if (scene.Debug.StairsMapVisible)
        {
            _commandList.OMSetRenderTargets(renderTarget, null);
            _terrainDebug.RecordSectors(_commandList, sectorImages, _sectorTextures, TerrainDebugLayer.Stairs,
                screenTransform, frame, sceneColor.Description.Format,
                displayProfile.SceneWhiteScale, renderWidth, renderHeight);
            _commandList.SetDescriptorHeaps(1, shaderVisibleDescriptorHeaps);
            _commandList.OMSetRenderTargets(renderTarget, depthStencil);
            _commandList.ClearDepthStencilView(depthStencil, ClearFlags.Depth, 1.0f, 0, 0, []);
        }

        if (scene.Debug.TerrainTopologyVisible)
        {
            _commandList.OMSetRenderTargets(renderTarget, null);
            _terrainDebug.RecordSectors(_commandList, sectorImages, _sectorTextures, TerrainDebugLayer.Topology,
                screenTransform, frame, sceneColor.Description.Format,
                displayProfile.SceneWhiteScale, renderWidth, renderHeight);
            _commandList.SetDescriptorHeaps(1, shaderVisibleDescriptorHeaps);
            _commandList.OMSetRenderTargets(renderTarget, depthStencil);
            _commandList.ClearDepthStencilView(depthStencil, ClearFlags.Depth, 1.0f, 0, 0, []);
        }
    }

    private unsafe void RecordTerrainLayer(
        int srvSlot,
        float drawX,
        float drawY,
        float drawWidth,
        float drawHeight,
        Vector3 ambientColour,
        bool premultipliedAlpha,
        float* constants,
        ID3D12RootSignature rootSignature,
        ID3D12PipelineState terrainPipeline,
        ID3D12PipelineState liquidCoverPipeline,
        float paperWhiteNits,
        int renderWidth,
        int renderHeight)
    {
        _commandList.SetGraphicsRootSignature(rootSignature);
        _commandList.SetPipelineState(premultipliedAlpha ? liquidCoverPipeline : terrainPipeline);
        _commandList.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _worldQuadConstants.Write(
            constants,
            new WorldQuadShaderConstants(
                new Vector4(drawX, drawY, drawWidth, drawHeight),
                new Vector2(renderWidth, renderHeight),
                ambientColour,
                premultipliedAlpha,
                paperWhiteNits));
        _commandList.SetGraphicsRoot32BitConstants(
            WorldQuadShaderLayout.RootConstantsRootParameter,
            WorldQuadShaderLayout.RootConstantsCount,
            constants,
            0);
        _commandList.SetGraphicsRootDescriptorTable(
            WorldQuadShaderLayout.TextureRootParameter,
            _srvHeapStart + srvSlot * _srvDescriptorSize);
        _commandList.SetGraphicsRootDescriptorTable(
            WorldQuadShaderLayout.SurfaceLightMapRootParameter,
            _surfaceLights.ShaderResourceHandle);
        _commandList.DrawInstanced(6, 1, 0, 0);
    }
}
