using Sacred.Engine.Platform;

namespace Sacred.Engine.Graphics.ImGui;

internal static class WindowDebugUi
{
    public static void ApplyRequests(DebugUiControlState controls, Win32Window window)
    {
        if (controls.RequestedBorderlessFullscreen is { } fullscreen)
        {
            controls.RequestedBorderlessFullscreen = null;
            window.SetBorderlessFullscreen(fullscreen);
        }
    }

    public static void Synchronize(DebugUiControlState controls, Win32Window window)
    {
        controls.BorderlessFullscreen = window.IsBorderlessFullscreen;
    }
}
