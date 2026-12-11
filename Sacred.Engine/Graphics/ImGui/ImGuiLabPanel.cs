using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Sacred.Engine.Diagnostics;
using Sacred.Engine.Latency;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using ImGuiNET;
using DearImGui = ImGuiNET.ImGui;

namespace Sacred.Engine.Graphics.ImGui;

internal sealed class ImGuiLabPanel(string title, IReadOnlyList<LabFeature> features)
{
    private const float FrameGraphHeight = 90;
    private const float MarkerTrackHeight = 14;
    private int _featureIndex;
    private readonly int[] _sceneIndices = new int[features.Count];
    private LabScene? _lastActiveScene;
    private readonly float[] _frameSamples = new float[320];
    private LabBenchmarkRun? _plottedRun;
    private long _plotUpdatedAt;
    private int _plottedSampleCount;

    public bool Draw(
        double framesPerSecond,
        Dx12DebugOverlayStats stats,
        DebugUiControlState controls,
        Dx12DeviceContext graphics)
    {
        SelectActiveScene(controls.ActiveLabScene);
        var inWorld = controls.ActiveLabScene is not null;
        var canSwitch = controls.CanLaunchLabScene && controls.LabBackgroundLoad is null;
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoResize |
            ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings;
        var viewport = DearImGui.GetMainViewport();
        var left = viewport.WorkPos + new Vector2(12, 12);
        var available = viewport.WorkSize - new Vector2(24, 24);
        var navigationWidth = Math.Clamp(available.X * .28f, 144, 254);

        if (inWorld && !controls.LabControlsVisible)
        {
            DearImGui.SetNextWindowPos(left + new Vector2(0, Math.Max(0, available.Y - 38)), ImGuiCond.Always);
            DearImGui.Begin(title + "##show", flags | ImGuiWindowFlags.AlwaysAutoResize);
            var show = DearImGui.Button("Show lab controls");
            DearImGui.End();
            return show;
        }

        DearImGui.SetNextWindowPos(left, ImGuiCond.Always);
        DearImGui.SetNextWindowSize(new Vector2(navigationWidth, Math.Max(1, available.Y)), ImGuiCond.Always);
        DearImGui.Begin(title + "##navigation", flags);
        DearImGui.BeginDisabled(controls.LabBackgroundLoad is not null);
        if (DearImGui.Button(inWorld ? "Main menu" : "Back"))
        {
            if (inWorld)
                controls.RequestedLabExit = true;
            else
                controls.MenuPage = MainMenuPage.Home;
        }
        DearImGui.EndDisabled();
        if (inWorld && DearImGui.Button("Hide lab controls"))
        {
            DearImGui.End();
            return false;
        }
        for (var index = 0; index < features.Count; index++)
        {
            if (index == 0 || index == LabFeature.TechLab.Count)
            {
                DearImGui.Spacing();
                DearImGui.SeparatorText(index == 0 ? "Tech Lab" : "Benchmarks");
            }
            DearImGui.BeginDisabled(index < LabFeature.TechLab.Count && !canSwitch);
            if (DearImGui.Selectable(features[index].Name, index == _featureIndex))
                SelectFeature(index, controls);
            DearImGui.EndDisabled();
        }
        if (inWorld)
        {
            DearImGui.SetCursorPosY(Math.Max(DearImGui.GetCursorPosY(),
                DearImGui.GetWindowHeight() - DearImGui.GetFrameHeightWithSpacing() - 10));
            DearImGui.BeginDisabled(controls.LabBackgroundLoad is not null);
            if (DearImGui.Button("Clear cache"))
                controls.RequestedLabCacheClear = true;
            if (DearImGui.IsItemHovered())
                DearImGui.SetTooltip("Reload the current scene with fresh asset and renderer caches.");
            DearImGui.EndDisabled();
        }
        DearImGui.End();

        var right = left + new Vector2(navigationWidth + 12, 0);
        var rightWidth = Math.Max(1, available.X - navigationWidth - 12);
        var feature = features[_featureIndex];
        var resolutionDemo = feature.GraphicsOptions == LabGraphicsOptions.Resolution;
        var controlsHeight = resolutionDemo
            ? Math.Clamp(available.Y * .55f, 160, 420)
            : Math.Clamp(available.Y * .38f, 135, 320);
        var controlsWidth = Math.Min(500, rightWidth);
        if (inWorld)
        {
            var style = DearImGui.GetStyle();
            var performanceHeight = FrameGraphHeight + 6 * DearImGui.GetTextLineHeightWithSpacing() +
                                    2 * (style.WindowPadding.Y + style.FramePadding.Y);
            if (controls.BenchmarkRun is { FrameTimes.Count: > 0 })
                performanceHeight += MarkerTrackHeight + style.ItemSpacing.Y;
            if (resolutionDemo)
                controlsHeight = Math.Min(controlsHeight, Math.Max(1, available.Y - performanceHeight - 12));
            else
            {
                var pacingRows = controls.FramePacingMode == FramePacingMode.Manual ? 2 : 1;
                performanceHeight += pacingRows * DearImGui.GetFrameHeightWithSpacing() + style.ItemSpacing.Y + 1;
            }
            DearImGui.SetNextWindowPos(right + new Vector2(Math.Max(0, rightWidth - 385), 0), ImGuiCond.Always);
            DearImGui.SetNextWindowSize(new Vector2(Math.Min(rightWidth, 385), performanceHeight), ImGuiCond.Always);
            DearImGui.Begin(title + "##performance", flags);
            DrawPerformance(framesPerSecond, stats, controls.BenchmarkRun);
            if (!resolutionDemo)
            {
                DearImGui.Separator();
                ImGuiGraphicsPanel.DrawFramePacingAndLimit(controls);
            }
            DearImGui.End();
        }

        DearImGui.SetNextWindowPos(right + new Vector2(rightWidth - controlsWidth, Math.Max(0, available.Y - controlsHeight)), ImGuiCond.Always);
        DearImGui.SetNextWindowSize(new Vector2(controlsWidth, controlsHeight), ImGuiCond.Always);
        DearImGui.Begin(title + "##scene-controls", resolutionDemo ? flags & ~ImGuiWindowFlags.NoScrollbar : flags);
        var isDemo = _featureIndex < LabFeature.TechLab.Count;
        DearImGui.SeparatorText(feature.Name);
        DearImGui.SetNextItemWidth(Math.Min(280, Math.Max(1, controlsWidth - 80)));
        DearImGui.BeginDisabled(isDemo && !canSwitch);
        if (feature.Scenes.Length > 0 && DearImGui.BeginCombo("Scene", feature.Scenes[_sceneIndices[_featureIndex]]))
        {
            for (var index = 0; index < feature.Scenes.Length; index++)
                if (DearImGui.Selectable(feature.Scenes[index], index == _sceneIndices[_featureIndex]))
                    SelectScene(index, controls);
            DearImGui.EndCombo();
        }
        DearImGui.EndDisabled();

        var scene = feature.PlayableScenes?[_sceneIndices[_featureIndex]];
        var run = controls.BenchmarkRun;
        if (scene?.Benchmark?.Kind == LabBenchmarkKind.ParticleQuality)
            ImGuiGraphicsPanel.EnumCombo("Next run preset", controls.BenchmarkParticleQuality,
                value => controls.BenchmarkParticleQuality = value, value => value.ToString());
        if (scene?.Benchmark?.Kind == LabBenchmarkKind.WorldStreaming)
        {
            DearImGui.BeginDisabled(run is { IsFinished: false });
            ImGuiGraphicsPanel.EnumCombo("Loaded sectors", controls.SectorLoadMode,
                value => controls.RequestedSectorLoadMode = value, value => $"{(int)value} sectors");
            DearImGui.EndDisabled();
        }

        if (scene is not null && (!isDemo || controls.ActiveLabScene == scene))
        {
            var matchingScene = controls.ActiveLabScene == scene;
            DearImGui.BeginDisabled(!canSwitch);
            var button = scene.Benchmark is null
                ? "Restart scene"
                : matchingScene ? "Rerun in fresh scene" : "Start";
            if (DearImGui.Button(button))
                controls.RequestedLabScene = scene;
            DearImGui.EndDisabled();
        }

        if (controls.ActiveLabScene is { } active)
        {
            DearImGui.TextUnformatted($"Active scene: {active.Name}");
            if (run is not null)
            {
                DearImGui.TextUnformatted(run.Status);
                if (!run.IsFinished && DearImGui.Button("Stop"))
                    controls.RequestedBenchmarkStop = true;
            }
            if (active.Benchmark is null && active.ActionName is { } action && feature.PlayableScenes?.Contains(active) == true)
            {
                DearImGui.BeginDisabled(controls.LabBackgroundLoad is not null);
                if (DearImGui.Button(action))
                    controls.RequestedLabAction = true;
                DearImGui.EndDisabled();
            }
        }
        if (controls.LabBackgroundLoad is { } loading)
            DearImGui.TextWrapped(loading);
        if (controls.LabLoadError is { } error)
            DearImGui.TextWrapped(error);

        DrawGraphicsOptions(feature.GraphicsOptions, controls, graphics);
        DearImGui.End();
        return true;
    }
    private void SelectFeature(int index, DebugUiControlState controls)
    {
        _featureIndex = index;
        SelectScene(_sceneIndices[index], controls);
    }

    private void SelectScene(int index, DebugUiControlState controls)
    {
        _sceneIndices[_featureIndex] = index;
        if (_featureIndex < LabFeature.TechLab.Count &&
            features[_featureIndex].PlayableScenes?[index] is { } demo && controls.ActiveLabScene != demo)
            controls.RequestedLabScene = demo;
    }

    private void SelectActiveScene(LabScene? active)
    {
        if (active == _lastActiveScene)
            return;
        _lastActiveScene = active;
        if (active is null)
            return;

        for (var index = 0; index < features.Count; index++)
        {
            if (features[index].PlayableScenes is not { } scenes)
                continue;
            var sceneIndex = Array.IndexOf(scenes, active);
            if (sceneIndex < 0)
                continue;
            _featureIndex = index;
            _sceneIndices[index] = sceneIndex;
            return;
        }
    }

    private static void DrawGraphicsOptions(
        LabGraphicsOptions options,
        DebugUiControlState controls,
        Dx12DeviceContext graphics)
    {
        switch (options)
        {
            case LabGraphicsOptions.Hdr:
                ImGuiGraphicsPanel.Checkbox("HDR output", controls.HdrEnabled,
                    value => controls.RequestedHdrEnabled = value);
                if (controls.HdrEnabled && DearImGui.CollapsingHeader("HDR brightness & color"))
                    ImGuiHdrSettingsPanel.Draw(graphics);
                break;
            case LabGraphicsOptions.Resolution:
                if (controls.ActiveLabScene?.ResolutionCircleCenter is not null)
                {
                    DearImGui.BeginDisabled(controls.LabBackgroundLoad is not null);
                    if (DearImGui.Button(controls.LabResolutionTourPlaying ? "Pause tour" : "Play tour"))
                        controls.RequestedLabResolutionTourPlaying = !controls.LabResolutionTourPlaying;
                    DearImGui.EndDisabled();
                    DearImGui.SameLine();
                    DearImGui.TextDisabled($"Zoom {controls.LabResolutionZoom:0.00}x");
                    const string speedLabel = "Tour speed";
                    var speed = controls.LabResolutionTourSpeed;
                    ImGuiGraphicsPanel.SetLabeledControlWidth(speedLabel);
                    if (DearImGui.SliderFloat(speedLabel, ref speed, LabResolutionTour.MinimumSpeed,
                            LabResolutionTour.MaximumSpeed, "%.1f tiles/s"))
                        controls.RequestedLabResolutionTourSpeed = speed;
                    if (DearImGui.IsItemDeactivatedAfterEdit())
                        EngineLog.WriteLine($"Debug input: Dynamic Resolution tour speed set to {speed:0.0} tiles/s");
                }
                DearImGui.Text($"Render {graphics.RenderWidth}x{graphics.RenderHeight} / Output {graphics.OutputWidth}x{graphics.OutputHeight}");
                ImGuiGraphicsPanel.DrawFramePacingAndLimit(controls);
                DearImGui.Separator();
                ImGuiResolutionSettingsPanel.Draw(controls);
                break;
            case LabGraphicsOptions.ResistanceGlow:
                ImGuiGraphicsPanel.EnumCombo("Glow effect", controls.ResistanceGlow,
                    value => controls.RequestedResistanceGlow = value,
                    mode => mode switch
                    {
                        ResistanceGlowMode.ClassicSacred => "Classic Sacred",
                        ResistanceGlowMode.EnergyAura => "Energy Aura",
                        _ => "Disabled"
                    });
                break;
        }
    }

    private void DrawPerformance(double framesPerSecond, Dx12DebugOverlayStats stats, LabBenchmarkRun? run)
    {
        var cadence = FrameProfiler.Cadence;
        DearImGui.Text($"App frame rate {framesPerSecond:0.0} FPS");
        DearImGui.Text($"Frame time    {cadence.AverageMilliseconds:0.00} ms avg");
        if (DearImGui.IsItemHovered())
            DearImGui.SetTooltip($"Last frame: {cadence.Latest.Milliseconds:0.00} ms");
        DearImGui.Text($"Active frame  {stats.FrameTimeMilliseconds:0.00} ms");
        DearImGui.Text($"Pacing        {stats.FramePacingStatus}");

        if (run is null || run.FrameTimes.Count == 0)
        {
            ImGuiFrameTimeGraph.DrawRangeControl();
            ImGuiFrameTimeGraph.DrawLive("##labFrameTime", FrameGraphHeight);
            return;
        }

        CopyBenchmarkPlot(run);
        var count = Math.Min(_plottedSampleCount, _frameSamples.Length);
        ImGuiFrameTimeGraph.Draw("##labFrameTime", _frameSamples.AsSpan(0, count), FrameGraphHeight, connectGaps: true);
        var start = run.FrameTimes[0].Timestamp;
        var end = run.FrameTimes[_plottedSampleCount - 1].Timestamp;
        DrawMarkers(run, start, end);
        ImGuiFrameTimeGraph.DrawAxis("0 s", $"{Stopwatch.GetElapsedTime(start, end).TotalSeconds:0.0} s");
        if (run.Markers.LastOrDefault() is { Label: not null } recent)
            DearImGui.TextUnformatted(recent.Label);
    }

    private void CopyBenchmarkPlot(LabBenchmarkRun run)
    {
        var samples = run.FrameTimes;
        if (ReferenceEquals(_plottedRun, run) && (_plottedSampleCount == samples.Count ||
            Stopwatch.GetElapsedTime(_plotUpdatedAt).TotalMilliseconds < 100))
            return;

        _plottedRun = run;
        _plotUpdatedAt = Stopwatch.GetTimestamp();
        _plottedSampleCount = samples.Count;
        Array.Clear(_frameSamples);
        var start = samples[0].Timestamp;
        var duration = Math.Max(1, samples[^1].Timestamp - start);
        var count = Math.Min(samples.Count, _frameSamples.Length);
        for (var index = 0; index < samples.Count; index++)
        {
            var sample = samples[index];
            var bucket = Math.Min(count - 1, (int)((sample.Timestamp - start) * (double)count / duration));
            _frameSamples[bucket] = Math.Max(_frameSamples[bucket], sample.Milliseconds);
        }
    }

    private static void DrawMarkers(LabBenchmarkRun run, long start, long end)
    {
        DearImGui.InvisibleButton("##benchmarkMarkers",
            new Vector2(Math.Max(1, DearImGui.GetContentRegionAvail().X), MarkerTrackHeight));
        var left = DearImGui.GetItemRectMin();
        var right = DearImGui.GetItemRectMax();
        var draw = DearImGui.GetWindowDrawList();
        draw.AddRectFilled(left, right, DearImGui.GetColorU32(ImGuiCol.FrameBg));
        var mouse = DearImGui.GetMousePos();
        var hovered = DearImGui.IsItemHovered();
        LabFrameMarker? closest = null;
        var hitDistance = 5.0f;
        draw.PushClipRect(left, right, true);
        foreach (var marker in run.Markers)
        {
            var frame = run.FrameFor(marker);
            if (frame is not { } sample || sample.Timestamp > end)
                continue;

            var x = left.X + (right.X - left.X) * (sample.Timestamp - start) / Math.Max(1, end - start);
            draw.AddLine(new(x, left.Y), new(x, right.Y), 0xFF5ABFFF, 1.5f);
            var distance = Math.Abs(x - mouse.X);
            if (!hovered || distance >= hitDistance)
                continue;
            hitDistance = distance;
            closest = marker;
        }
        draw.PopClipRect();
        if (closest is { } selected && run.FrameFor(selected) is { } selectedFrame && DearImGui.BeginTooltip())
        {
            DearImGui.TextUnformatted($"{Stopwatch.GetElapsedTime(start, selectedFrame.Timestamp).TotalSeconds:0.00} s  {selectedFrame.Milliseconds:0.00} ms");
            foreach (var marker in run.Markers)
                if (marker.Sample == selected.Sample)
                    DearImGui.TextUnformatted(marker.Label);
            DearImGui.EndTooltip();
        }
    }
}

internal enum LabGraphicsOptions
{
    None,
    Hdr,
    Resolution,
    ResistanceGlow
}

internal sealed record LabFeature(
    string Name,
    string[] Scenes,
    LabGraphicsOptions GraphicsOptions = LabGraphicsOptions.None,
    LabScene[]? PlayableScenes = null)
{
    public LabFeature(string name, LabScene[] scenes, LabGraphicsOptions graphicsOptions)
        : this(name, Array.ConvertAll(scenes, scene => scene.Name), graphicsOptions, scenes)
    {
    }

    public static IReadOnlyList<LabFeature> TechLab { get; } =
    [
        new("HDR", LabScene.HdrScenes, LabGraphicsOptions.Hdr),
        new("HDR World Scenes", LabScene.HdrWorldScenes, LabGraphicsOptions.Hdr),
        new("Dynamic resolution", LabScene.ResolutionScenes, LabGraphicsOptions.Resolution),
        new("Resistance glow", LabScene.ResistanceScenes, LabGraphicsOptions.ResistanceGlow)
    ];

    public static IReadOnlyList<LabFeature> Benchmarks { get; } =
    [
        new("Particle quality presets", LabScene.ParticleBenchmarks, LabGraphicsOptions.None),
        new("Crowded towns", LabScene.CrowdBenchmarks, LabGraphicsOptions.None),
        new("World streaming", LabScene.StreamingBenchmarks, LabGraphicsOptions.None),
        new("Equipment swapping", LabScene.EquipmentBenchmarks, LabGraphicsOptions.None),
        new("Teleportation", LabScene.TeleportBenchmarks, LabGraphicsOptions.None)
    ];
}

