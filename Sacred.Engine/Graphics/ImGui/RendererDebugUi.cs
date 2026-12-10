using System;
using Sacred.Engine.Scene.InGame;

namespace Sacred.Engine.Graphics.ImGui;

internal static class RendererDebugUi
{
    public static void ApplyGraphicsRequests(DebugUiControlState controls, Dx12Renderer renderer, InGameScene? scene)
    {
        if (controls.RequestedResistanceGlow is { } glow)
        {
            controls.RequestedResistanceGlow = null;
            renderer.ResistanceGlow = glow;
            EngineLog.WriteLine($"Debug input: resistance glow {glow}");
        }
        if (controls.RequestedStaticCutoutsEnabled is { } staticCutouts)
        {
            controls.RequestedStaticCutoutsEnabled = null;
            renderer.StaticCutoutsEnabled = staticCutouts;
            EngineLog.WriteLine($"Debug input: {renderer.StaticCutoutStatus}");
        }
        if (controls.RequestedStaticCutoutBudgetMiB is { } staticCutoutBudget)
        {
            controls.RequestedStaticCutoutBudgetMiB = null;
            renderer.StaticCutoutBudgetMiB = staticCutoutBudget;
            EngineLog.WriteLine($"Debug input: {renderer.StaticCutoutStatus}");
        }
        if (controls.RequestedSkinningMode is { } skinningMode)
        {
            controls.RequestedSkinningMode = null;
            if (renderer.WorldInitialized) renderer.SetSkinningMode(skinningMode);
            EngineLog.WriteLine($"Debug input: model skinning {skinningMode}");
        }
        if (controls.RequestedParticleSimulation is { } particleSimulation)
        {
            controls.RequestedParticleSimulation = null;
            scene?.SetParticleSimulation(particleSimulation);
        }
        if (controls.RequestedHdrEnabled is { } hdrEnabled)
        {
            controls.RequestedHdrEnabled = null;
            if (renderer.IsHdrEnabled != hdrEnabled)
                renderer.ToggleHdr();
        }
    }

    public static void ApplyResolutionRequests(DebugUiControlState controls, Dx12Renderer renderer)
    {
        if (controls.RequestedRenderResolutionPercentage is { } renderResolutionPercentage)
        {
            controls.RequestedRenderResolutionPercentage = null;
            renderer.SetRenderResolutionPercentage(renderResolutionPercentage);
        }

        if (controls.RequestedAutoRenderResolution is { } autoResolution)
        {
            controls.RequestedAutoRenderResolution = null;
            renderer.SetAutoRenderResolution(autoResolution);
        }

        if (controls.RequestedAutoRenderResolutionRange is { } autoResolutionRange)
        {
            controls.RequestedAutoRenderResolutionRange = null;
            renderer.SetAutoRenderResolutionRange(autoResolutionRange.Minimum, autoResolutionRange.Maximum);
        }

        if (controls.RequestedAutoRenderResolutionStepSnapping is { } autoResolutionStepSnapping)
        {
            controls.RequestedAutoRenderResolutionStepSnapping = null;
            renderer.SetAutoRenderResolutionStepSnapping(
                autoResolutionStepSnapping.Enabled,
                autoResolutionStepSnapping.StepPercentage);
        }

        if (controls.RequestedRenderScalingMode is { } renderScalingMode)
        {
            controls.RequestedRenderScalingMode = null;
            renderer.SetRenderScalingMode(renderScalingMode);
        }
    }

    public static void Synchronize(DebugUiControlState controls, Dx12Renderer renderer)
    {
        controls.ResistanceGlow = renderer.ResistanceGlow;
        controls.StaticCutoutsEnabled = renderer.StaticCutoutsEnabled;
        controls.StaticCutoutBudgetMiB = renderer.StaticCutoutBudgetMiB;
        controls.HdrEnabled = renderer.IsHdrEnabled;
        controls.SkinningMode = renderer.SkinningMode;
        controls.RenderResolutionPercentage = (int)MathF.Round(renderer.RenderResolutionPercentage * 100);
        controls.AutoRenderResolution = renderer.AutoRenderResolution;
        controls.AutoRenderResolutionMinimumPercentage =
            renderer.AutoRenderResolutionMinimumPercentage;
        controls.AutoRenderResolutionMaximumPercentage =
            renderer.AutoRenderResolutionMaximumPercentage;
        controls.AutoRenderResolutionStepSnapping =
            renderer.AutoRenderResolutionStepSnapping;
        controls.AutoRenderResolutionStepPercentage =
            renderer.AutoRenderResolutionStepPercentage;
        controls.RenderScalingMode = renderer.RenderScalingMode;
    }
}
