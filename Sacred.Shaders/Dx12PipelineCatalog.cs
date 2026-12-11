using Vortice.Direct3D12;
using Vortice.DXGI;

namespace Sacred.Shaders;

/// <summary>Creates data-only descriptions for every pipeline backed by the Sacred shaders.</summary>
public static class Dx12PipelineCatalog
{
    private static readonly InputElementDescription[] ModelInputLayout =
    [
        new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
        new("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, 24, 0)
    ];

    private static readonly InputElementDescription[] ImGuiInputLayout =
    [
        new("POSITION", 0, Format.R32G32_Float, 0, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, 8, 0),
        new("COLOR", 0, Format.R8G8B8A8_UNorm, 16, 0)
    ];

    public static Dx12PipelineGroupDefinition CreateImGui(bool hdrOutput)
    {
        var rootParameters = new[]
        {
            new RootParameter(new RootConstants(
                ImGuiShaderLayout.ConstantsRegister,
                0,
                ImGuiShaderLayout.ConstantsCount), ShaderVisibility.All),
            TextureTable(ImGuiShaderLayout.TextureRegister)
        };

        return new Dx12PipelineGroupDefinition(
            rootParameters,
            [CreateSampler(
                ImGuiShaderLayout.SamplerRegister,
                TextureAddressMode.Clamp,
                StaticBorderColor.TransparentBlack)],
            [new Dx12GraphicsPipelineDefinition(
                Dx12PipelineKind.ImGui,
                Dx12ShaderCatalog.ImGuiVertexShader,
                Dx12ShaderCatalog.GetImGuiPixelShader(hdrOutput),
                ImGuiInputLayout,
                CreatePremultipliedBlend(),
                RasterizerDescription.CullNone,
                DepthStencilDescription.None,
                usesDepthBuffer: false)]);
    }

    public static Dx12PipelineGroupDefinition CreateScreen(Dx12ShaderSet shaders)
    {
        var rootParameters = new[]
        {
            new RootParameter(new RootConstants(
                WorldQuadShaderLayout.RootConstantsRegister,
                0,
                WorldQuadShaderLayout.RootConstantsCount), ShaderVisibility.All),
            TextureTable(WorldQuadShaderLayout.TextureRegister)
        };

        return new Dx12PipelineGroupDefinition(
            rootParameters,
            [CreateSampler(
                WorldQuadShaderLayout.SamplerRegister,
                TextureAddressMode.Clamp,
                StaticBorderColor.TransparentBlack)],
            [Pipeline(
                Dx12PipelineKind.Terrain,
                shaders.QuadWorldVertexShader,
                shaders.QuadScreenPixelShader,
                BlendDescription.AlphaBlend,
                RasterizerDescription.CullNone,
                DepthStencilDescription.None,
                usesDepthBuffer: false)]);
    }

    public static Dx12PipelineGroupDefinition CreateUpscale(Dx12ShaderSet shaders, bool hdrOutput)
    {
        var rootParameters = new[]
        {
            new RootParameter(new RootConstants(
                WorldQuadShaderLayout.RootConstantsRegister,
                0,
                WorldQuadShaderLayout.RootConstantsCount), ShaderVisibility.All),
            TextureTable(WorldQuadShaderLayout.TextureRegister, 2)
        };
        return new Dx12PipelineGroupDefinition(
            rootParameters,
            [CreateSampler(WorldQuadShaderLayout.SamplerRegister, TextureAddressMode.Clamp, StaticBorderColor.TransparentBlack)],
            [Pipeline(Dx12PipelineKind.Terrain, shaders.QuadWorldVertexShader,
                Dx12ShaderCatalog.GetUpscalePixelShader(hdrOutput), Dx12BlendStates.Opaque,
                RasterizerDescription.CullNone, DepthStencilDescription.None, false)]);
    }

    public static Dx12PipelineGroupDefinition CreateTerrain(Dx12ShaderSet shaders)
    {
        var rootParameters = new[]
        {
            new(new RootConstants(
                WorldQuadShaderLayout.RootConstantsRegister,
                0,
                WorldQuadShaderLayout.RootConstantsCount), ShaderVisibility.All),
            TextureTable(WorldQuadShaderLayout.TextureRegister),
            TextureTable(WorldQuadShaderLayout.SurfaceLightMapRegister)
        };

        // Sector images are atlas-like render targets. Clamping prevents bilinear samples
        // at an outer texel from blending with the opposite edge and producing moving seams.
        return new Dx12PipelineGroupDefinition(
            rootParameters,
            [CreateSampler(
                WorldQuadShaderLayout.SamplerRegister,
                TextureAddressMode.Clamp,
                StaticBorderColor.TransparentBlack)],
            [
                Pipeline(
                    Dx12PipelineKind.Terrain,
                    shaders.QuadWorldVertexShader,
                    shaders.QuadWorldPixelShader,
                    BlendDescription.AlphaBlend,
                    RasterizerDescription.CullNone,
                    DepthStencilDescription.None,
                    usesDepthBuffer: false),
                Pipeline(
                    Dx12PipelineKind.TerrainLiquidCover,
                    shaders.QuadWorldVertexShader,
                    shaders.QuadWorldPixelShader,
                    CreatePremultipliedBlend(),
                    RasterizerDescription.CullNone,
                    DepthStencilDescription.None,
                    usesDepthBuffer: false),
                Pipeline(
                    Dx12PipelineKind.ShadowOverlay,
                    shaders.QuadWorldVertexShader,
                    Dx12ShaderCatalog.ShadowOverlayPixelShader,
                    BlendDescription.AlphaBlend,
                    RasterizerDescription.CullNone,
                    DepthStencilDescription.None,
                    usesDepthBuffer: false)
            ]);
    }

    public static Dx12PipelineGroupDefinition CreateStaticSprites(
        Dx12ShaderSet shaders,
        bool hdrOutput = false)
    {
        var rootParameters = new[]
        {
            new(new RootConstants(
                StaticSpriteShaderLayout.SceneConstantsRegister,
                0,
                StaticSpriteShaderLayout.SceneConstantsCount), ShaderVisibility.All),
            new(RootParameterType.ShaderResourceView,
                new RootDescriptor(StaticSpriteShaderLayout.InstanceBufferRegister, 0), ShaderVisibility.Vertex),
            TextureTable(StaticSpriteShaderLayout.FirstTextureRegister),
            TextureTable(StaticSpriteShaderLayout.SurfaceLightMapRegister),
            TextureTable(StaticSpriteShaderLayout.PlayerOcclusionMapRegister)
        };

        var opaqueSpriteShader = Dx12OpaqueShader.Create(shaders.StaticSpritePixelShader);
        var opaqueUnlitSpriteShader = Dx12OpaqueShader.Create(shaders.UnlitStaticSpritePixelShader);
        var pipelines = new List<Dx12GraphicsPipelineDefinition>
        {
            Pipeline(
                Dx12PipelineKind.StaticSpriteShadow,
                shaders.StaticSpriteShadowVertexShader,
                shaders.StaticSpriteShadowPixelShader,
                CreateMaximumBlend(),
                RasterizerDescription.CullNone,
                DepthStencilDescription.None,
                usesDepthBuffer: false,
                renderTargetFormat: Format.R8_UNorm),
            Pipeline(
                Dx12PipelineKind.StaticSprite,
                shaders.StaticSpriteVertexShader,
                opaqueSpriteShader,
                Dx12BlendStates.Opaque,
                RasterizerDescription.CullNone,
                CreatePainterDepth(),
                usesDepthBuffer: true),
            Pipeline(
                Dx12PipelineKind.TransparentStaticSprite,
                shaders.StaticSpriteVertexShader,
                shaders.TransparentStaticSpritePixelShader,
                CreatePremultipliedBlend(),
                RasterizerDescription.CullNone,
                CreatePainterDepth(),
                usesDepthBuffer: true),
            Pipeline(
                Dx12PipelineKind.PostModelTransparentStaticSprite,
                shaders.StaticSpriteVertexShader,
                shaders.TransparentStaticSpritePixelShader,
                CreatePremultipliedBlend(),
                RasterizerDescription.CullNone,
                CreateTransparentSpriteDepth(),
                usesDepthBuffer: true),
            Pipeline(
                Dx12PipelineKind.UnlitStaticSprite,
                shaders.StaticSpriteVertexShader,
                opaqueUnlitSpriteShader,
                Dx12BlendStates.Opaque,
                RasterizerDescription.CullNone,
                CreatePainterDepth(),
                usesDepthBuffer: true),
            Pipeline(
                Dx12PipelineKind.TransparentUnlitStaticSprite,
                shaders.StaticSpriteVertexShader,
                shaders.TransparentUnlitStaticSpritePixelShader,
                CreatePremultipliedBlend(),
                RasterizerDescription.CullNone,
                CreatePainterDepth(),
                usesDepthBuffer: true),
            Pipeline(
                Dx12PipelineKind.PostModelTransparentUnlitStaticSprite,
                shaders.StaticSpriteVertexShader,
                shaders.TransparentUnlitStaticSpritePixelShader,
                CreatePremultipliedBlend(),
                RasterizerDescription.CullNone,
                CreateTransparentSpriteDepth(),
                usesDepthBuffer: true),
            Pipeline(
                Dx12PipelineKind.LiquidSprite,
                shaders.StaticSpriteVertexShader,
                shaders.WaterPixelShader,
                hdrOutput ? CreatePremultipliedBlend() : CreateLiquidSpriteBlend(),
                RasterizerDescription.CullNone,
                DepthStencilDescription.None,
                usesDepthBuffer: false)
        };

        pipelines.Add(Pipeline(
            Dx12PipelineKind.DepthStaticSprite, shaders.StaticSpriteVertexShader, opaqueSpriteShader,
            Dx12BlendStates.Opaque, RasterizerDescription.CullNone,
            CreateLessEqualDepth(), usesDepthBuffer: true));
        pipelines.Add(Pipeline(
            Dx12PipelineKind.DepthTransparentStaticSprite, shaders.StaticSpriteVertexShader, shaders.TransparentStaticSpritePixelShader,
            CreatePremultipliedBlend(), RasterizerDescription.CullNone,
            CreateLessEqualDepth(), usesDepthBuffer: true));
        pipelines.Add(Pipeline(
            Dx12PipelineKind.DepthUnlitStaticSprite, shaders.StaticSpriteVertexShader, opaqueUnlitSpriteShader,
            Dx12BlendStates.Opaque, RasterizerDescription.CullNone,
            CreateLessEqualDepth(), usesDepthBuffer: true));
        pipelines.Add(Pipeline(
            Dx12PipelineKind.DepthTransparentUnlitStaticSprite, shaders.StaticSpriteVertexShader, shaders.TransparentUnlitStaticSpritePixelShader,
            CreatePremultipliedBlend(), RasterizerDescription.CullNone,
            CreateLessEqualDepth(), usesDepthBuffer: true));

        if (hdrOutput)
        {
            var transparentDepth = CreateTransparentSpriteDepth();
            pipelines.Add(Pipeline(
                Dx12PipelineKind.TransparentUnlitParticleRgb,
                shaders.StaticSpriteVertexShader,
                shaders.TransparentUnlitParticleRgbPixelShader,
                Dx12BlendStates.HdrParticle, RasterizerDescription.CullNone,
                transparentDepth, usesDepthBuffer: true));
            pipelines.Add(Pipeline(
                Dx12PipelineKind.TransparentUnlitParticleArgb,
                shaders.StaticSpriteVertexShader,
                shaders.TransparentUnlitParticleArgbPixelShader,
                Dx12BlendStates.HdrParticle, RasterizerDescription.CullNone,
                transparentDepth, usesDepthBuffer: true));
            pipelines.Add(Pipeline(
                Dx12PipelineKind.TransparentUnlitParticleAlphaMask,
                shaders.StaticSpriteVertexShader,
                shaders.TransparentUnlitParticleAlphaMaskPixelShader,
                Dx12BlendStates.HdrParticle, RasterizerDescription.CullNone,
                transparentDepth, usesDepthBuffer: true));
        }

        return new Dx12PipelineGroupDefinition(
            rootParameters,
            [CreateSampler(
                StaticSpriteShaderLayout.SamplerRegister,
                TextureAddressMode.Clamp,
                StaticBorderColor.TransparentBlack)],
            pipelines,
            RootSignatureFlags.AllowInputAssemblerInputLayout | RootSignatureFlags.ConstantBufferViewShaderResourceViewUnorderedAccessViewHeapDirectlyIndexed);
    }

    public static Dx12PipelineGroupDefinition CreateLightHalos(Dx12ShaderSet shaders)
    {
        var rootParameters = new[]
        {
            new RootParameter(
                new RootConstants(
                    LightHaloShaderLayout.SceneConstantsRegister,
                    0,
                    LightHaloShaderLayout.SceneConstantsCount),
                ShaderVisibility.All),
            new RootParameter(
                RootParameterType.ShaderResourceView,
                new RootDescriptor(LightHaloShaderLayout.InstanceBufferRegister, 0),
                ShaderVisibility.Vertex),
            TextureTable(LightHaloShaderLayout.TextureRegister)
        };

        return new Dx12PipelineGroupDefinition(
            rootParameters,
            [CreateSampler(
                LightHaloShaderLayout.SamplerRegister,
                TextureAddressMode.Clamp,
                StaticBorderColor.TransparentBlack)],
            [Pipeline(
                Dx12PipelineKind.LightHalo,
                shaders.LightHaloVertexShader,
                shaders.LightHaloPixelShader,
                CreatePremultipliedBlend(),
                RasterizerDescription.CullNone,
                DepthStencilDescription.None,
                usesDepthBuffer: false)]);
    }

    public static Dx12PipelineGroupDefinition CreateModels(
        Dx12ShaderSet shaders,
        Dx12ModelPipelineOptions? options = null)
    {
        options ??= new Dx12ModelPipelineOptions();
        var rootParameters = new[]
        {
            new(new RootConstants(
                ModelShaderLayout.ModelConstantsRegister,
                0,
                ModelShaderLayout.ModelConstantsCount), ShaderVisibility.All),
            TextureTable(ModelShaderLayout.ModelTextureRegister),
            TextureTable(ModelShaderLayout.ModelOverlayTextureRegister),
            new(new RootConstants(
                ModelShaderLayout.SceneConstantsRegister,
                0,
                ModelShaderLayout.SceneConstantsCount), ShaderVisibility.All),
            TextureTable(ModelShaderLayout.SurfaceLightMapRegister)
        };

        var depth = CreateLessEqualDepth();
        // ARGB model textures are authored as cutouts. SacredModel discards uncovered
        // texels, so covered fragments must still populate depth for the mesh to
        // occlude itself. Only composited effects and particles skip depth writes.
        var transparentEffectDepth = depth;
        transparentEffectDepth.DepthWriteMask = DepthWriteMask.Zero;
        var particleDepth = depth;
        particleDepth.DepthWriteMask = DepthWriteMask.Zero;
        var particleBlend = CreateParticleBlend(options.HdrOutput);
        var shadowDepth = CreateShadowDepth();
        var pipelines = new List<Dx12GraphicsPipelineDefinition>
        {
            ModelPipeline(Dx12PipelineKind.ModelShadow, shaders.ModelShadowVertexShader, shaders.ModelShadowPixelShader,
                CreateMaximumBlend(), RasterizerDescription.CullNone, shadowDepth, Format.R8_UNorm),
            Pipeline(Dx12PipelineKind.GroundShadow, shaders.GroundShadowVertexShader, shaders.GroundShadowPixelShader,
                CreateMaximumBlend(), RasterizerDescription.CullNone, shadowDepth, usesDepthBuffer: false,
                renderTargetFormat: Format.R8_UNorm),
            ModelPipeline(Dx12PipelineKind.StaticModel, shaders.ModelVertexShader, Dx12OpaqueShader.Create(shaders.ModelPixelShader),
                Dx12BlendStates.Opaque, RasterizerDescription.CullClockwise, depth),
            ModelPipeline(Dx12PipelineKind.SolidModel, shaders.ModelVertexShader,
                options.SamplerAddressMode == TextureAddressMode.Border && options.SamplerBorderColor == StaticBorderColor.TransparentBlack
                    ? Dx12OpaqueShader.Create(shaders.ModelPixelShader)
                    : Dx12SolidShader.Create(shaders.ModelPixelShader),
                Dx12BlendStates.Opaque, RasterizerDescription.CullClockwise, depth),
            ModelPipeline(Dx12PipelineKind.TransparentModel, shaders.ModelVertexShader, shaders.ModelPixelShader,
                Dx12BlendStates.StraightAlpha, RasterizerDescription.CullClockwise, depth),
            ModelPipeline(Dx12PipelineKind.VampireArmor, shaders.ModelVertexShader, shaders.ModelPixelShader,
                CreateAdditiveModelBlend(), RasterizerDescription.CullClockwise, depth),
            ModelPipeline(Dx12PipelineKind.AnimatedModel, shaders.AnimatedModelVertexShader, shaders.AnimatedModelPixelShader,
                Dx12BlendStates.StraightAlpha, RasterizerDescription.CullClockwise, depth),
            ModelPipeline(Dx12PipelineKind.EffectModel, shaders.EffectModelVertexShader, shaders.EffectModelPixelShader,
                BlendDescription.AlphaBlend, RasterizerDescription.CullClockwise, depth),
            ModelPipeline(Dx12PipelineKind.TransparentEffectModel, shaders.EffectModelVertexShader, shaders.EffectModelPixelShader,
                BlendDescription.AlphaBlend, RasterizerDescription.CullClockwise, transparentEffectDepth),
            ModelPipeline(Dx12PipelineKind.TransparentItemParticle, shaders.ItemParticleVertexShader, shaders.ItemParticlePixelShader,
                particleBlend, RasterizerDescription.CullNone, particleDepth),
            ModelPipeline(Dx12PipelineKind.ItemGlow, shaders.ItemGlowVertexShader, shaders.ItemGlowPixelShader,
                particleBlend, RasterizerDescription.CullNone, particleDepth)
        };

        if (options.IncludeDenseParticle)
        {
            pipelines.Add(ModelPipeline(
                Dx12PipelineKind.DenseItemParticle,
                shaders.ItemParticleVertexShader,
                shaders.ItemParticlePixelShader,
                particleBlend,
                RasterizerDescription.CullNone,
                particleDepth));
        }

        if (options.HdrOutput)
        {
            pipelines.Add(ModelPipeline(Dx12PipelineKind.ItemParticleRgb,
                shaders.ItemParticleVertexShader, shaders.ItemParticleRgbPixelShader,
                particleBlend, RasterizerDescription.CullNone, particleDepth));
            pipelines.Add(ModelPipeline(Dx12PipelineKind.ItemParticleArgb,
                shaders.ItemParticleVertexShader, shaders.ItemParticleArgbPixelShader,
                particleBlend, RasterizerDescription.CullNone, particleDepth));
            pipelines.Add(ModelPipeline(Dx12PipelineKind.ItemParticleAlphaMask,
                shaders.ItemParticleVertexShader, shaders.ItemParticleAlphaMaskPixelShader,
                particleBlend, RasterizerDescription.CullNone, particleDepth));
            pipelines.Add(ModelPipeline(Dx12PipelineKind.ItemGlowRgb,
                shaders.ItemGlowVertexShader, shaders.ItemGlowRgbPixelShader,
                particleBlend, RasterizerDescription.CullNone, particleDepth));
            pipelines.Add(ModelPipeline(Dx12PipelineKind.ItemGlowArgb,
                shaders.ItemGlowVertexShader, shaders.ItemGlowArgbPixelShader,
                particleBlend, RasterizerDescription.CullNone, particleDepth));
            pipelines.Add(ModelPipeline(Dx12PipelineKind.ItemGlowAlphaMask,
                shaders.ItemGlowVertexShader, shaders.ItemGlowAlphaMaskPixelShader,
                particleBlend, RasterizerDescription.CullNone, particleDepth));
        }

        if (options.IncludeInventoryUi)
        {
            pipelines.Add(ModelPipeline(
                Dx12PipelineKind.InventoryUi,
                shaders.InventoryUiVertexShader,
                shaders.InventoryUiPixelShader,
                Dx12BlendStates.StraightAlpha,
                RasterizerDescription.CullNone,
                CreateDisabledDepth()));
        }

        return new Dx12PipelineGroupDefinition(
            rootParameters,
            [CreateSampler(
                ModelShaderLayout.ModelSamplerRegister,
                options.SamplerAddressMode,
                options.SamplerBorderColor)],
            pipelines, RootSignatureFlags.AllowInputAssemblerInputLayout |
                RootSignatureFlags.ConstantBufferViewShaderResourceViewUnorderedAccessViewHeapDirectlyIndexed);
    }

    private static Dx12GraphicsPipelineDefinition Pipeline(
        Dx12PipelineKind kind,
        Dx12ShaderSource vertexShader,
        Dx12ShaderSource pixelShader,
        BlendDescription blendState,
        RasterizerDescription rasterizerState,
        DepthStencilDescription depthStencilState,
        bool usesDepthBuffer,
        Format renderTargetFormat = Format.Unknown) =>
        new(kind, vertexShader, pixelShader, null, blendState, rasterizerState, depthStencilState,
            usesDepthBuffer, renderTargetFormat);

    private static Dx12GraphicsPipelineDefinition ModelPipeline(
        Dx12PipelineKind kind,
        Dx12ShaderSource vertexShader,
        Dx12ShaderSource pixelShader,
        BlendDescription blendState,
        RasterizerDescription rasterizerState,
        DepthStencilDescription depthStencilState,
        Format renderTargetFormat = Format.Unknown) =>
        new(kind, vertexShader, pixelShader, ModelInputLayout, blendState, rasterizerState, depthStencilState,
            usesDepthBuffer: renderTargetFormat == Format.Unknown, renderTargetFormat: renderTargetFormat);

    private static RootParameter TextureTable(int shaderRegister, uint descriptorCount = 1) =>
        new(new RootDescriptorTable
        {
            Ranges = [new DescriptorRange(DescriptorRangeType.ShaderResourceView, descriptorCount, (uint)shaderRegister, 0, 0)]
        }, ShaderVisibility.Pixel);

    private static StaticSamplerDescription CreateSampler(
        int shaderRegister,
        TextureAddressMode addressMode,
        StaticBorderColor borderColor) =>
        new((uint)shaderRegister, Filter.MinMagMipLinear, addressMode, addressMode, addressMode, 0.0f, 16,
            ComparisonFunction.Never, borderColor, 0.0f, float.MaxValue, ShaderVisibility.Pixel, 0);

    private static DepthStencilDescription CreateLessEqualDepth()
    {
        var depth = DepthStencilDescription.Default;
        depth.DepthFunc = ComparisonFunction.LessEqual;
        return depth;
    }

    private static DepthStencilDescription CreatePainterDepth()
    {
        // Ordinary sprites follow native queue order without accessing depth.
        // Keep the DSV format in the PSO so these draws share the world target.
        return DepthStencilDescription.None;
    }

    private static DepthStencilDescription CreateTransparentSpriteDepth()
    {
        var depth = CreateLessEqualDepth();
        depth.DepthWriteMask = DepthWriteMask.Zero;
        return depth;
    }

    private static DepthStencilDescription CreateDisabledDepth()
    {
        var depth = DepthStencilDescription.Default;
        depth.DepthEnable = false;
        depth.DepthWriteMask = DepthWriteMask.Zero;
        return depth;
    }

    private static DepthStencilDescription CreateShadowDepth()
    {
        // Projected player shadows are a colour overlay on the authored world
        // surface. Static objects such as bridges can stand above water, so
        // testing against their sprite depth would prevent the player shadow
        // from reaching those visible surfaces.
        var depth = DepthStencilDescription.None;
        depth.DepthWriteMask = DepthWriteMask.Zero;
        return depth;
    }

    private static BlendDescription CreatePremultipliedBlend()
    {
        var blend = BlendDescription.AlphaBlend;
        blend.RenderTarget[0].SourceBlend = Blend.One;
        blend.RenderTarget[0].DestinationBlend = Blend.InverseSourceAlpha;
        blend.RenderTarget[0].SourceBlendAlpha = Blend.One;
        blend.RenderTarget[0].DestinationBlendAlpha = Blend.InverseSourceAlpha;
        return blend;
    }

    private static BlendDescription CreateAdditiveModelBlend()
    {
        var blend = BlendDescription.AlphaBlend;
        blend.RenderTarget[0].SourceBlend = Blend.One;
        blend.RenderTarget[0].DestinationBlend = Blend.One;
        blend.RenderTarget[0].SourceBlendAlpha = Blend.Zero;
        blend.RenderTarget[0].DestinationBlendAlpha = Blend.One;
        return blend;
    }

    private static BlendDescription CreateMaximumBlend()
    {
        var blend = BlendDescription.AlphaBlend;
        blend.RenderTarget[0].SourceBlend = Blend.One;
        blend.RenderTarget[0].DestinationBlend = Blend.One;
        blend.RenderTarget[0].BlendOperation = BlendOperation.Max;
        blend.RenderTarget[0].SourceBlendAlpha = Blend.One;
        blend.RenderTarget[0].DestinationBlendAlpha = Blend.One;
        blend.RenderTarget[0].BlendOperationAlpha = BlendOperation.Max;
        return blend;
    }

    private static BlendDescription CreateLiquidSpriteBlend()
    {
        var blend = BlendDescription.AlphaBlend;
        blend.RenderTarget[0].SourceBlend = Blend.SourceAlpha;
        return blend;
    }

    private static BlendDescription CreateParticleBlend(bool hdrOutput)
    {
        var blend = BlendDescription.AlphaBlend;
        // Shader-premultiplied RGB makes ONE / ONE equivalent to
        // Sacred's straight-colour SRC_ALPHA / ONE particle blend.
        blend.RenderTarget[0].DestinationBlend = Blend.One;
        blend.RenderTarget[0].DestinationBlendAlpha = Blend.One;

        return blend;
    }

}
