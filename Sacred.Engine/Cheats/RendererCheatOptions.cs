using System;
using Sacred.Engine.Graphics;
using Sacred.Engine.Graphics.Skinning;
using Sacred.Engine.Rendering;
using Sacred.Engine.Scene.InGame;
using Sacred.Particles;

namespace Sacred.Engine.Cheats;

internal static class RendererCheatOptions
{
    // Null leaves the option to another handler. False carries an error for a recognized command.
    public static bool? Apply(string option, string value, Dx12Renderer renderer, InGameScene? scene, out string message)
    {
        switch (option)
        {
            case "static-cutouts" when CheatOptionValues.TryParseBoolean(value, out var cutouts):
                renderer.StaticCutoutsEnabled = cutouts;
                message = renderer.StaticCutoutStatus;
                return true;
            case "static-cutouts" when value.Equals("status", StringComparison.OrdinalIgnoreCase):
                message = renderer.StaticCutoutStatus;
                return true;
            case "static-cutouts" when value.Equals("reset-stats", StringComparison.OrdinalIgnoreCase):
                renderer.ResetStaticSpriteStatistics();
                message = "sprite preparation statistics reset";
                return true;
            case "static-cutout-budget" when int.TryParse(value, out var cutoutBudget) && cutoutBudget is >= 0 and <= 4096:
                renderer.StaticCutoutBudgetMiB = cutoutBudget;
                message = renderer.StaticCutoutStatus;
                return true;
            case "halo-layering" when CheatOptionValues.TryParseBoolean(value, out var haloLayering):
                renderer.SetLightHaloLayering(haloLayering);
                message = $"light halos {(haloLayering ? "follow their source sprite" : "use the diagnostic overlay pass")}";
                return true;
            case "hdr" when CheatOptionValues.TryParseBoolean(value, out var hdrEnabled):
                if (renderer.IsHdrEnabled != hdrEnabled)
                    renderer.ToggleHdr();
                message = $"HDR {(hdrEnabled ? "enabled" : "disabled")}";
                return true;
            case "hdr-brightness" when float.TryParse(value, out var frameWhiteNits) && float.IsFinite(frameWhiteNits):
                renderer.SetHdrBrightness(frameWhiteNits);
                message = $"HDR frame white {renderer.HdrBrightnessSettings.SceneBrightnessNits:0.##} nits; native effect intensity";
                return true;
            case "hdr-brightness" when value.Equals("os", StringComparison.OrdinalIgnoreCase):
                message = renderer.ResetHdrBrightnessToOs()
                    ? $"HDR frame white {renderer.HdrBrightnessSettings.SceneBrightnessNits:0.##} nits from OS SDR white"
                    : "OS SDR white unavailable; frame brightness unchanged";
                return true;
            case "hdr-scene-format" when value.Equals("packed", StringComparison.OrdinalIgnoreCase) ||
                                         value.Equals("fp16", StringComparison.OrdinalIgnoreCase):
                renderer.SetPackedHdrScene(value.Equals("packed", StringComparison.OrdinalIgnoreCase));
                message = $"HDR scene format {(renderer.UsesPackedHdrScene ? "packed" : "fp16")}";
                return true;
            case "hdr-unlit-multiplier" when float.TryParse(value, out var unlitMultiplier) && float.IsFinite(unlitMultiplier):
                renderer.SetHdrUnlitColorMultiplier(unlitMultiplier);
                message = $"HDR unlit objects color multiplier {renderer.HdrBrightnessSettings.UnlitColorMultiplier:0.##}x";
                return true;
            case "hdr-particle-multiplier" when float.TryParse(value, out var particleMultiplier) && float.IsFinite(particleMultiplier):
                renderer.SetHdrParticleColorMultiplier(particleMultiplier);
                message = $"HDR particles color multiplier {renderer.HdrBrightnessSettings.ParticleColorMultiplier:0.##}x";
                return true;
            case "skin-preparation" when CheatOptionValues.TryParseBoolean(value, out var skinPreparation):
                if (!renderer.WorldInitialized)
                {
                    message = "skin preparation requires a loaded world";
                    return false;
                }
                renderer.SetSkinPreparation(skinPreparation);
                message = $"GPU skin preparation {(skinPreparation ? "enabled" : "disabled")}; independent of model skinning selection";
                return true;
            case "particle-stats":
                message = renderer.ParticleGpuStatus;
                return true;
            case "skin-stats":
                message = renderer.SkinningStatus;
                return true;
            case "shader-reload":
                renderer.ReloadShaders();
                message = "shader reload requested";
                return true;
            case "skinning" when Enum.TryParse<SkinningMode>(value, true, out var skinningMode) && Enum.IsDefined(skinningMode):
                if (!renderer.WorldInitialized)
                {
                    message = "model skinning requires a loaded world";
                    return false;
                }
                renderer.SetSkinningMode(skinningMode);
                message = $"model skinning set to {skinningMode}; " +
                          (skinningMode == SkinningMode.GpuOnly ? "CPU fallback disabled; unavailable GPU draws skipped" : "CPU fallback allowed");
                return true;
            case "gpu-only" when CheatOptionValues.TryParseBoolean(value, out var gpuOnly):
                if (!renderer.WorldInitialized || scene is null)
                {
                    message = "GPU-only requires a loaded world";
                    return false;
                }
                renderer.SetSkinningMode(gpuOnly ? SkinningMode.GpuOnly : SkinningMode.Auto);
                scene.SetParticleSimulation(gpuOnly ? ParticleSimulationMode.GpuOnly : ParticleSimulationMode.Auto);
                message = gpuOnly ? "GPU-only enabled; CPU skinning/simulation fallbacks disabled; pose sampling, particle births and lifetime accounting remain on CPU" : "GPU-only disabled; automatic GPU selection with CPU fallback restored";
                return true;
            case "gpu-skinning" when CheatOptionValues.TryParseBoolean(value, out var gpuSkinning):
                if (!renderer.WorldInitialized)
                {
                    message = "GPU skinning requires a loaded world";
                    return false;
                }
                renderer.SetGpuSkinning(gpuSkinning);
                message = gpuSkinning ? "GPU skeletal drawing requested; pose-only playback when ready" : "CPU skeletal drawing requested; current poses prepared before drawing";
                return true;
            case "gpu-pose" when CheatOptionValues.TryParseBoolean(value, out var gpuPose):
                if (!renderer.WorldInitialized)
                {
                    message = "GPU pose playback requires a loaded world";
                    return false;
                }
                renderer.SetGpuPosePlayback(gpuPose);
                message = gpuPose ? "GPU pose playback requested for independent/world models; remaining CPU consumers are reported by gpu-pose-status" : "CPU pose playback restored at the current requested sample";
                return true;
            case "gpu-pose-status":
                message = renderer.GpuPoseStatus;
                return true;
            case "world-gpu-emission" when CheatOptionValues.TryParseBoolean(value, out var worldEmission):
                if (scene is null || !renderer.WorldInitialized)
                {
                    message = "World emission requires a loaded world";
                    return false;
                }
                scene.SetWorldEmission(worldEmission);
                message = worldEmission ? "GPU-owned world-object emission enabled; previews/equipment retain their selected backends" : "World-object emission explicitly restored to its previous simulation backend";
                return true;
            case "resolution" or "res" when value.Equals("auto", StringComparison.OrdinalIgnoreCase):
                renderer.SetAutoRenderResolution(true);
                message = "render resolution set to auto (1:1 tiles)";
                return true;
            case "resolution" or "res" when int.TryParse(value, out var resolutionPercentage):
                renderer.SetRenderResolutionPercentage(Math.Clamp(resolutionPercentage, 25, 200));
                message = $"render resolution set to {renderer.RenderResolutionPercentage * 100:0.##}%";
                return true;
            case "autoscale" or "autoresolution" or "auto-resolution" when CheatOptionValues.TryParseBoolean(value, out var autoScale):
                renderer.SetAutoRenderResolution(autoScale);
                message = $"auto resolution scaling {(autoScale ? "enabled (1:1 tiles)" : "disabled")}";
                return true;
            case "scaling" when Enum.TryParse<RenderScalingMode>(value, ignoreCase: true, out var scalingMode):
                renderer.SetRenderScalingMode(scalingMode);
                message = $"render scaling mode set to {scalingMode}";
                return true;
        }
        message = string.Empty;
        return null;
    }
}
