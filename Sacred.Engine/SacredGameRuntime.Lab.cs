using System;
using System.Globalization;
using System.Linq;
using Sacred.Core.GameBin.Scripts;
using Sacred.Engine.Assets;
using Sacred.Engine.Cheats;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.Particles;

namespace Sacred.Engine;

internal sealed partial class SacredGameRuntime
{
    private SacredGameSaveState? _campaignBeforeLab;
    private bool _labExitPending;
    private ResourceLoadSequence? _labBackgroundLoads;
    private LabScene? _pendingLabReplacement;
    private float _labResolutionTourSpeed = LabResolutionTour.DefaultSpeed;

    private bool SetLabScene(string value, out string message)
    {
        if (value.StartsWith("controls ", StringComparison.OrdinalIgnoreCase) &&
            CheatOptionValues.TryParseBoolean(value[9..], out var visible))
        {
            _debugUiControls.LabControlsVisible = visible;
            message = $"Lab controls {(visible ? "shown" : "hidden")}.";
            return true;
        }
        if (value.Equals("exit", StringComparison.OrdinalIgnoreCase))
        {
            _debugUiControls.RequestedLabExit = true;
            message = "Tech Lab exit requested.";
            return true;
        }
        if (value.Equals("action", StringComparison.OrdinalIgnoreCase))
        {
            _debugUiControls.RequestedLabAction = true;
            message = "Tech Lab action requested.";
            return true;
        }
        if (value.StartsWith("tour ", StringComparison.OrdinalIgnoreCase))
        {
            if (_scenes.ActiveSceneId != GameSceneId.InGame ||
                _debugUiControls.ActiveLabScene?.ResolutionCircleCenter is null || _inGameScene is not { } world)
            {
                message = "Select a Dynamic Resolution scene first.";
                return true;
            }

            var command = value[5..].Trim().ToLowerInvariant();
            if (command is "play" or "pause")
                world.SetLabResolutionTourPlaying(command == "play");
            else if (command.StartsWith("speed ", StringComparison.Ordinal) &&
                     float.TryParse(command[6..], NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) &&
                     float.IsFinite(speed))
                SetLabResolutionTourSpeed(speed);
            else if (command != "status")
            {
                message = "Use set lab tour <play|pause|status|speed 0.5-3.0>.";
                return true;
            }
            message = world.DescribeLabResolutionTour();
            return true;
        }
        if (value.Equals("clear-cache", StringComparison.OrdinalIgnoreCase))
        {
            _debugUiControls.RequestedLabCacheClear = true;
            message = "Lab cache clear requested.";
            return true;
        }
        if (value.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            _debugUiControls.RequestedBenchmarkStop = true;
            message = "Benchmark stop requested.";
            return true;
        }
        if (value.StartsWith("quality ", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<SacredParticleQuality>(value[8..], ignoreCase: true, out var quality) ||
                !Enum.IsDefined(quality))
            {
                message = "Use set lab quality <low|medium|high>.";
                return false;
            }

            _debugUiControls.BenchmarkParticleQuality = quality;
            message = $"Benchmark particle quality: {quality}.";
            return true;
        }

        var scene = value.ToLowerInvariant() switch
        {
            "bellevue" => LabScene.Bellevue,
            "silver-creek" => LabScene.SilverCreek,
            "cellar" => LabScene.StartZoneCellar,
            "hdr-bellevue" => LabScene.HdrBellevue,
            "hdr-silver-creek" => LabScene.HdrSilverCreek,
            "hdr-khorad-nur" => LabScene.HdrKhoradNur,
            "hdr-icecreek" => LabScene.HdrIcecreek,
            "hdr-world-khorad-nur-entrance" => LabScene.HdrWorldKhoradNurEntrance,
            "hdr-world-khorad-nur" => LabScene.HdrWorldKhoradNur,
            "hdr-world-tyr-fasul" => LabScene.HdrWorldTyrFasul,
            "hdr-world-braverock-inn" => LabScene.HdrWorldBraverockInn,
            "glow-seraphim" => LabScene.GlowSeraphim,
            "glow-dwarf" => LabScene.GlowDwarf,
            "glow-daemon" => LabScene.GlowDaemon,
            "glow-dark-elf" => LabScene.GlowDarkElf,
            "glow-gladiator" => LabScene.GlowGladiator,
            "glow-battle-mage" => LabScene.GlowBattleMage,
            "glow-vampiress" => LabScene.GlowVampiress,
            "glow-wood-elf" => LabScene.GlowWoodElf,
            "bench-particles-bellevue" => LabScene.ParticleBenchmarks[0],
            "bench-particles-icecreek" => LabScene.ParticleBenchmarks[1],
            "bench-crowd-bellevue" => LabScene.CrowdBenchmarks[0],
            "bench-crowd-braverock" => LabScene.CrowdBenchmarks[1],
            "bench-stream-bellevue" => LabScene.StreamingBenchmarks[0],
            "bench-stream-bravewall" => LabScene.StreamingBenchmarks[1],
            "bench-equip-seraphim" => LabScene.EquipmentBenchmarks[0],
            "bench-equip-vampiress" => LabScene.EquipmentBenchmarks[1],
            "bench-teleport-cellar" => LabScene.TeleportBenchmarks[0],
            "bench-teleport-bellevue" => LabScene.TeleportBenchmarks[1],
            _ => null
        };
        if (scene is null)
        {
            message = "Unknown lab scene. See the Tech Lab and Benchmarks plan for scene commands.";
            return false;
        }

        _debugUiControls.RequestedLabScene = scene;
        message = $"{(scene.Benchmark is null ? "Tech Lab" : "Benchmark")} scene requested: {scene.Name}.";
        return true;
    }

    private void ApplyLabSceneRequest()
    {
        if (_debugUiControls.RequestedLabResolutionTourSpeed is { } speed)
        {
            _debugUiControls.RequestedLabResolutionTourSpeed = null;
            SetLabResolutionTourSpeed(speed);
        }
        if (_debugUiControls.RequestedLabResolutionTourPlaying is { } playing)
        {
            _debugUiControls.RequestedLabResolutionTourPlaying = null;
            if (_labBackgroundLoads is null && _scenes.ActiveSceneId == GameSceneId.InGame)
                _inGameScene?.SetLabResolutionTourPlaying(playing);
        }
        if (_debugUiControls.RequestedLabAction)
        {
            _debugUiControls.RequestedLabAction = false;
            if (_labBackgroundLoads is null && _scenes.ActiveSceneId == GameSceneId.InGame &&
                _debugUiControls.ActiveLabScene?.CombatArt is { } art)
                _inGameScene?.CastLabCombatArt(art);
        }
        var exit = _debugUiControls.RequestedLabExit;
        var requested = _debugUiControls.RequestedLabScene;
        var clearCache = _debugUiControls.RequestedLabCacheClear;
        _debugUiControls.RequestedLabCacheClear = false;
        if (clearCache)
            requested = _debugUiControls.ActiveLabScene;
        if (_scenes.ActiveSceneId == GameSceneId.MainMenu && _debugUiControls.MenuPage == MainMenuPage.Lab)
        {
            _debugUiControls.MenuPage = MainMenuPage.Home;
            requested ??= LabScene.HdrBellevue;
        }
        _debugUiControls.RequestedLabExit = false;
        _debugUiControls.RequestedLabScene = null;
        if (exit && _labBackgroundLoads is null && _debugUiControls.ActiveLabScene is not null &&
            _scenes.ActiveSceneId is GameSceneId.InGame or GameSceneId.WorldMap)
        {
            _labExitPending = true;
            _scenes.RequestSwitch(GameSceneId.MainMenu);
            return;
        }

        if (requested is null)
            return;
        if (_campaignReloadPending || _gameServer.IsConnected ||
            _serverJoin is { IsFinished: false } ||
            _scenes.ActiveSceneId is not (GameSceneId.InGame or GameSceneId.MainMenu))
        {
            EngineLog.WriteLine("Local lab launch unavailable during loading or a GameServer session.");
            return;
        }

        _campaignBeforeLab ??= CaptureSaveState();
        _debugUiControls.LabLoadError = null;
        var alreadyInLab = _debugUiControls.ActiveLabScene is not null;
        var benchmark = requested.Benchmark;
        _campaignLoadState = _campaignBeforeLab with
        {
            LastLocation = requested.StartPosition,
            CharacterName = requested.CharacterName ?? _campaignBeforeLab.CharacterName,
            ParticleQuality = benchmark?.Kind == LabBenchmarkKind.ParticleQuality
                ? _debugUiControls.BenchmarkParticleQuality : _campaignBeforeLab.ParticleQuality,
            WorldLightingMode = requested.ResistanceMask != 0
                ? Scene.InGame.WorldLightingMode.Day : _campaignBeforeLab.WorldLightingMode
        };
        _pendingInspection = null;
        if (!clearCache && alreadyInLab && benchmark is null && _inGameScene is { } world &&
            (_debugUiControls.ActiveLabScene?.Benchmark is null ||
             world.CampaignInfo?.Files is { } files &&
             (_campaignSelection.Equals(files.Name, StringComparison.OrdinalIgnoreCase) ||
              _campaignSelection.Equals(files.DirectoryPath, StringComparison.OrdinalIgnoreCase))))
        {
            if (_debugUiControls.ActiveLabScene?.Benchmark is not null)
                world.LeaveLabBenchmark();
            world.SwitchLabDemo(requested, _campaignLoadState);
            ApplyLabSelection(requested);
            EngineLog.WriteLine($"Tech Lab switched in place: {requested.Name}.");
            return;
        }

        _resourceLoader.Dispose();
        _resourceLoader = new GameResourceLoader(_campaignDirectories, _grannyBackend)
        {
            CampaignScriptsDirectory = benchmark is null ? _campaignSelection :
                benchmark.Campaign ?? SacredCampaignFiles.DefaultDirectoryName
        };
        _campaignReloadPending = true;
        if (alreadyInLab)
        {
            _pendingLabReplacement = requested;
            _labBackgroundLoads = new ResourceLoadSequence(
                _resourceLoader.CreateInitialLoadSteps().Concat(_resourceLoader.CreateGameLoadSteps()).ToArray());
            _debugUiControls.LabBackgroundLoad = clearCache ? "Clearing cache" : $"Preparing {requested.Name}";
            EngineLog.WriteLine($"{(clearCache ? "Lab cache clear" : "Lab scene replacement")} started: {requested.Name}.");
            return;
        }

        ApplyLabSelection(requested);
        _scenes.RequestSwitch(GameSceneId.GameLoading);
        EngineLog.WriteLine($"Debug input: loading {(benchmark is null ? "Tech Lab" : "benchmark")} scene {requested.Name}");
    }

    private void SetLabResolutionTourSpeed(float speed)
    {
        _labResolutionTourSpeed = Math.Clamp(speed, LabResolutionTour.MinimumSpeed, LabResolutionTour.MaximumSpeed);
        if (_inGameScene is { } scene)
            scene.LabResolutionTourSpeed = _labResolutionTourSpeed;
    }

    private void ApplyLabSelection(LabScene requested)
    {
        var benchmark = requested.Benchmark;
        _debugUiControls.ActiveLabScene = requested;
        _debugUiControls.LabControlsVisible = true;
        _debugUiControls.BenchmarkRun = benchmark is null ? null : new(requested);
        if (benchmark is not null)
            Diagnostics.FrameProfiler.Enabled = true;
        if (requested.ResolutionCircleCenter is not null)
            _renderer.SetAutoRenderResolution(true);
    }

    private void UpdateLabBackgroundLoad(float deltaSeconds)
    {
        if (_labBackgroundLoads is not { } loads || _pendingLabReplacement is not { } next)
            return;

        try { loads.Update(); }
        catch (Exception error)
        {
            _labBackgroundLoads = null;
            _pendingLabReplacement = null;
            _debugUiControls.LabBackgroundLoad = null;
            _debugUiControls.LabLoadError = "Scene preparation failed. Retry or choose another scene.";
            _campaignReloadPending = false;
            _resourceLoader.Dispose();
            EngineLog.WriteLine($"Lab replacement failed: {error.Message}");
            return;
        }

        if (!loads.IsComplete)
            return;

        _labBackgroundLoads = null;
        _pendingLabReplacement = null;
        _debugUiControls.LabBackgroundLoad = null;
        ApplyLabSelection(next);
        InitializeRuntime();
        _renderer.BeginDebugUiFrame(deltaSeconds, Diagnostics.FrameProfiler.LastOf(Diagnostics.FrameStage.Active));
        EngineLog.WriteLine($"Lab world replaced in place: {next.Name}.");
    }

    private void UpdateBenchmark(float deltaSeconds)
    {
        var stop = _debugUiControls.RequestedBenchmarkStop;
        _debugUiControls.RequestedBenchmarkStop = false;
        if (_debugUiControls.BenchmarkRun is not { } run ||
            _inGameScene is not { } world || _scenes.ActiveSceneId != GameSceneId.InGame)
            return;

        run.CaptureFrameTime();
        if (run.IsFinished)
            return;
        if (stop)
            run.Stop(world);
        else
            run.Update(world, deltaSeconds);
    }

    private void CompleteLabSceneExit()
    {
        if (!_labExitPending || _scenes.ActiveSceneId != GameSceneId.MainMenu)
            return;

        _renderer.ResetWorld();
        _scenes.RemoveInactiveInstance(GameSceneId.InGame);
        _inGameScene = null;
        if (_campaignBeforeLab is { } campaign)
            _campaignLoadState = campaign;
        _campaignBeforeLab = null;
        _debugUiControls.ActiveLabScene = null;
        _debugUiControls.BenchmarkRun = null;
        _debugUiControls.LabLoadError = null;
        _debugUiControls.MenuPage = MainMenuPage.Home;
        _labExitPending = false;
    }

    private bool _hasLoadedWorld;

    private bool SetMainMenuMode(string value, out string message)
    {
        switch (value.ToLowerInvariant())
        {
            case "free-roam":
                _debugUiControls.RequestedFreeRoam = true;
                break;
            case "main-menu":
                _debugUiControls.RequestedMainMenu = true;
                _debugUiControls.MenuPage = MainMenuPage.Home;
                break;
            case "lobby":
                _debugUiControls.MenuPage = MainMenuPage.Lobby;
                _debugUiControls.GameServer.Visible = true;
                _debugUiControls.GameServer.RefreshHeroesRequested = true;
                break;
            case "lab":
                _debugUiControls.MenuPage = MainMenuPage.Lab;
                break;
            default:
                message = "Use set mode <main-menu|free-roam|lobby|lab>.";
                return false;
        }
        message = $"Menu mode requested: {value}.";
        return true;
    }

    private void ApplyMainMenuRequests()
    {
        var freeRoam = _debugUiControls.RequestedFreeRoam;
        var mainMenu = _debugUiControls.RequestedMainMenu;
        _debugUiControls.RequestedFreeRoam = false;
        _debugUiControls.RequestedMainMenu = false;
        if (mainMenu && _scenes.ActiveSceneId == GameSceneId.InGame && !_campaignReloadPending &&
            _debugUiControls.ActiveLabScene is null && !_gameServer.IsConnected && _serverJoin is not { IsFinished: false })
        {
            _campaignLoadState = CaptureSaveState();
            _pendingInspection = null;
            _labExitPending = true;
            _scenes.RequestSwitch(GameSceneId.MainMenu);
        }
        if (!freeRoam || _scenes.ActiveSceneId != GameSceneId.MainMenu || _campaignReloadPending)
            return;

        if (_hasLoadedWorld)
        {
            _resourceLoader.Dispose();
            _resourceLoader = new GameResourceLoader(_campaignDirectories, _grannyBackend)
            {
                CampaignScriptsDirectory = _campaignSelection
            };
            _campaignReloadPending = true;
        }
        _scenes.RequestSwitch(GameSceneId.GameLoading);
    }
}
