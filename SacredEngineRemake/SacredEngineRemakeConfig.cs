#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using Sacred.Engine;
using Sacred.Engine.Graphics;
using Sacred.Engine.Graphics.Skinning;
using Sacred.Engine.Latency;
using Sacred.Engine.Scene.InGame;
using Sacred.Granny.Abstractions;
using Sacred.Particles;
using Sacred.World;

namespace SacredRemake;

internal static class SacredEngineRemakeConfig
{
    private const string FileName = "SacredEngineRemake.cfg";

    private const string HdrKey = "HDR";
    private const string HdrSceneBrightnessKey = "HDR_SCENE_BRIGHTNESS_NITS";
    private const string HdrUiBrightnessKey = "HDR_UI_BRIGHTNESS_NITS";
    private const string HdrSunDiffuseKey = "HDR_SUN_DIFFUSE_NITS";
    private const string HdrSunSpecularKey = "HDR_SUN_SPECULAR_NITS";
    private const string HdrUnlitSpriteKey = "HDR_UNLIT_SPRITE_NITS";
    private const string BorderlessFullscreenKey = "BORDERLESS_FULLSCREEN";
    private const string WindowedWidthKey = "WINDOWED_WIDTH";
    private const string WindowedHeightKey = "WINDOWED_HEIGHT";
    private const string WindowedXKey = "WINDOWED_X";
    private const string WindowedYKey = "WINDOWED_Y";
    private const string WindowedMaximizedKey = "WINDOWED_MAXIMIZED";
    private const string FramePacingKey = "FRAME_PACING";
    private const string ManualFrameRateKey = "MANUAL_FRAME_RATE";
    private const string LowLatencyKey = "LOW_LATENCY";
    private const string RenderResolutionPercentageKey = "RENDER_RESOLUTION_PERCENTAGE";
    private const string AutoRenderResolutionKey = "AUTO_RENDER_RESOLUTION";
    private const string AutoRenderResolutionMinimumPercentageKey = "AUTO_RENDER_RESOLUTION_MINIMUM_PERCENTAGE";
    private const string AutoRenderResolutionMaximumPercentageKey = "AUTO_RENDER_RESOLUTION_MAXIMUM_PERCENTAGE";
    private const string AutoRenderResolutionStepSnappingKey = "AUTO_RENDER_RESOLUTION_STEP_SNAPPING";
    private const string AutoRenderResolutionStepPercentageKey = "AUTO_RENDER_RESOLUTION_STEP_PERCENTAGE";
    private const string ResistanceGlowKey = "RESISTANCE_GLOW";
    private const string RenderScalingModeKey = "RENDER_SCALING_MODE";
    private const string GrannyBackendKey = "GRANNY_BACKEND";
    private const string WorldLightingKey = "WORLD_LIGHTING";
    private const string SectorLoadModeKey = "LOADED_SECTORS";
    private const string WaitForSectorGpuUploadsKey = "WAIT_FOR_SECTOR_GPU_UPLOADS";
    private const string StairsTilesKey = "STAIRS_TILES";
    private const string BlockedTilesKey = "BLOCKED_TILES";
    private const string PlayerMovementSpeedKey = "PLAYER_MOVEMENT_SPEED";
    private const string ParticleQualityKey = "PARTICLE_QUALITY";
    private const string ParticleSimulationKey = "PARTICLE_SIMULATION";
    private const string SkinningModeKey = "MODEL_SKINNING";
    private const string CharacterKey = "CHARACTER";
    private const string LocationXKey = "LOCATION_X";
    private const string LocationYKey = "LOCATION_Y";

    public static SacredGameSaveState Load(string gameDirectory)
    {
        var path = Path.Combine(gameDirectory, FileName);
        if (!File.Exists(path))
        {
            Console.WriteLine($"Remake config not found; using defaults: {path}");
            return new SacredGameSaveState();
        }

        try
        {
            var values = ReadValues(path);
            Vector2? location = TryReadLocation(values, out var savedLocation)
                ? savedLocation
                : null;
            var state = new SacredGameSaveState
            {
                BorderlessFullscreen = ReadBoolean(values, BorderlessFullscreenKey),
                WindowedWidth = ReadPositiveInteger(values, WindowedWidthKey, 1600),
                WindowedHeight = ReadPositiveInteger(values, WindowedHeightKey, 900),
                WindowedX = ReadInteger(values, WindowedXKey, 100),
                WindowedY = ReadInteger(values, WindowedYKey, 100),
                WindowedMaximized = ReadBoolean(values, WindowedMaximizedKey),
                HdrEnabled = ReadBoolean(values, HdrKey),
                HdrBrightness = new HdrBrightnessSettings
                {
                    SceneBrightnessNits = ReadFiniteFloat(
                        values, HdrSceneBrightnessKey, HdrBrightnessSettings.DefaultSceneBrightnessNits),
                    UiBrightnessNits = ReadFiniteFloat(
                        values, HdrUiBrightnessKey, HdrBrightnessSettings.DefaultUiBrightnessNits),
                    SunDiffuseNits = ReadFiniteFloat(
                        values, HdrSunDiffuseKey, HdrBrightnessSettings.DefaultSunDiffuseNits),
                    SunSpecularNits = ReadFiniteFloat(
                        values, HdrSunSpecularKey, HdrBrightnessSettings.DefaultSunSpecularNits),
                    UnlitSpriteNits = ReadFiniteFloat(
                        values, HdrUnlitSpriteKey, HdrBrightnessSettings.DefaultUnlitSpriteNits)
                },
                FramePacingMode = ReadEnum(values, FramePacingKey, FramePacingMode.VariableRefreshRate),
                ManualFrameRate = ReadInteger(values, ManualFrameRateKey, 60),
                LowLatencyMode = ReadEnum(values, LowLatencyKey, LowLatencyMode.On),
                RenderResolutionPercentage = ReadInteger(values, RenderResolutionPercentageKey, 100),
                AutoRenderResolution = ReadBoolean(values, AutoRenderResolutionKey),
                AutoRenderResolutionMinimumPercentage = ReadInteger(
                    values,
                    AutoRenderResolutionMinimumPercentageKey,
                    TileResolutionScaling.MinimumPercentage),
                AutoRenderResolutionMaximumPercentage = ReadInteger(
                    values,
                    AutoRenderResolutionMaximumPercentageKey,
                    TileResolutionScaling.MaximumPercentage),
                AutoRenderResolutionStepSnapping = ReadBoolean(values, AutoRenderResolutionStepSnappingKey),
                AutoRenderResolutionStepPercentage = ReadInteger(
                    values,
                    AutoRenderResolutionStepPercentageKey,
                    TileResolutionScaling.DefaultStepPercentage),
                ResistanceGlow = ReadEnum(values, ResistanceGlowKey, ResistanceGlowMode.ClassicSacred),
                RenderScalingMode = ReadEnum(values, RenderScalingModeKey, RenderScalingMode.Bilinear),
                GrannyBackend = ReadEnum(values, GrannyBackendKey, GrnBackendKind.ManagedParser),
                WorldLightingMode = ReadEnum(values, WorldLightingKey, WorldLightingMode.TimedDayNightCycle),
                SectorLoadMode = ReadEnum(values, SectorLoadModeKey, SectorLoadMode.Four),
                WaitForSectorGpuUploads = ReadBoolean(values, WaitForSectorGpuUploadsKey),
                StairsTilesVisible = ReadBoolean(values, StairsTilesKey),
                BlockedTilesVisible = ReadBoolean(values, BlockedTilesKey),
                PlayerMovementSpeedMultiplier = ReadFiniteFloat(values, PlayerMovementSpeedKey, 1.0f),
                ParticleQuality = ReadEnum(values, ParticleQualityKey, SacredParticleQuality.High),
                ParticleSimulation = ReadEnum(values, ParticleSimulationKey, ParticleSimulationMode.Auto),
                SkinningMode = ReadEnum(values, SkinningModeKey, SkinningMode.Auto),
                CharacterName = ReadString(values, CharacterKey),
                CampaignScriptsDirectory = ReadString(values, "CAMPAIGN_SCRIPTS_DIRECTORY"),
                LastLocation = location
            };

            Console.WriteLine($"Loaded remake config: {path}");
            return state;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Could not load remake config '{path}'; using defaults. {exception.Message}");
            return new SacredGameSaveState();
        }
    }

    public static void Save(string gameDirectory, SacredGameSaveState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var path = Path.Combine(gameDirectory, FileName);
        var temporaryPath = path + ".tmp";

        try
        {
            var lines = BuildLines(state);
            File.WriteAllLines(temporaryPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporaryPath, path, overwrite: true);
            Console.WriteLine($"Saved remake config: {path}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Could not save remake config '{path}'. {exception.Message}");
        }
    }

    private static Dictionary<string, string> ReadValues(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(path))
        {
            var separator = line.IndexOf(':');
            if (separator < 0)
                continue;

            var name = line[..separator].Trim();
            if (name.Length == 0)
                continue;

            values[name] = line[(separator + 1)..].Trim();
        }

        return values;
    }

    private static string[] BuildLines(SacredGameSaveState state)
    {
        return
        [
            $"{BorderlessFullscreenKey} : {FormatBoolean(state.BorderlessFullscreen)}",
            $"{WindowedWidthKey} : {state.WindowedWidth}",
            $"{WindowedHeightKey} : {state.WindowedHeight}",
            $"{WindowedXKey} : {state.WindowedX}",
            $"{WindowedYKey} : {state.WindowedY}",
            $"{WindowedMaximizedKey} : {FormatBoolean(state.WindowedMaximized)}",
            $"{HdrKey} : {FormatBoolean(state.HdrEnabled)}",
            $"{HdrSceneBrightnessKey} : {FormatFloat(state.HdrBrightness.SceneBrightnessNits)}",
            $"{HdrUiBrightnessKey} : {FormatFloat(state.HdrBrightness.UiBrightnessNits)}",
            $"{HdrSunDiffuseKey} : {FormatFloat(state.HdrBrightness.SunDiffuseNits)}",
            $"{HdrSunSpecularKey} : {FormatFloat(state.HdrBrightness.SunSpecularNits)}",
            $"{HdrUnlitSpriteKey} : {FormatFloat(state.HdrBrightness.UnlitSpriteNits)}",
            $"{FramePacingKey} : {state.FramePacingMode}",
            $"{ManualFrameRateKey} : {state.ManualFrameRate}",
            $"{LowLatencyKey} : {state.LowLatencyMode}",
            $"{RenderResolutionPercentageKey} : {state.RenderResolutionPercentage}",
            $"{AutoRenderResolutionKey} : {FormatBoolean(state.AutoRenderResolution)}",
            $"{AutoRenderResolutionMinimumPercentageKey} : {state.AutoRenderResolutionMinimumPercentage}",
            $"{AutoRenderResolutionMaximumPercentageKey} : {state.AutoRenderResolutionMaximumPercentage}",
            $"{AutoRenderResolutionStepSnappingKey} : {FormatBoolean(state.AutoRenderResolutionStepSnapping)}",
            $"{AutoRenderResolutionStepPercentageKey} : {state.AutoRenderResolutionStepPercentage}",
            $"{RenderScalingModeKey} : {state.RenderScalingMode}",
            $"{ResistanceGlowKey} : {state.ResistanceGlow}",
            $"{GrannyBackendKey} : {state.GrannyBackend}",
            $"{WorldLightingKey} : {state.WorldLightingMode}",
            $"{SectorLoadModeKey} : {(int)state.SectorLoadMode}",
            $"{WaitForSectorGpuUploadsKey} : {FormatBoolean(state.WaitForSectorGpuUploads)}",
            $"{StairsTilesKey} : {FormatBoolean(state.StairsTilesVisible)}",
            $"{BlockedTilesKey} : {FormatBoolean(state.BlockedTilesVisible)}",
            $"{PlayerMovementSpeedKey} : {FormatFloat(state.PlayerMovementSpeedMultiplier)}",
            $"{ParticleQualityKey} : {state.ParticleQuality}",
            $"{ParticleSimulationKey} : {state.ParticleSimulation}",
            $"{SkinningModeKey} : {state.SkinningMode}",
            $"{CharacterKey} : {SanitizeLineValue(state.CharacterName)}",
            $"CAMPAIGN_SCRIPTS_DIRECTORY : {SanitizeLineValue(state.CampaignScriptsDirectory)}",
            $"{LocationXKey} : {FormatLocationComponent(state.LastLocation?.X)}",
            $"{LocationYKey} : {FormatLocationComponent(state.LastLocation?.Y)}"
        ];
    }

    private static bool ReadBoolean(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) &&
        (value == "1" || bool.TryParse(value, out var parsed) && parsed);

    private static bool ReadBoolean(
        IReadOnlyDictionary<string, string> values,
        string key,
        bool defaultValue) =>
        values.ContainsKey(key) ? ReadBoolean(values, key) : defaultValue;

    private static int ReadPositiveInteger(
        IReadOnlyDictionary<string, string> values,
        string key,
        int fallback) =>
        values.TryGetValue(key, out var value) && int.TryParse(value, out var parsed) && parsed > 0
            ? parsed
            : fallback;

    private static int ReadInteger(
        IReadOnlyDictionary<string, string> values,
        string key,
        int fallback) =>
        values.TryGetValue(key, out var value) && int.TryParse(value, out var parsed)
            ? parsed
            : fallback;

    private static string? ReadString(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;

    private static TEnum ReadEnum<TEnum>(
        IReadOnlyDictionary<string, string> values,
        string key,
        TEnum fallback)
        where TEnum : struct, Enum
    {
        return values.TryGetValue(key, out var value) &&
               Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) &&
               Enum.IsDefined(parsed)
            ? parsed
            : fallback;
    }

    private static bool TryReadLocation(
        IReadOnlyDictionary<string, string> values,
        out Vector2 location)
    {
        if (TryReadFiniteFloat(values, LocationXKey, out var x) &&
            TryReadFiniteFloat(values, LocationYKey, out var y))
        {
            location = new Vector2(x, y);
            return true;
        }

        location = default;
        return false;
    }

    private static bool TryReadFiniteFloat(
        IReadOnlyDictionary<string, string> values,
        string key,
        out float value)
    {
        value = default;
        return values.TryGetValue(key, out var text) &&
               float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               float.IsFinite(value);
    }

    private static float ReadFiniteFloat(
        IReadOnlyDictionary<string, string> values,
        string key,
        float fallback) =>
        TryReadFiniteFloat(values, key, out var value) ? value : fallback;

    private static int FormatBoolean(bool value) => value ? 1 : 0;

    private static string FormatLocationComponent(float? value) =>
        value?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string FormatFloat(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string SanitizeLineValue(string? value) =>
        (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
}
