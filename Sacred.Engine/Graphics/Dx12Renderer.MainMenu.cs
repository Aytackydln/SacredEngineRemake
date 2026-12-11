using System.Threading.Tasks;
using Sacred.Engine.Graphics.ImGui;
using Sacred.Engine.Rendering;
using Sacred.Engine.Scene;
using Sacred.Shaders;

namespace Sacred.Engine.Graphics;

public sealed partial class Dx12Renderer
{
    private Dx12ImGuiRenderer? _mainMenuImGui;
    private bool _mainMenuPipelineReady;

    internal ValueTask RenderMainMenuAsync(
        ScreenFrame screen,
        MainMenuScene menu,
        float deltaSeconds,
        SceneRenderContext context)
    {
        _mainMenuImGui ??= new Dx12ImGuiRenderer(
            _graphics.Device, _graphics.CommandList, _textureUploader, _graphics.SrvHeap,
            _graphics.SrvDescriptorSize, Dx12DescriptorLayout.MainMenuImGuiFont,
            Dx12DeviceContext.FrameCount, _input);

        if (!_mainMenuPipelineReady)
        {
            var shaders = Dx12PipelineFactory.Compile(
                Dx12PipelineCatalog.CreateImGui(_graphics.IsHdrEnabled), Dx12ShaderCompiler.CompileShader);
            _mainMenuImGui.SetPipeline(
                Dx12RendererPipelineFactory.Create(_graphics.Device, shaders, _graphics.BackBufferFormat));
            _mainMenuPipelineReady = true;
        }

        _worldPass?.DiscardDebugUiFrame();
        _mainMenuImGui.BeginFrame(deltaSeconds, _graphics.OutputWidth, _graphics.OutputHeight);
        menu.Draw(_debugUiControls, _graphics, context.FramePacingStatus);
        return RenderScreenFrameAsync(screen, context.VerticalSyncEnabled, context.FrameId, context.CancellationToken);
    }
}
