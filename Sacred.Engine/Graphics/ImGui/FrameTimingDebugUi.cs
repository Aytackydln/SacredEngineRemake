using Sacred.Engine.Latency;

namespace Sacred.Engine.Graphics.ImGui;

internal static class FrameTimingDebugUi
{
    public static void ApplyRequests(DebugUiControlState controls, FramePacingController framePacing)
    {
        if (controls.RequestedFramePacingMode is { } framePacingMode)
        {
            controls.RequestedFramePacingMode = null;
            framePacing.SetMode(framePacingMode);
        }

        if (controls.RequestedManualFrameRate is { } manualFrameRate)
        {
            controls.RequestedManualFrameRate = null;
            framePacing.SetManualFrameRate(manualFrameRate);
        }

        if (controls.RequestedLowLatencyMode is { } lowLatencyMode)
        {
            controls.RequestedLowLatencyMode = null;
            framePacing.SetLowLatencyMode(lowLatencyMode);
        }
    }

    public static void Synchronize(DebugUiControlState controls, FramePacingController framePacing, LowLatencySystem latency)
    {
        controls.FramePacingMode = framePacing.Mode;
        controls.ManualFrameRate = framePacing.ManualFrameRate;
        controls.LowLatencyMode = latency.Mode;
    }
}
