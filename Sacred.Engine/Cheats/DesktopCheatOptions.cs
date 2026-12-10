using System;
using Sacred.Engine.Graphics;
using Sacred.Engine.Platform;

namespace Sacred.Engine.Cheats;

internal static class DesktopCheatOptions
{
    // Null leaves the option to another handler. False carries an error for a recognized command.
    public static bool? Apply(string option, string value, Win32Window window, Dx12Renderer renderer, out string message)
    {
        switch (option)
        {
            case "terminal" when CheatOptionValues.TryParseBoolean(value, out var terminalOpen):
                renderer.DebugUiControls.Terminal.SetOpen(terminalOpen);
                window.Input.TerminalWantsInput = terminalOpen;
                message = $"cheat terminal {(terminalOpen ? "opened" : "closed")}";
                return true;
            case "particle-panel" when value is "play" or "toggles":
                renderer.DebugUiControls.PlayerPanelVisible = true;
                renderer.DebugUiControls.RequestedParticlePanelOpen = true;
                renderer.DebugUiControls.RequestedParticlePreviewMode = value == "play";
                message = $"particle panel showing {value}";
                return true;
            case "resistance-glow" when value is "classic" or "aura" or "disabled":
                renderer.ResistanceGlow = value switch
                {
                    "classic" => ResistanceGlowMode.ClassicSacred,
                    "aura" => ResistanceGlowMode.EnergyAura,
                    _ => ResistanceGlowMode.Disabled
                };
                message = $"resistance glow {renderer.ResistanceGlow}";
                return true;
            case "graphics-panel" when CheatOptionValues.TryParseBoolean(value, out var graphicsPanel):
                renderer.DebugUiControls.GraphicsPanelVisible = graphicsPanel;
                message = $"graphics panel {(graphicsPanel ? "visible" : "hidden")}";
                return true;
            case "player-panel" when CheatOptionValues.TryParseBoolean(value, out var playerPanel):
                renderer.DebugUiControls.PlayerPanelVisible = playerPanel;
                message = $"player panel {(playerPanel ? "visible" : "hidden")}";
                return true;
            case "particle-panel" when CheatOptionValues.TryParseBoolean(value, out var particlePanel):
                renderer.DebugUiControls.PlayerPanelVisible = true;
                renderer.DebugUiControls.RequestedParticlePanelOpen = particlePanel;
                message = $"particle panel {(particlePanel ? "opened" : "closed")}";
                return true;
            case "window-size":
                var dimensions = value.Split('x', StringSplitOptions.TrimEntries);
                if (dimensions.Length != 2 || !int.TryParse(dimensions[0], out var windowWidth) ||
                    !int.TryParse(dimensions[1], out var windowHeight) ||
                    windowWidth is < 320 or > 16384 || windowHeight is < 320 or > 16384 ||
                    window.IsBorderlessFullscreen || window.WindowedMaximized)
                {
                    message = "window-size requires <width>x<height> (320..16384) in a restored window";
                    return false;
                }
                window.SetWindowedSize(windowWidth, windowHeight);
                message = $"window resized to {windowWidth}x{windowHeight}";
                return true;
            case "viewport":
                message = $"viewport client {window.ClientWidth}x{window.ClientHeight}, output {renderer.OutputWidth}x{renderer.OutputHeight}, scene {renderer.RenderWidth}x{renderer.RenderHeight}, resolution {renderer.RenderResolutionPercentage * 100:0.##}%, auto {renderer.AutoRenderResolution}";
                return true;
            case "quit":
                window.RequestQuit();
                message = "shutdown requested";
                return true;
        }
        message = string.Empty;
        return null;
    }
}
