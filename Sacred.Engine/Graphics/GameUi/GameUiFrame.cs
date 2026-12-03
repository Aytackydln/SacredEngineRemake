using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Sacred.Engine.Platform;
using Sacred.Shaders;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace Sacred.Engine.Graphics.GameUi;

/// <summary>Game UI batches preserve paint order and use the fence-owned frame upload arena.</summary>
internal sealed class GameUiFrame : IDisposable
{
    [ThreadStatic] private static GameUiFrame? _current;
    internal static GameUiFrame Current => _current ?? throw new InvalidOperationException("No game UI frame is being built.");

    private readonly Dx12DeviceContext _graphics;
    private readonly Dx12TextureUploader _uploader;
    private readonly InputState _input;
    private Dx12CreatedPipelineGroup? _pipeline;
    public GameUiFont Body { get; }
    public GameUiFont Item { get; }
    public GameUiFont Map { get; }
    public GameUiDrawList Background { get; }
    public GameUiDrawList Foreground { get; }
    public Vector2 Pointer => _input.MousePosition;

    public GameUiFrame(Dx12DeviceContext graphics, Dx12TextureUploader uploader, InputState input, string gameDirectory)
    {
        _graphics = graphics;
        _uploader = uploader;
        _input = input;
        var fontDirectory = Path.Combine(gameDirectory, "font");
        var captionFont = Path.Combine(fontDirectory, "AntiquaSSK.TTF");
        Body = new(captionFont, 17, Dx12DescriptorLayout.FirstGameUiFont);
        Item = new(captionFont, 36, Dx12DescriptorLayout.FirstGameUiFont + 1);
        Map = new(Path.Combine(fontDirectory, "CAROLING.TTF"), 32, Dx12DescriptorLayout.FirstGameUiFont + 2);
        Background = new(Body);
        Foreground = new(Body);
    }

    public void SetPipeline(Dx12CreatedPipelineGroup? pipeline) => _pipeline = pipeline;

    public BuildScope Begin()
    {
        if (_current is not null) throw new InvalidOperationException("Another game UI frame is being built.");
        Background.Reset(_graphics.OutputWidth, _graphics.OutputHeight);
        Foreground.Reset(_graphics.OutputWidth, _graphics.OutputHeight);
        _current = this;
        return new();
    }

    public readonly struct BuildScope : IDisposable
    {
        public void Dispose() => _current = null;
    }

    public Vector2 Measure(string text, float wrap = 0) => Body.CalcTextSizeA(Body.FontSize, float.PositiveInfinity, wrap, text);

    public void Tooltip(string text)
    {
        var size = Measure(text);
        var viewport = new Vector2(_graphics.OutputWidth, _graphics.OutputHeight);
        var origin = Vector2.Max(Vector2.Zero, Vector2.Min(Pointer + new Vector2(12, 16), viewport - size - new Vector2(12)));
        Foreground.AddRectFilled(origin, origin + size + new Vector2(12), 0xEF211D19, 3);
        Foreground.AddText(origin + new Vector2(6), 0xFFF9E5D2, text);
    }

    public unsafe void Record(GameUiDrawList draw)
    {
        if (draw.Indices.IsEmpty || _pipeline is not { } pipeline) return;
        var frame = _graphics.CurrentFrame;
        Body.Upload(_graphics, _uploader, frame);
        Item.Upload(_graphics, _uploader, frame);
        Map.Upload(_graphics, _uploader, frame);
        var vertices = frame.Uploads.Allocate(MemoryMarshal.AsBytes(draw.Vertices));
        var indices = frame.Uploads.Allocate(MemoryMarshal.AsBytes(draw.Indices));
        var list = _graphics.CommandList;
        var width = _graphics.OutputWidth;
        var height = _graphics.OutputHeight;
        list.SetGraphicsRootSignature(pipeline.RootSignature);
        list.SetPipelineState(pipeline[Dx12PipelineKind.ImGui]);
        list.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        var vertexView = new VertexBufferView(vertices.GpuAddress, (uint)vertices.SizeBytes, (uint)sizeof(GameUiDrawList.Vertex));
        var indexView = new IndexBufferView(indices.GpuAddress, (uint)indices.SizeBytes, Format.R32_UInt);
        list.IASetVertexBuffers(0, 1, &vertexView);
        list.IASetIndexBuffer(&indexView);
        var constants = stackalloc float[ImGuiShaderLayout.ConstantsCount]
        {
            2f / width, -2f / height, -1, 1, _graphics.DisplayProfile.UiWhiteScale, 0
        };
        list.SetGraphicsRoot32BitConstants(ImGuiShaderLayout.ConstantsRootParameter,
            ImGuiShaderLayout.ConstantsCount, constants, 0);

        var clip = new Vector4(float.NaN);
        var visible = false;
        var texture = int.MinValue;
        var additive = false;
        foreach (var batch in draw.Batches)
        {
            if (batch.Clip != clip)
            {
                clip = batch.Clip;
                var left = Math.Clamp((int)clip.X, 0, width);
                var top = Math.Clamp((int)clip.Y, 0, height);
                var right = Math.Clamp((int)clip.Z, 0, width);
                var bottom = Math.Clamp((int)clip.W, 0, height);
                visible = right > left && bottom > top;
                if (visible) list.RSSetScissorRects(new RawRect(left, top, right, bottom));
            }
            if (!visible) continue;
            if (batch.Texture != texture)
            {
                texture = batch.Texture;
                if ((texture < 0) != additive)
                {
                    additive = texture < 0;
                    list.SetGraphicsRoot32BitConstant(ImGuiShaderLayout.ConstantsRootParameter,
                        additive ? 1u : 0u, ImGuiShaderLayout.AdditiveConstantOffset);
                }
                list.SetGraphicsRootDescriptorTable(ImGuiShaderLayout.TextureRootParameter, _graphics.SrvGpuHandle(Math.Abs(texture)));
            }
            list.DrawIndexedInstanced((uint)batch.Count, 1, (uint)batch.Start, 0, 0);
        }
        list.RSSetScissorRects(new RawRect(0, 0, width, height));
    }

    public void Dispose() { Body.Dispose(); Item.Dispose(); Map.Dispose(); }
}
