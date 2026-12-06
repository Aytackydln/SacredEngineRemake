using System;
using Sacred.Engine.Graphics;
using Sacred.Engine.Latency;
using Sacred.Granny.Diagnostics;
using Sacred.Particles.Diagnostics;

namespace Sacred.Engine.Cheats;

internal static class TimingCheatOptions
{
    // Null leaves the option to another handler. False carries an error for a recognized command.
    public static bool? Apply(string option, string value, Dx12Renderer renderer, FramePacingController framePacing, out string message)
    {
        switch (option)
        {
            case "frame-log" when CheatOptionValues.TryParseBoolean(value, out var frameLog):
                renderer.FrameTiming.Enabled = frameLog;
                message = $"frame timing log {(frameLog ? "enabled" : "disabled")}";
                return true;
            case "animation-hz" when int.TryParse(value, out var animationHz) && animationHz is >= 1 and <= 1000:
                Sacred.Granny.Animation.GrnCpuPoseRequestAdapter.UpdatesPerSecond = animationHz;
                message = $"animation update rate {animationHz} Hz";
                return true;
            case "animation-log" when CheatOptionValues.TryParseBoolean(value, out var animationLog):
                renderer.FrameTiming.Animation.Reset();
                AnimationPerformance.Enabled = animationLog;
                ParticlePerformance.Enabled = animationLog;
                message = $"animation timing log {(animationLog ? "enabled" : "disabled")}";
                return true;
            case "pacing" when TryParseFramePacing(value, out var pacingMode):
                framePacing.SetMode(pacingMode);
                message = $"frame pacing set to {framePacing.Status}";
                return true;
            case "fps" when int.TryParse(value, out var manualFrameRate):
                framePacing.SetManualFrameRate(manualFrameRate);
                message = $"manual frame rate set to {framePacing.ManualFrameRate} FPS";
                return true;
            case "latency" when TryParseLowLatencyMode(value, out var latencyMode):
                framePacing.SetLowLatencyMode(latencyMode);
                message = $"low latency set to {latencyMode}";
                return true;
        }
        message = string.Empty;
        return null;
    }

    private static bool TryParseFramePacing(string value, out FramePacingMode mode)
    {
        mode = value.ToLowerInvariant() switch
        {
            "vrr" => FramePacingMode.VariableRefreshRate,
            "vsync" => FramePacingMode.VSync,
            "limit" or "limiter" => FramePacingMode.MonitorRefreshLimiter,
            "manual" => FramePacingMode.Manual,
            _ => default
        };
        return value.Equals("vrr", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("vsync", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("limit", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("limiter", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("manual", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseLowLatencyMode(string value, out LowLatencyMode mode)
    {
        mode = value.ToLowerInvariant() switch
        {
            "off" => LowLatencyMode.Off,
            "on" => LowLatencyMode.On,
            "boost" or "onplusboost" => LowLatencyMode.OnPlusBoost,
            _ => default
        };
        return value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("on", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("boost", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("onplusboost", StringComparison.OrdinalIgnoreCase);
    }
}
