using System;
using Windows.Gaming.Input;

namespace Sacred.Engine.Platform;

/// <summary>Polls one gamepad and exposes edge-triggered buttons to the active scene.</summary>
internal sealed class GamepadInputSource : IDisposable
{
    private SdlGamepads? _sdl;
    private bool _initialized;
    private GamepadButtons _previousButtons;

    public GamepadButtons Buttons { get; private set; }
    public GamepadButtons PressedButtons { get; private set; }

    public bool WasPressed(GamepadButtons button) => (PressedButtons & button) != 0;
    public bool IsDown(GamepadButtons button) => (Buttons & button) != 0;

    public void Poll(InputState input)
    {
        if (!_initialized)
        {
            _sdl = SdlGamepads.TryCreate();
            _initialized = true;
        }

        var reading = _sdl is null ? ReadWindowsGamepad() : _sdl.Read();
        if (HasInput(reading, 0.01))
            input.MarkControllerInput();

        Buttons = reading.Buttons;
        PressedButtons = Buttons & ~_previousButtons;
        _previousButtons = Buttons;
        input.LeftJoystickX = reading.LeftThumbstickX;
        input.LeftJoystickY = reading.LeftThumbstickY;
        input.RightJoystickY = reading.RightThumbstickY;
        input.GamepadWalk = (Buttons & GamepadButtons.A) != 0;
        input.GamepadDefend = reading.LeftTrigger >= 0.5;
    }

    public void Dispose() => _sdl?.Dispose();

    internal static bool HasInput(GamepadReading reading, double deadzone) =>
        reading.Buttons != GamepadButtons.None ||
        Math.Abs(reading.LeftThumbstickX) > deadzone ||
        Math.Abs(reading.LeftThumbstickY) > deadzone ||
        Math.Abs(reading.RightThumbstickX) > deadzone ||
        Math.Abs(reading.RightThumbstickY) > deadzone ||
        reading.LeftTrigger > deadzone ||
        reading.RightTrigger > deadzone;

    private static GamepadReading ReadWindowsGamepad()
    {
        var gamepads = Gamepad.Gamepads;
        return gamepads.Count == 0 ? default : gamepads[0].GetCurrentReading();
    }
}
