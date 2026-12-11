using System;
using System.IO;
using System.Numerics;
using Sacred.Core;
using Sacred.Engine.Assets;
using Sacred.Engine.Cheats;
using Sacred.Engine.Graphics;
using Sacred.Engine.Graphics.ImGui;
using Sacred.Engine.Graphics.Skinning;
using Sacred.Engine.Latency;
using Sacred.Engine.Platform;
using Sacred.Engine.Rendering;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.Granny.Abstractions;
using Sacred.Particles;
using Sacred.World;

namespace Sacred.Engine;

/// <summary>Owns scene construction, engine-wide input, cheats, and persistent runtime state.</summary>
internal sealed partial class SacredGameRuntime : IDisposable
{
    private readonly Win32Window _window;
    private readonly LowLatencySystem _latency;
    private readonly Dx12Renderer _renderer;
    private readonly FramePacingController _framePacing;
    private readonly SceneManager _scenes;
    private GameResourceLoader _resourceLoader;
    private readonly GamepadInputSource _gamepad = new();
    private readonly EngineInputController _engineInput;
    private readonly CheatsController _cheats;
    private readonly string _gameDirectory;
    private readonly SacredGameSaveState _initialSaveState;
    private readonly DebugUiControlState _debugUiControls;

    private readonly WorldMapControls _worldMapControls = new();
    private InGameScene? _inGameScene;
    private PendingInspection? _pendingInspection;
    private GrnBackendKind _grannyBackend;
    private bool _disposed;

    public SacredGameRuntime(
        SacredGameDirectories gameDirectories,
        SacredGameSaveState initialSaveState,
        string gameDirectory,
        Win32Window window,
        LowLatencySystem latency,
        Dx12Renderer renderer,
        FramePacingController framePacing,
        SceneManager scenes)
    {
        _initialSaveState = initialSaveState;
        _sectorLoadMode = initialSaveState.SectorLoadMode;
        _waitForSectorGpuUploads = initialSaveState.WaitForSectorGpuUploads;
        window.FocusRequestsEnabled = initialSaveState.RequestWindowFocus;
        _grannyBackend = initialSaveState.GrannyBackend;
        _gameDirectory = gameDirectory;
        _window = window;
        _latency = latency;
        _renderer = renderer;
        _debugUiControls = renderer.DebugUiControls;
        _framePacing = framePacing;
        _scenes = scenes;
        InitializeCampaignSelection(gameDirectories, initialSaveState);
        _resourceLoader = new GameResourceLoader(gameDirectories, _grannyBackend)
        {
            CampaignScriptsDirectory = _campaignSelection
        };
        _engineInput = new EngineInputController(
            window.Input,
            renderer,
            latency,
            framePacing.CycleMode,
            window.ToggleBorderlessFullscreen);
        _cheats = new CheatsController(Console.In);

        SynchronizeDebugUiControls();

        RegisterScenes();
        scenes.SceneChanged += () =>
        {
        };
        scenes.Start(GameSceneId.InitialLoading);
        window.RequestFocus();
    }

    public void Update(float deltaSeconds)
    {
        ApplyCampaignRequests();
        ApplyDebugUiRequests();
        _gamepad.Poll(_window.Input);
        UpdateCheatTerminal();
        _cheats.Update(ExecuteCheat);
        var networkStart = FrameProfiler.Begin();
        _gameServer.Update();
        _gameServerFiles.Update();
        _serverJoin?.AdvanceGameplay(deltaSeconds);
        UpdateServerJoin();
        _gameServer.AdvanceGameplay(deltaSeconds);
        FrameProfiler.End(FrameStage.ServerNetwork, networkStart);
        _serverWalk?.Update(deltaSeconds);
        if (_inGameScene is { } networkScene) networkScene.NetworkConsoleWalkActive = _serverWalk is { IsComplete: false };
        if (_window.Input.ConsumePressed(VirtualKey.F12))
            CaptureScreenshot(null);
        if (!_debugUiControls.Terminal.IsOpen)
            _engineInput.Update();
        ApplyLabSceneRequest();
        ApplyMainMenuRequests();
        UpdateLabBackgroundLoad(deltaSeconds);
        var sceneStart = FrameProfiler.Begin();
        _scenes.Update(deltaSeconds);
        CompleteLabSceneExit();
        UpdateBenchmark(deltaSeconds);
        FrameProfiler.End(FrameStage.SceneUpdate, sceneStart);
        UpdateGameServerDebugUi();
        ApplyWorldMapRequest();
        SynchronizeDebugUiControls();
        UpdatePendingInspection();
    }

    private void ApplyDebugUiRequests()
    {
        ApplyGameServerDebugRequests();
        ApplySectorStreamingRequests();
        RendererDebugUi.ApplyGraphicsRequests(_debugUiControls, _renderer, _inGameScene);
        FrameTimingDebugUi.ApplyRequests(_debugUiControls, _framePacing);
        PlayerDebugUi.ApplyLightingRequest(_debugUiControls, _inGameScene);
        WindowDebugUi.ApplyRequests(_debugUiControls, _window);
        PlayerDebugUi.ApplyParticleQualityRequest(_debugUiControls, _inGameScene);
        RendererDebugUi.ApplyResolutionRequests(_debugUiControls, _renderer);
        PlayerDebugUi.ApplyPlayerRequests(_debugUiControls, _inGameScene);

        if (_debugUiControls.ScreenshotRequested)
        {
            _debugUiControls.ScreenshotRequested = false;
            CaptureScreenshot(null);
        }
    }

    private void SynchronizeDebugUiControls()
    {
        _debugUiControls.CanLaunchLabScene = !_gameServer.IsConnected && _serverJoin is not { IsFinished: false } &&
            !_campaignReloadPending;
        _debugUiControls.LabResolutionTourPlaying = _inGameScene?.LabResolutionTourPlaying == true;
        _debugUiControls.LabResolutionTourSpeed = _labResolutionTourSpeed;
        _debugUiControls.LabResolutionZoom = _inGameScene?.LabResolutionZoom ?? 1;
        SynchronizeCampaignControls();
        _debugUiControls.SectorLoadMode = _sectorLoadMode;
        _debugUiControls.WaitForSectorGpuUploads = _waitForSectorGpuUploads;
        RendererDebugUi.Synchronize(_debugUiControls, _renderer);
        FrameTimingDebugUi.Synchronize(_debugUiControls, _framePacing, _latency);
        WindowDebugUi.Synchronize(_debugUiControls, _window);
        PlayerDebugUi.Synchronize(_debugUiControls, _inGameScene, _initialSaveState);
    }

    public SacredGameSaveState CaptureSaveState()
    {
        var windowedBounds = _window.CaptureWindowedBounds();
        var savedCampaign = _campaignBeforeLab ?? _campaignLoadState;
        var liveCampaign = _campaignBeforeLab is null ? _inGameScene : null;
        return new SacredGameSaveState
        {
            BorderlessFullscreen = _window.IsBorderlessFullscreen,
            WindowedWidth = windowedBounds.Width,
            WindowedHeight = windowedBounds.Height,
            WindowedX = windowedBounds.X,
            WindowedY = windowedBounds.Y,
            WindowedMaximized = windowedBounds.Maximized,
            HdrEnabled = _renderer.IsHdrEnabled,
            HdrBrightness = _renderer.HdrBrightnessSettings,
            FramePacingMode = _framePacing.Mode,
            ManualFrameRate = _framePacing.ManualFrameRate,
            LowLatencyMode = _latency.Mode,
            RenderResolutionPercentage = (int)MathF.Round(_renderer.RenderResolutionPercentage * 100),
            AutoRenderResolution = _renderer.AutoRenderResolution,
            AutoRenderResolutionMinimumPercentage = _renderer.AutoRenderResolutionMinimumPercentage,
            AutoRenderResolutionMaximumPercentage = _renderer.AutoRenderResolutionMaximumPercentage,
            AutoRenderResolutionStepSnapping = _renderer.AutoRenderResolutionStepSnapping,
            AutoRenderResolutionStepPercentage = _renderer.AutoRenderResolutionStepPercentage,
            RenderScalingMode = _renderer.RenderScalingMode,
            ResistanceGlow = _renderer.ResistanceGlow,
            GrannyBackend = _grannyBackend,
            SectorLoadMode = _sectorLoadMode,
            WaitForSectorGpuUploads = _waitForSectorGpuUploads,
            StaticCutoutsEnabled = _renderer.StaticCutoutsEnabled,
            StaticCutoutBudgetMiB = _renderer.StaticCutoutBudgetMiB,
            WorldLightingMode = liveCampaign?.WorldLightingMode ?? savedCampaign.WorldLightingMode,
            StairsTilesVisible = liveCampaign?.StairsTilesVisible ?? savedCampaign.StairsTilesVisible,
            BlockedTilesVisible = liveCampaign?.BlockedTilesVisible ?? savedCampaign.BlockedTilesVisible,
            PlayerMovementSpeedMultiplier =
                liveCampaign?.PlayerMovementSpeedMultiplier ?? savedCampaign.PlayerMovementSpeedMultiplier,
            ParticleQuality = liveCampaign?.ParticleQuality ?? savedCampaign.ParticleQuality,
            ParticleSimulation = liveCampaign?.ParticleSimulation ?? savedCampaign.ParticleSimulation,
            SkinningMode = liveCampaign is not null && _renderer.WorldInitialized
                ? _renderer.SkinningMode : savedCampaign.SkinningMode,
            CharacterName = liveCampaign?.SelectedCharacterName ?? savedCampaign.CharacterName,
            CampaignScriptsDirectory = _campaignSelection,
            LastLocation = liveCampaign?.OfflineSavePosition ?? savedCampaign.LastLocation
        };
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _gamepad.Dispose();
        _startupProbeCancellation?.Cancel();
        _serverJoin?.Cancel();
        _serverDiscovery.Dispose();
        _gameServer.Dispose();
        _cheats.Dispose();
        _scenes.Dispose();
        _labBackgroundLoads?.WaitForActiveStep();
        _resourceLoader.Dispose();
    }

    public static string ResolveGameDirectory(SacredGameDirectories gameDirectories)
    {
        var pakDirectory = Path.GetDirectoryName(gameDirectories.TexturesPakPath);
        return Path.GetDirectoryName(pakDirectory) ?? ".";
    }

    public static SacredGameSaveState NormalizeSaveState(SacredGameSaveState state)
    {
        Vector2? location = state.LastLocation is { } savedLocation &&
                            float.IsFinite(savedLocation.X) &&
                            float.IsFinite(savedLocation.Y)
            ? savedLocation
            : null;

        return state with
        {
            WindowedWidth = NormalizeWindowDimension(state.WindowedWidth, 1600),
            WindowedHeight = NormalizeWindowDimension(state.WindowedHeight, 900),
            PlayerMovementSpeedMultiplier = NormalizePlayerMovementSpeedMultiplier(state.PlayerMovementSpeedMultiplier),
            ParticleQuality = Enum.IsDefined(state.ParticleQuality)
                ? state.ParticleQuality
                : SacredParticleQuality.High,
            ParticleSimulation = Enum.IsDefined(state.ParticleSimulation)
                ? state.ParticleSimulation : ParticleSimulationMode.Auto,
            SkinningMode = Enum.IsDefined(state.SkinningMode) ? state.SkinningMode : SkinningMode.Auto,
            SectorLoadMode = Enum.IsDefined(state.SectorLoadMode) ? state.SectorLoadMode : SectorLoadMode.Four,
            HdrBrightness = (state.HdrBrightness ?? HdrBrightnessSettings.Default).Normalized(),
            FramePacingMode = Enum.IsDefined(state.FramePacingMode)
                ? state.FramePacingMode
                : FramePacingMode.VariableRefreshRate,
            ManualFrameRate = Math.Clamp(
                state.ManualFrameRate,
                FramePacingController.MinimumManualFrameRate,
                FramePacingController.MaximumManualFrameRate),
            LowLatencyMode = Enum.IsDefined(state.LowLatencyMode)
                ? state.LowLatencyMode
                : LowLatencyMode.On,
            RenderResolutionPercentage = Math.Clamp(
                state.RenderResolutionPercentage,
                TileResolutionScaling.MinimumPercentage,
                TileResolutionScaling.MaximumPercentage),
            AutoRenderResolution = state.AutoRenderResolution,
            AutoRenderResolutionMinimumPercentage = Math.Clamp(
                Math.Min(
                    state.AutoRenderResolutionMinimumPercentage,
                    state.AutoRenderResolutionMaximumPercentage),
                TileResolutionScaling.MinimumPercentage,
                TileResolutionScaling.MaximumPercentage),
            AutoRenderResolutionMaximumPercentage = Math.Clamp(
                Math.Max(
                    state.AutoRenderResolutionMinimumPercentage,
                    state.AutoRenderResolutionMaximumPercentage),
                TileResolutionScaling.MinimumPercentage,
                TileResolutionScaling.MaximumPercentage),
            AutoRenderResolutionStepSnapping = state.AutoRenderResolutionStepSnapping,
            AutoRenderResolutionStepPercentage = Math.Clamp(
                state.AutoRenderResolutionStepPercentage,
                TileResolutionScaling.MinimumStepPercentage,
                TileResolutionScaling.MaximumStepPercentage),
            ResistanceGlow = Enum.IsDefined(state.ResistanceGlow) ? state.ResistanceGlow : ResistanceGlowMode.ClassicSacred,
            RenderScalingMode = Enum.IsDefined(state.RenderScalingMode)
                ? state.RenderScalingMode
                : RenderScalingMode.Bilinear,
            GrannyBackend = Enum.IsDefined(state.GrannyBackend)
                ? state.GrannyBackend
                : GrnBackendKind.ManagedParser,
            WorldLightingMode = Enum.IsDefined(state.WorldLightingMode)
                ? state.WorldLightingMode
                : WorldLightingMode.TimedDayNightCycle,
            CharacterName = TestCharacters.GetDisplayName(TestCharacters.ResolveEntryId(state.CharacterName)),
            LastLocation = location
        };
    }

    private void RegisterScenes()
    {
        _scenes.Register(
            GameSceneId.InitialLoading,
            () => new InitialLoadingScene(
                _resourceLoader,
                _gameDirectory,
                () => _scenes.RequestSwitch(_gameServer.IsConnected || _serverJoin is { IsFinished: false }
                    ? GameSceneId.GameLoading : GameSceneId.MainMenu)),
            preserveInMemory: false);
        _scenes.Register(
            GameSceneId.GameLoading,
            CreateGameLoadingScene,
            preserveInMemory: false);
        _scenes.Register(
            GameSceneId.MainMenu,
            () => new MainMenuScene(_gameDirectory) { Window = _window, Gamepad = _gamepad, Controls = _debugUiControls },
            preserveInMemory: true);
        _scenes.Register(
            GameSceneId.CharacterViewer,
            () => new PlaceholderScene(
                GameSceneId.CharacterViewer,
                "CHARACTER VIEWER",
                "CHARACTER VIEWER WILL BE ADDED LATER",
                _gameDirectory),
            preserveInMemory: true);
        _scenes.Register(
            GameSceneId.SaveSelector,
            () => new PlaceholderScene(
                GameSceneId.SaveSelector,
                "SAVE SELECTOR",
                "SAVE SELECTOR WILL BE ADDED LATER",
                _gameDirectory),
            preserveInMemory: true);
        _scenes.Register(
            GameSceneId.WorldMap,
            () => new WorldMapScene(
                _window,
                _gamepad,
                _scenes.RequestSwitch,
                destination => RuntimeScene.Teleport(destination),
                (textureName, cancellationToken) => RuntimeScene.LoadTextureAsync(textureName, cancellationToken),
                () => RuntimeScene.PlayerWorldPosition,
                () => RuntimeScene.GetMapAnnotations(_gameDirectory),
                _worldMapControls,
                _gameDirectory),
            preserveInMemory: true);
    }

    private InGameScene InitializeRuntime()
    {
        var resources = _resourceLoader.TransferToRuntime();
        try
        {
            if (_inGameScene is not null)
                _renderer.ResetWorld();
            _renderer.InitializeWorld(resources.Assets, resources.WorldArchive);
            _renderer.SetSkinningMode(_campaignLoadState.SkinningMode);
            var scene = new InGameScene(
                resources,
                _renderer,
                _window,
                _gamepad,
                _scenes.RequestSwitch,
                () =>
                {
                },
                _campaignLoadState with
                {
                    SectorLoadMode = _sectorLoadMode,
                    WaitForSectorGpuUploads = _debugUiControls.ActiveLabScene is not null || _waitForSectorGpuUploads
                });
            scene.LabResolutionTourSpeed = _labResolutionTourSpeed;
            scene.GetMapAnnotations(_gameDirectory);
            if (_debugUiControls.ActiveLabScene is { } lab)
                scene.PrepareLabScene(lab);
            if (_scenes.ActiveSceneId == GameSceneId.InGame)
                _scenes.ReplaceActiveInstance(scene);
            else
                _scenes.ReplaceInactiveInstance(scene);
            _inGameScene = scene;
            _hasLoadedWorld = true;
            _campaignReloadPending = false;
            return scene;
        }
        catch
        {
            resources.WorldArchive.Dispose();
            resources.Assets.Dispose();
            throw;
        }
    }

    private InGameScene RuntimeScene =>
        _inGameScene ?? throw new InvalidOperationException("The in-game scene has not been initialized.");

    private void ExecuteCheat(CheatCommand command)
    {
        switch (command)
        {
            case HelpCheatCommand:
                EngineLog.WriteLine("Tech Lab and Benchmarks: set lab <scene|action|stop|exit>; set lab tour <play|pause|status|speed 0.5-3.0>; set lab quality <low|medium|high>. Scene commands are listed in docs/tech-lab-and-benchmarks.md.");
                EngineLog.WriteLine("Weather: set weather <live|clear|rain|fog|snow|storm|status>; set rain <0..1>; set fog <0..1>; set snow <0..1>; set lightning once; set earthquake <0..1>; set stomp <0..1>. Screenshot captures weather without focusing the window.");
                EngineLog.WriteLine("Lighting preview: set lighting-time <HH:mm[:ss]|live|status>; screenshot [label]. Uses the native dawn/dusk curve without changing network calendar state.");
                EngineLog.WriteLine("Multiplayer: set server <host:port>; set server status; set server disconnect. TinCat connection and Sacred gameplay admission are reported separately.");
                EngineLog.WriteLine("Visible LAN: set server-join <host:port> <saved selection> [lan|low]; set server-bandwidth <lan|low|status>; set server-join status; set server-character world-status. Owned walking: set server-walk [patrol] <x,y> <native control174> <tiles/sec>; set server-walk <status|stop>.");
                EngineLog.WriteLine("LAN compatibility: set server-files check; set server-files status. Reads the selected installation without blocking rendering.");
                EngineLog.WriteLine("Sector streaming: set sectors <4|9>; set sector-upload-wait <on|off>. Defaults: 4 sectors; upload waiting off.");
                EngineLog.WriteLine("Map: set map <ancaria|underworld|close|status>; set map-names <on|off>; set map-npcs <on|off>; set map-fit now.");
                EngineLog.WriteLine("Map UI: set map-ui <close|waypoint|status> invokes native control actions; set map-panel <on|off> shows the diagnostic panel.");
                EngineLog.WriteLine("Campaigns: set campaign list; set campaign status; set campaign <bin-directory-name|absolute-path> reloads the world using that script set (default NetScriptCamp).");
                EngineLog.WriteLine("Viewport cheats: set window-size <width>x<height> resizes without activation; set viewport show reports client/output/scene dimensions. Timing cheats: set animation-hz <1-1000> (default 60); set frame-log <on|off> reports frame pacing; set animation-log <on|off> reports CPU animation stages, upload bytes and completed GPU model/shadow timestamps every two seconds.");
                EngineLog.WriteLine("GPU preparation cheat: set skin-preparation <on|off> prepares resources independently of model skinning selection.");
                 EngineLog.WriteLine("Door diagnostics: set door-list show lists decoded loaded playback positions and clip availability.");
                 EngineLog.WriteLine("Network door receives: set server doors. Halo ordering: set halo-layering <on|off>; off restores the diagnostic overlay pass.");
                 EngineLog.WriteLine("Static cutouts: set static-cutouts <on|off|status|reset-stats>; set static-cutout-budget <0-4096 MiB>. Off by default. GPU timings: set frame-log on; set animation-log on.");
                EngineLog.WriteLine("World focus: F / gamepad A interacts; set focus <status|list|clear|interact|assist|stop|walk:x,y|cone:x,y|mouse:x,y|pointer:x,y>; set render-time <seconds|live> freezes/resumes shader animation for screenshots.");
                EngineLog.WriteLine("Pose processing: set gpu-pose <on|off> opts independent/world models into GPU sampling/hierarchy/palettes; set gpu-pose-status show reports remaining CPU consumers. Default off; visibility is fail-open until GPU bounds are implemented.");
                EngineLog.WriteLine("World particle emission: set world-gpu-emission <on|off> selects GPU birth/RNG/lifetime ownership for script/sector objects; set particle-stats show reports readiness and memory; set world-particle-step <0..0.1|off> controls fixed-step validation. Default off; switching off explicitly snapshots current state.");
                EngineLog.WriteLine("Model skinning: set skinning <auto|cpu|gpu|gpuonly> (default Auto); set gpu-skinning <on|off> aliases Gpu/Cpu. GpuOnly skips unavailable draws; set gpu-only <on|off> controls both skinning and particles. set skin-crowd <0..128> adds independent asset-driven poses; set skin-stats show reports resource bytes; set shader-reload now; set quit now.");
                EngineLog.WriteLine("Particle cheats: set player-panel <on|off>; set particle-panel <on|off|play|toggles>; set particle-list <all|filter>; set particle-target <self|x,y>; set particle-follow <on|off>; set particle-play <FX name>; set particle-enable <FX name>; set particle-disable <FX name>; set particle-model <on|off>; set particle-stop all; set particle-crowd <0..64> creates asset-driven stress previews.");
                EngineLog.WriteLine("Cheats: teleport <x> <y>; noclip [on|off]; screenshot [label]; inspect <x> <y> [label]; traceelevation <bellevue-a|bellevue-b|shaddar>; set overlays <on|off>; set debug-panel <on|off>; set graphics-panel <on|off>; set lighting <day|night|cycle|black>; set stairs <on|off>; set blocked <on|off>; set tessellation <on|off>; set particles <on|off>; set particle-simulation <Auto|CpuSimd|CpuScalar|Gpu|GpuOnly>; set particle-stats show; set item-flags <hex>; set character next; set facing <degrees>; set path <x>,<y>; set door toggle; set door-list show; set hdr <on|off>; set hdr-brightness <nits|os>; set hdr-scene-format <packed|fp16>; set hdr-unlit-multiplier <0-4>; set hdr-particle-multiplier <0-4>; set pacing <vrr|vsync|limit|manual>; set fps <30-1000>; set latency <off|on|boost>; set resolution <percentage|auto>; set autoscale <on|off>; set scaling <none|bilinear|fsr1|fsr2|fsr1motionadaptive>; set granny <managed|native>.");
                EngineLog.WriteLine("GameServer: set server-panel <on|off>; set server-discovery <on|off|refresh|status|UDP-port>; set server-join <host:port> <saved selection 1..8> [lan|low]; set server-bandwidth <lan|low|status>; set server disconnect.");
                EngineLog.WriteLine("Footprints: set footprints <on|off|clear|status>; set move <x,y|stop|status> moves through the normal camera/collision path without simulated input.");
                EngineLog.WriteLine("Bottom HUD: set hud status reports the calendar and loading state; set hud map invokes the map button action.");
                EngineLog.WriteLine("Inventory: set hud inventory toggles the panel; set inventory <open|close|toggle|status|slot-index>; set equipment <status|clear>; set equip <model-id>; set unequip <slot-index>; set equip-set <set-index>. I toggles inventory; Escape closes it.");
                EngineLog.WriteLine("Local combat testing: right-click casts the selected combat quickslot; Ctrl+left-click attacks. Player GUI: set player-panel on. set player-level <1..65535>; set combat-arts all1; set cast <code|selected>[@self|@x,y]; set cast <status|stop>; set attack now. These preview actions do not send combat packets.");
                EngineLog.WriteLine("Portraits: set portraits status; set health <0..100>; set party <status|clear|add:character-index|health:member-index:percent>. New runtime actors begin fully healed.");
                EngineLog.WriteLine("Escape menu: set hud options opens the gears menu; set menu <open|close|escape|up|down|activate|status|continue|quit|cancelquit> controls it without simulated input.");
                EngineLog.WriteLine("Portals: set portals status lists default-open script billboards, triggers and destinations.");
                EngineLog.WriteLine("World transitions: set transitions status lists nearby script stairs/teleports and the current surface level.");
                return;
            case TeleportCheatCommand teleport:
                if (_inGameScene is null)
                {
                    EngineLog.WriteLine("Cheat: teleport is available once the in-game scene has loaded.");
                    return;
                }

                _inGameScene.Teleport(teleport.Position);
                return;
            case NoClipCheatCommand noClip:
                if (_inGameScene is null)
                {
                    EngineLog.WriteLine("Cheat: noclip is available once the in-game scene has loaded.");
                    return;
                }

                var noClipEnabled = noClip.Enabled ??
                    _inGameScene.CollisionMode != CollisionCheatMode.NoClip;
                _inGameScene.SetNoClipEnabled(noClipEnabled);
                EngineLog.WriteLine($"Cheat: noclip {(noClipEnabled ? "enabled" : "disabled")}.");
                return;
            case ScreenshotCheatCommand screenshot:
                CaptureScreenshot(screenshot.Label);
                return;
            case InspectionCheatCommand inspection:
                if (_inGameScene is null)
                {
                    EngineLog.WriteLine("Cheat: inspect is available once the in-game scene has loaded.");
                    return;
                }

                _inGameScene.Teleport(inspection.Position);
                _pendingInspection = new PendingInspection(
                    inspection.Position,
                    inspection.Label ?? $"inspect-{inspection.Position.X:0.##}-{inspection.Position.Y:0.##}",
                    DateTime.UtcNow + TimeSpan.FromSeconds(2));
                EngineLog.WriteLine(
                    $"Cheat: inspection queued at {inspection.Position.X:0.##}, {inspection.Position.Y:0.##}.");
                return;
            case ElevationTraceCheatCommand elevationTrace:
                if (_inGameScene is null)
                {
                    EngineLog.WriteLine("Cheat: elevation tracing is available once the in-game scene has loaded.");
                    return;
                }

                _inGameScene.TryStartElevationTrace(elevationTrace.Route, out var traceMessage);
                EngineLog.WriteLine($"Cheat: {traceMessage}");
                return;
            case SetOptionCheatCommand setOption:
                ExecuteSetOptionCheat(setOption);
                return;
            case InvalidCheatCommand invalid:
                EngineLog.WriteLine($"Cheat: {invalid.Message}");
                return;
        }
    }

    private void ExecuteSetOptionCheat(SetOptionCheatCommand command)
    {
        if (TrySetEngineCheatOption(command.Option, command.Value, out var engineMessage) ||
            command.Option.Equals("campaign", StringComparison.OrdinalIgnoreCase))
        {
            EngineLog.WriteLine($"Cheat: {engineMessage}");
            return;
        }

        if (_inGameScene is not null)
        {
            _inGameScene.TrySetCheatOption(command.Option, command.Value, out var sceneMessage);

            EngineLog.WriteLine($"Cheat: {sceneMessage}");
            return;
        }

        EngineLog.WriteLine($"Cheat: {engineMessage}");
    }

    private void CaptureScreenshot(string? label)
    {
        try
        {
            _renderer.QueueScreenshot(label);
            EngineLog.WriteLine("Screenshot queued for the next rendered frame.");
        }
        catch (Exception exception)
        {
            EngineLog.WriteLine($"Screenshot failed: {exception.Message}");
        }
    }

    private void UpdatePendingInspection()
    {
        if (_pendingInspection is not { } inspection || _inGameScene is null)
            return;

        // Keep the gameplay anchor exact while sector streaming and composition settle.
        _inGameScene.Teleport(inspection.Position);
        if (DateTime.UtcNow < inspection.CaptureAfter || !_inGameScene.WorldStreamingSettled)
            return;

        _pendingInspection = null;
        CaptureScreenshot(inspection.Label);
    }

    private bool TrySetEngineCheatOption(string option, string value, out string message)
    {
        if (TrySetServerStartupOption(option, value, out message)) return true;
        if (TrySetServerWalkOption(option,value,out message)) return true;
        if (TrySetServerMoveOption(option, value, out message)) return true;
        if (TrySetServerPanelOption(option, value, out message)) return true;
        if (TrySetServerJoinOption(option,value,out message)) return true;
        if (TrySetServerCompatibilityOption(option, value, out message)) return true;
        if (TrySetServerCharacterOption(option, value, out message)) return true;
        if (TrySetServerDisconnectOption(option, value, out message)) return true;
        if (_debugUiControls.ActiveLabScene is not null &&
            option.Equals("server", StringComparison.OrdinalIgnoreCase) && value.Contains(':'))
        {
            message = "Exit the local lab scene before connecting to GameServer.";
            return true;
        }
        if (_gameServer.TrySetOption(option, value, out message)) return true;
        if (TrySetSectorStreamingOption(option, value, out message)) return true;
        return TrySetLocalCheatOption(option, value, out message);
    }

    private bool TrySetLocalCheatOption(string option, string value, out string message)
    {
        option = option.ToLowerInvariant();
        if (TrySetWorldMapCheatOption(option, value, out message) is bool mapApplied)
            return mapApplied;
        if (DesktopCheatOptions.Apply(option, value, _window, _renderer, out message) is bool desktopApplied)
            return desktopApplied;
        if (RendererCheatOptions.Apply(option, value, _renderer, _inGameScene, out message) is bool rendererApplied)
            return rendererApplied;
        if (TimingCheatOptions.Apply(option, value, _renderer, _framePacing, out message) is bool timingApplied)
            return timingApplied;

        switch (option)
        {
            case "mode":
                return SetMainMenuMode(value, out message);
            case "lab":
                return SetLabScene(value, out message);
            case "campaign":
                return TrySetCampaign(value, out message);
            case "granny" when TryParseGrannyBackend(value, out var grannyBackend):
                _grannyBackend = grannyBackend;
                message = $"Granny implementation set to {FormatGrannyBackend(grannyBackend)}; restart to reload game assets";
                return true;
        }
        message = "Unknown option. Type 'help' for commands.";
        return false;
    }

    private static int NormalizeWindowDimension(int dimension, int fallback) =>
        dimension is >= 320 and <= 16_384 ? dimension : fallback;

    private static float NormalizePlayerMovementSpeedMultiplier(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, 0.25f, 4.0f) : 1.0f;

    private static bool TryParseGrannyBackend(string value, out GrnBackendKind backend)
    {
        backend = value.ToLowerInvariant() switch
        {
            "native" or "dll" or "granny.dll" or "granny_x64.dll" => GrnBackendKind.GrannyDll,
            "managed" or "parser" => GrnBackendKind.ManagedParser,
            _ => default
        };
        return value.Equals("native", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("dll", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("granny.dll", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("granny_x64.dll", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("managed", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("parser", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatGrannyBackend(GrnBackendKind backend) => backend switch
    {
        GrnBackendKind.GrannyDll => "granny_x64.dll",
        _ => "Managed"
    };

    private sealed record PendingInspection(Vector2 Position, string Label, DateTime CaptureAfter);
}

