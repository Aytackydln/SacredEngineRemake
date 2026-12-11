using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Core;
using Sacred.Engine.Diagnostics;
using Sacred.Engine.Graphics;
using Sacred.Engine.Latency;
using Sacred.Engine.Platform;
using Sacred.Engine.Scene;
using Sacred.Network.Admission;

namespace Sacred.Engine;

/// <summary>Owns the frame loop and coordinates latency, simulation, and rendering.</summary>
public sealed class SacredGame : IDisposable
{
    private readonly Win32Window _window;
    private readonly LowLatencySystem _latency;
    private readonly Dx12Renderer _renderer;
    private readonly SceneManager _scenes = new();
    private readonly FramePacingController _framePacing;
    private readonly SacredGameRuntime _runtime;
    private double _lastCompletedFrameTimeMilliseconds;
    private bool _disposed;

    public SacredGame(SacredGameDirectories gameDirectories, SacredGameSaveState? saveState = null)
    {
        ArgumentNullException.ThrowIfNull(gameDirectories);
        var initialSaveState = SacredGameRuntime.NormalizeSaveState(saveState ?? new SacredGameSaveState());
        var gameDirectory = SacredGameRuntime.ResolveGameDirectory(gameDirectories);

        _latency = LowLatencySystem.CreateDefault();
        _window = new Win32Window(
            "Sacred Remake",
            initialSaveState.WindowedWidth,
            initialSaveState.WindowedHeight, initialSaveState.RequestWindowFocus, initialSaveState.BorderlessFullscreen, initialSaveState.WindowedX, initialSaveState.WindowedY, initialSaveState.WindowedMaximized);
        _renderer = new Dx12Renderer(
            _window,
            gameDirectory,
            _latency,
            initialSaveState.HdrEnabled,
            initialSaveState.HdrBrightness,
            initialSaveState.RenderResolutionPercentage,
            initialSaveState.RenderScalingMode,
            initialSaveState.AutoRenderResolution,
            initialSaveState.AutoRenderResolutionMinimumPercentage,
            initialSaveState.AutoRenderResolutionMaximumPercentage,
            initialSaveState.AutoRenderResolutionStepSnapping,
            initialSaveState.AutoRenderResolutionStepPercentage);
        _renderer.ResistanceGlow = initialSaveState.ResistanceGlow;
        _renderer.StaticCutoutsEnabled = initialSaveState.StaticCutoutsEnabled;
        _renderer.StaticCutoutBudgetMiB = initialSaveState.StaticCutoutBudgetMiB;
        _framePacing = new FramePacingController(
            _renderer,
            _latency,
            _window.DisplayRefreshRateHz,
            initialSaveState.FramePacingMode,
            initialSaveState.ManualFrameRate,
            initialSaveState.LowLatencyMode);
        _runtime = new SacredGameRuntime(
            gameDirectories,
            initialSaveState,
            gameDirectory,
            _window,
            _latency,
            _renderer,
            _framePacing,
            _scenes);
    }

    public Task Run(CancellationToken cancellationToken = default) =>
        Win32AsyncPump.RunAsync(() => RunCoreAsync(cancellationToken), _window.ProcessMessages);

    public SacredGameSaveState CaptureSaveState() => _runtime.CaptureSaveState();

    /// <summary>Queues a Gold gameplay TinCat connection; status is logged on the game thread.</summary>
    public void RequestServerConnection(string endpoint) => _runtime.RequestServerConnection(endpoint);
    public void RequestServerJoin(string endpoint, int selection) => _runtime.RequestServerJoin(endpoint,selection);
    public void RequestServerJoin(string endpoint, int selection, GoldConnectionMode mode) =>
        _runtime.RequestServerJoin(endpoint, selection, mode);

    /// <summary>Queues a campaign switch for the game thread. Available after world loading completes.
    /// The loading screen rebuilds scene state; completion and rejection are logged to the console.</summary>
    public void RequestCampaignChange(string campaignScriptsDirectory) =>
        _runtime.RequestCampaignChange(campaignScriptsDirectory);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        // GPU caches can reference scene-owned assets, so retire them before disposing scenes.
        _renderer.Dispose();
        _framePacing.Dispose();
        _runtime.Dispose();
        _latency.Dispose();
        _window.Dispose();
    }

    private async Task RunCoreAsync(CancellationToken cancellationToken)
    {
        var frameId = 0UL;
        var cadence = FrameProfiler.Cadence;
        cadence.Reset();
        FrameProfiler.Reset();
        while (!cancellationToken.IsCancellationRequested)
        {
            var waitStart = _renderer.FrameTiming.Enabled ? Stopwatch.GetTimestamp() : 0;
            WaitForFrameStart(frameId, cancellationToken);
            var frameStartTimestamp = Stopwatch.GetTimestamp();
            var messagesStart = FrameProfiler.Begin();
            var keepRunning = _window.ProcessMessages();
            FrameProfiler.End(FrameStage.WindowMessages, messagesStart);
            if (!keepRunning)
                break;

            await Update(frameId, frameStartTimestamp, cancellationToken);
            _lastCompletedFrameTimeMilliseconds =
                Stopwatch.GetElapsedTime(frameStartTimestamp).TotalMilliseconds;
            FrameProfiler.AddMilliseconds(FrameStage.Active, _lastCompletedFrameTimeMilliseconds);
            var hasInterval = cadence.Record(_renderer.LastPresentTimestamp, _lastCompletedFrameTimeMilliseconds);
            FrameProfiler.EndFrame(hasInterval ? cadence.Latest.Milliseconds : 0);
            if (hasInterval && waitStart != 0 && _renderer.FrameTiming.Enabled)
                _renderer.FrameTiming.Record(
                    (frameStartTimestamp - waitStart) * 1000.0 / Stopwatch.Frequency,
                    Math.Max(0, _lastCompletedFrameTimeMilliseconds - _renderer.LastPresentMilliseconds),
                    _renderer.LastPresentMilliseconds,
                    $"{_scenes.ActiveSceneId}, HDR {_renderer.IsHdrEnabled}, {_renderer.RenderWidth}x{_renderer.RenderHeight}, {_framePacing.Status}, {_latency.ActiveBackendName} {_latency.Mode}",
                    _renderer.LastStreamingDispatchMilliseconds,
                    _framePacing.LastCpuWaitMilliseconds, _framePacing.LastLatencyWaitMilliseconds,
                    _renderer.LastSlotWaitMilliseconds, _renderer.LastFenceWaitMilliseconds);
            frameId++;
        }
    }

    private async ValueTask Update(ulong frameId, long frameStartTimestamp, CancellationToken cancellationToken)
    {
        var deltaSeconds = _framePacing.Tick();
        _renderer.BeginFrameTime(frameId, frameStartTimestamp, deltaSeconds);
        var imguiStart = FrameProfiler.Begin();
        _renderer.BeginDebugUiFrame(deltaSeconds, _lastCompletedFrameTimeMilliseconds);
        FrameProfiler.End(FrameStage.DebugUiBegin, imguiStart);
        _latency.Mark(LatencyMarker.SimulationStart, frameId);
        if (_window.Input.HasPendingLeftClick)
            _latency.Mark(LatencyMarker.LeftMouseButtonClick, frameId);

        var updateStart = FrameProfiler.Begin();
        _runtime.Update(deltaSeconds);
        FrameProfiler.End(FrameStage.RuntimeUpdate, updateStart);
        _latency.Mark(LatencyMarker.SimulationEnd, frameId);

        var renderStart = FrameProfiler.Begin();
        await _scenes.ActiveScene.RenderAsync(new SceneRenderContext(
            _renderer,
            _framePacing.VerticalSyncEnabled,
            _framePacing.Status,
            frameId,
            cancellationToken));
        FrameProfiler.End(FrameStage.Render, renderStart);
    }

    private void WaitForFrameStart(ulong frameId, CancellationToken cancellationToken)
    {
        // Complete driver and CPU pacing before consuming the DXGI presentation slot.
        _framePacing.BeginLatencyFrame(frameId);
        _framePacing.WaitForFrameStart(cancellationToken);
    }
}
