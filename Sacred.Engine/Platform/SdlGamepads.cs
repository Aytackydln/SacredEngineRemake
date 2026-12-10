using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Sacred.Engine.Diagnostics;
using SDL;
using Windows.Gaming.Input;
using static SDL.SDL3;
using static SDL.SDL_GamepadAxis;
using static SDL.SDL_GamepadButton;

namespace Sacred.Engine.Platform;

internal sealed unsafe class SdlGamepads : IDisposable
{
    private static readonly (SDL_GamepadButton Sdl, GamepadButtons Windows)[] ButtonMap =
    [
        (SDL_GAMEPAD_BUTTON_SOUTH, GamepadButtons.A),
        (SDL_GAMEPAD_BUTTON_EAST, GamepadButtons.B),
        (SDL_GAMEPAD_BUTTON_WEST, GamepadButtons.X),
        (SDL_GAMEPAD_BUTTON_NORTH, GamepadButtons.Y),
        (SDL_GAMEPAD_BUTTON_BACK, GamepadButtons.View),
        (SDL_GAMEPAD_BUTTON_START, GamepadButtons.Menu),
        (SDL_GAMEPAD_BUTTON_LEFT_STICK, GamepadButtons.LeftThumbstick),
        (SDL_GAMEPAD_BUTTON_RIGHT_STICK, GamepadButtons.RightThumbstick),
        (SDL_GAMEPAD_BUTTON_LEFT_SHOULDER, GamepadButtons.LeftShoulder),
        (SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER, GamepadButtons.RightShoulder),
        (SDL_GAMEPAD_BUTTON_DPAD_UP, GamepadButtons.DPadUp),
        (SDL_GAMEPAD_BUTTON_DPAD_DOWN, GamepadButtons.DPadDown),
        (SDL_GAMEPAD_BUTTON_DPAD_LEFT, GamepadButtons.DPadLeft),
        (SDL_GAMEPAD_BUTTON_DPAD_RIGHT, GamepadButtons.DPadRight)
    ];

    private readonly Dictionary<SDL_JoystickID, nint> _open = new();
    private SDL_Gamepad* _active;
    private long _nextScan;

    public static SdlGamepads? TryCreate()
    {
        try
        {
            var steamLaunch = (ulong.TryParse(Environment.GetEnvironmentVariable("SteamGameId"), out var gameId) && gameId != 0) ||
                              (uint.TryParse(Environment.GetEnvironmentVariable("SteamAppId"), out var appId) && appId != 0);
            // Steam owns the hardware in a Steam launch. SDL can still see the gamepad Steam presents to the game.
            SetHint("SDL_JOYSTICK_HIDAPI_STEAM"u8, !steamLaunch);
            SetHint("SDL_JOYSTICK_HIDAPI_STEAMDECK"u8, !steamLaunch);
            if (SDL_InitSubSystem((SDL_InitFlags)SDL_INIT_GAMEPAD))
            {
                SDL_SetGamepadEventsEnabled(false);
                SDL_SetJoystickEventsEnabled(false);
                EngineLog.WriteLine(steamLaunch
                    ? "Gamepad: SDL3 listening for Steam Input and system gamepads."
                    : "Gamepad: SDL3 direct controller support enabled.");
                return new SdlGamepads();
            }

            EngineLog.WriteLine($"Gamepad: SDL3 initialization failed ({Marshal.PtrToStringUTF8((nint)Unsafe_SDL_GetError())}). Using Windows gamepad input.");
        }
        catch (Exception exception) when (exception is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            EngineLog.WriteLine($"Gamepad: SDL3 unavailable ({exception.Message}). Using Windows gamepad input.");
        }

        return null;
    }

    private static void SetHint(ReadOnlySpan<byte> name, bool enabled)
    {
        fixed (byte* key = name)
        fixed (byte* value = enabled ? "1"u8 : "0"u8)
            SDL_SetHint(key, value);
    }

    public GamepadReading Read()
    {
        SDL_UpdateGamepads();
        if (Environment.TickCount64 >= _nextScan)
        {
            RefreshDevices();
            _nextScan = Environment.TickCount64 + 250;
        }

        var current = _active != null && SDL_GamepadConnected(_active) ? _active : null;
        var reading = current == null ? default : ReadPad(current);
        if (current != null && GamepadInputSource.HasInput(reading, 0.15))
            return reading;

        foreach (var handle in _open.Values)
        {
            var candidate = (SDL_Gamepad*)handle;
            if (candidate == current || !SDL_GamepadConnected(candidate))
                continue;

            var candidateReading = ReadPad(candidate);
            if (!GamepadInputSource.HasInput(candidateReading, 0.15))
                continue;

            _active = candidate;
            var name = Marshal.PtrToStringUTF8((nint)Unsafe_SDL_GetGamepadName(candidate));
            EngineLog.WriteLine($"Gamepad: reading {name} via SDL3.");
            return candidateReading;
        }

        return reading;
    }

    private void RefreshDevices()
    {
        // Dictionary.Remove is allowed during enumeration.
        foreach (var (id, handle) in _open)
        {
            var gamepad = (SDL_Gamepad*)handle;
            if (SDL_GamepadConnected(gamepad))
                continue;

            if (_active == gamepad)
                _active = null;
            SDL_CloseGamepad(gamepad);
            _open.Remove(id);
        }

        int count;
        var ids = SDL_GetGamepads(&count);
        try
        {
            for (var i = 0; ids != null && i < count; i++)
            {
                if (_open.ContainsKey(ids[i]))
                    continue;

                var gamepad = SDL_OpenGamepad(ids[i]);
                if (gamepad != null)
                {
                    _open.Add(ids[i], (nint)gamepad);
                    var name = Marshal.PtrToStringUTF8((nint)Unsafe_SDL_GetGamepadName(gamepad));
                    EngineLog.WriteLine($"Gamepad: detected {name} via SDL3.");
                }
            }
        }
        finally
        {
            SDL_free((nint)ids);
        }
    }

    private static GamepadReading ReadPad(SDL_Gamepad* gamepad)
    {
        var buttons = GamepadButtons.None;
        foreach (var (sdl, windows) in ButtonMap)
        {
            if (SDL_GetGamepadButton(gamepad, sdl))
                buttons |= windows;
        }

        return new GamepadReading
        {
            Buttons = buttons,
            LeftThumbstickX = Stick(SDL_GetGamepadAxis(gamepad, SDL_GAMEPAD_AXIS_LEFTX)),
            LeftThumbstickY = -Stick(SDL_GetGamepadAxis(gamepad, SDL_GAMEPAD_AXIS_LEFTY)),
            RightThumbstickX = Stick(SDL_GetGamepadAxis(gamepad, SDL_GAMEPAD_AXIS_RIGHTX)),
            RightThumbstickY = -Stick(SDL_GetGamepadAxis(gamepad, SDL_GAMEPAD_AXIS_RIGHTY)),
            LeftTrigger = SDL_GetGamepadAxis(gamepad, SDL_GAMEPAD_AXIS_LEFT_TRIGGER) / 32767.0,
            RightTrigger = SDL_GetGamepadAxis(gamepad, SDL_GAMEPAD_AXIS_RIGHT_TRIGGER) / 32767.0
        };
    }

    private static double Stick(short value) => value / (value < 0 ? 32768.0 : 32767.0);

    public void Dispose()
    {
        foreach (var handle in _open.Values)
            SDL_CloseGamepad((SDL_Gamepad*)handle);
        _open.Clear();
        _active = null;
        SDL_QuitSubSystem((SDL_InitFlags)SDL_INIT_GAMEPAD);
    }
}
