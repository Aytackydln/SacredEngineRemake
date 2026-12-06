using System.Numerics;
using Sacred.Engine.Graphics.Frames;
using Sacred.Engine.Graphics.Lighting;
using Sacred.Engine.Graphics.Models;
using Sacred.Engine.Graphics.Sprites;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.Shaders;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D12;

namespace Sacred.Engine.Graphics;

/// <summary>Records the shadow map and composites it onto the world color target.</summary>
internal sealed class Dx12WorldShadowPass(ID3D12GraphicsCommandList _commandList, Dx12ShadowMap _shadowMap,
    Dx12SpritePass _sprites, Dx12ModelPass _models)
{
    private readonly WorldQuadShaderConstantsUpdater _worldQuadConstants = new();

    public void Record(WorldSpriteBatch spriteBatch, SacredCamera camera, SceneState scene, Dx12FrameContext frame,
        CpuDescriptorHandle renderTarget, ID3D12RootSignature rootSignature, ID3D12PipelineState shadowOverlayPipeline,
        int renderWidth, int renderHeight)
    {
        _shadowMap.Begin(renderWidth, renderHeight);
        _sprites.RecordStaticShadows(
            spriteBatch,
            camera,
            scene.Lighting,
            frame,
            renderWidth,
            renderHeight);
        _models.RecordShadows(camera, scene.Models, scene.Lighting, frame.Index);
        _shadowMap.End();
        _commandList.OMSetRenderTargets(renderTarget, null);
        RecordShadowOverlay(
            rootSignature,
            shadowOverlayPipeline,
            renderWidth,
            renderHeight);
    }

    private unsafe void RecordShadowOverlay(
        ID3D12RootSignature rootSignature,
        ID3D12PipelineState pipeline,
        int renderWidth,
        int renderHeight)
    {
        var constants = stackalloc float[WorldQuadShaderLayout.RootConstantsCount];
        _worldQuadConstants.Write(
            constants,
            new WorldQuadShaderConstants(
                new Vector4(0.0f, 0.0f, renderWidth, renderHeight),
                new Vector2(renderWidth, renderHeight),
                Vector3.One,
                false,
                0.0f));
        _commandList.SetGraphicsRootSignature(rootSignature);
        _commandList.SetPipelineState(pipeline);
        _commandList.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _commandList.SetGraphicsRoot32BitConstants(
            WorldQuadShaderLayout.RootConstantsRootParameter,
            WorldQuadShaderLayout.RootConstantsCount,
            constants,
            0);
        _commandList.SetGraphicsRootDescriptorTable(
            WorldQuadShaderLayout.TextureRootParameter,
            _shadowMap.ShaderResourceHandle);
        _commandList.DrawInstanced(6, 1, 0, 0);
    }
}
