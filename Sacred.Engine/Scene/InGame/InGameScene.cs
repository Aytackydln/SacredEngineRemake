using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Assets.Paks.Texture;
using Sacred.Core.Pak.Items;
using Sacred.Core.World.Sector;
using Sacred.Engine.Animation;
using Sacred.Engine.Assets;
using Sacred.Engine.Graphics;
using Sacred.Engine.Graphics.ImGui;
using Sacred.Engine.Multiplayer;
using Sacred.Engine.Platform;
using Sacred.GameplayHost.World;
using Sacred.Granny.Diagnostics;
using Sacred.Particles;
using Sacred.UI.Hud;
using Sacred.UI.Menus;
using Sacred.World;
using Sacred.World.Map;
using Sacred.World.Particles;
using Sacred.World.Portals;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class InGameScene : IGameScene
{
    private readonly AnimatedModelDebugCrowd _debugCrowd = new();
    private readonly AssetManager _assets;
    private readonly WorldStreamer _worldStreamer;
    private readonly WorldParticleSystem _particles;
    private readonly PlayerParticleEffectsController _playerParticles;
    private readonly PlayerFootprintController _footprints;
    private readonly WorldPortalScriptIndex _portalScript;
    private readonly SacredCamera _camera;
    private readonly SceneState _scene = new();
    private readonly PlayerCharacterController _player;
    private readonly DoorSceneController _doors;
    private readonly WorldLightingController _worldLighting;
    private readonly InGameInputController _inputController;
    private readonly BottomHudInputController _hudInput;
    private readonly InventoryInputController _inventoryInput;
    private readonly ActorPortraitInputController _portraitInput;
    private readonly EscapeMenuController _escapeMenu;
    private readonly Win32Window _window;
    private readonly SacredGameSaveState _saveState;
    internal WorldCampaignInfo? CampaignInfo { get; }
    private WorldMapAnnotations? _mapAnnotations;
    private readonly NetworkMapAnnotations _networkMapAnnotations = new();
    private readonly SacredWorldArchive _worldArchive;
    private MinimapRegionNames? _regionNames;
    internal WorldMapAnnotations GetMapAnnotations(string gameDirectory)
    {
        if (_mapAnnotations is null)
        {
            _mapAnnotations = CampaignInfo is { } scripts
                ? WorldMapAnnotations.Load(gameDirectory, scripts, _assets.Resources)
                : WorldMapAnnotations.Empty;
            _regionNames = new MinimapRegionNames(_worldArchive, _mapAnnotations);
            UpdateRegionDisplayName();
        }
        return _networkPresentation is { World.IsCurrentSession: true } view
            ? _networkMapAnnotations.Resolve(view.World.Replicas.WorldBanks.Spatial, _mapAnnotations, _assets.Resources)
            : _mapAnnotations;
    }
    private Task? _worldPreparationTask;
    private string _lastRegionDisplayName = string.Empty;
    private bool _disposed;

    public InGameScene(
        LoadedGameResources resources,
        Dx12Renderer renderer,
        Win32Window window,
        GamepadInputSource gamepad,
        Action<GameSceneId> requestSwitch,
        Action updateWindowTitle,
        SacredGameSaveState saveState)
    {
        _assets = resources.Assets;
        Renderer = renderer;
        _window = window;
        _saveState = saveState;
        CampaignInfo = resources.WorldArchive.CampaignInfo;
        _worldArchive = resources.WorldArchive;
        var startPosition = saveState.LastLocation ?? new Vector2(
            (resources.WorldArchive.StartSector.X + 0.5f) * WorldStreamer.SectorTileCount,
            (resources.WorldArchive.StartSector.Y + 0.5f) * WorldStreamer.SectorTileCount);
        _worldStreamer = new WorldStreamer(resources.WorldArchive, saveState.SectorLoadMode, startPosition);
        renderer.RetainUnusedSectorTextures = saveState.SectorLoadMode == SectorLoadMode.Nine;
        renderer.WaitForSectorGpuUploads = saveState.WaitForSectorGpuUploads;
        _particles = new WorldParticleSystem(resources.WorldArchive.ParticleScript, saveState.ParticleQuality);
        _particles.FxAnimations.Load = name => _assets.LoadFxAnimationAsync(name);
        _combatActions = new(_assets, _particles, new WorldElevationSampler(_worldStreamer)
        { ActiveIndoorGroup = () => _scene.Indoor.ActiveGroup, VisibleWorldProvider = () => PresentedWorld });
        _particles.GpuBackend = renderer.ParticleGpuBackend;
        _particles.EmissionBackend = renderer.WorldEmissionBackend;
        _particles.SetSimulationMode(saveState.ParticleSimulation);
        _playerParticles = new PlayerParticleEffectsController(_particles, _scene, new WorldElevationSampler(_worldStreamer));
        _camera = SacredCamera.CreateDefault(window.ClientWidth, window.ClientHeight);
        _scene.NpcOverheads.Camera = _camera;
        _footprints = new PlayerFootprintController(_assets, _worldStreamer, _scene);
        _player = new PlayerCharacterController(_assets, _scene, saveState.CharacterName);
        var offlineWorld = SacredOfflineObjectWorld.Create(_assets, resources.WorldArchive, _assets.Resources, EngineLog.WriteLine);
        offlineWorld.PopulationHeroLevel = () => _player.Level;
        _doors = new DoorSceneController(_assets, _scene, offlineWorld, () => _camera.WorldCenter)
            { OfflineParticles = _particles };
        _worldLighting = new WorldLightingController(saveState.WorldLightingMode, resources.NightDarkness);
        _combatActions.ChangeVampireForm = ChangePlayerVampireForm;
        _combatActions.DayFraction = () => _worldLighting.DayFraction;
        var hud = new BottomHudState { Visible = false, DayFraction = _worldLighting.DayFraction };
        _scene.Hud = hud;
        var menu = new EscapeMenuState(_assets.Resources);
        _scene.EscapeMenu = menu;
        menu.OptionsRequested += () =>
        {
            _scene.Debug.OverlaysVisible = true;
            renderer.DebugUiControls.GraphicsPanelVisible = true;
        };
        _hudInput = new BottomHudInputController(hud, window.Input,
            () => new Vector2(window.ClientWidth, window.ClientHeight), button =>
            {
                if (menu.IsOpen) return;
                if (button == HudButton.Options) { menu.Open(); return; }
                if (button == HudButton.Inventory)
                {
                    _scene.EquipmentUi.SetOpen(!_scene.EquipmentUi.IsOpen);
                    return;
                }
                if (button != HudButton.Map) return;
                _scene.Minimap.IsVisible = false;
                EngineLog.WriteLine("World map requested by bottom HUD.");
                requestSwitch(GameSceneId.WorldMap);
            });
        hud.Activated += _hudInput.Activate;
        _inventoryInput = new(_scene.EquipmentUi, window.Input,
            () => new Vector2(window.ClientWidth, window.ClientHeight)) { Hud = hud };
        _portraitInput = new(_scene.Portraits, window.Input,
            () => new Vector2(window.ClientWidth, window.ClientHeight));
        _scene.Debug.StairsMapVisible = saveState.StairsTilesVisible;
        _scene.Debug.BlockedAreasVisible = saveState.BlockedTilesVisible;
        const uint offlineDifficulty = 2;
        _scene.Minimap.DifficultyDisplayName = "Silver";
        _inputController = new InGameInputController(
            window.Input,
            gamepad,
            _camera,
            new ClickToMoveController(),
            _player,
            new StairsTraversalController(resources.WorldArchive.StairsMap),
            _doors,
            _worldStreamer,
            _scene,
            _worldLighting,
            requestSwitch,
            updateWindowTitle,
            () => renderer.RenderWidth,
            () => renderer.RenderHeight,
            renderer.OutputToRender,
            window.SetHandCursor);
        _scene.EquipmentUi.Changed += () =>
        {
            _hudInput.Cancel();
            _inputController.SuspendGameplayInput();
            EngineLog.WriteLine($"Inventory {(_scene.EquipmentUi.IsOpen ? "open" : "closed")}: {_scene.EquipmentUi.ActiveTab}; {_scene.EquipmentUi.Actor?.CharacterClass}.");
        };
        _escapeMenu = new EscapeMenuController(menu, window.Input, gamepad,
            () => new Vector2(window.ClientWidth, window.ClientHeight), () =>
            {
                _hudInput.Cancel();
                _inputController.SuspendGameplayInput();
                window.SetHandCursor(false);
            }, () =>
            {
                EngineLog.WriteLine("Escape menu: quit confirmed.");
                window.RequestQuit();
            });
        _inputController.SetPlayerMovementSpeedMultiplier(saveState.PlayerMovementSpeedMultiplier);
        _inputController.CombatActionRequested = request => RequestPlayerCombat(request);
        _inputController.CombatActive = () => _combatActions.Active;
        _inputController.OfflineCombat = new(_assets, _doors, _particles.CreatureMarkers, _camera,
            () => _inputController.SurfaceLevel, _scene.CombatText, offlineDifficulty)
        { Projectiles = new(_assets, _scene), SectorEnvironment = _worldArchive.GetEnvironment };
        _inputController.Portals = new PortalTraversalController(resources.WorldArchive.Portals);
        _portalScript = resources.WorldArchive.Portals;
        Bootstrap();
    }

    public GameSceneId Id => GameSceneId.InGame;
    public Dx12Renderer Renderer { get; }
    public string LightingDisplayName => _worldLighting.DisplayName;
    internal string SelectedCharacterName => _player.SelectedCharacterName;
    internal bool StairsTilesVisible => _scene.Debug.StairsMapVisible;
    internal bool BlockedTilesVisible => _scene.Debug.BlockedAreasVisible;
    internal CollisionCheatMode CollisionMode => _inputController.CollisionMode;
    internal float PlayerMovementSpeedMultiplier => _inputController.PlayerMovementSpeedMultiplier;
    internal WorldLightingMode WorldLightingMode => _worldLighting.Mode;
    internal SacredParticleQuality ParticleQuality => _particles.Quality;
    internal ParticleSimulationMode ParticleSimulation => _particles.SimulationMode;
    internal Vector2 PlayerWorldPosition => _camera.WorldCenter;
    internal bool WorldStreamingSettled => _worldStreamer.VisibleWorld.LoadingSectors == 0 &&
        Renderer.LastWorldPreparationStatus.IsReady && !_doors.HasPendingLoads;

    internal void SetWorldLightingMode(WorldLightingMode mode) => _worldLighting.SetMode(mode);

    internal void SetSectorLoadMode(SectorLoadMode mode)
    {
        _worldStreamer.SetSectorLoadMode(mode);
        _worldStreamer.Update(_camera.WorldCenter);
        Renderer.RetainUnusedSectorTextures = mode == SectorLoadMode.Nine;
    }

    internal void SetMinimapVisible(bool visible) => _scene.Minimap.CheatVisible = visible;

    internal void SetParticleQuality(SacredParticleQuality quality) => _particles.SetQuality(quality);
    internal void SetParticleSimulation(ParticleSimulationMode mode) => _particles.SetSimulationMode(mode);
    internal void SetWorldEmission(bool enabled)
    {
        if (enabled) { Renderer.SetWorldEmission(true); _particles.SetGpuEmission(true); }
        else { _particles.SetGpuEmission(false); Renderer.SetWorldEmission(false); }
    }

    internal void SetCollisionMode(CollisionCheatMode mode) => _inputController.SetCollisionMode(mode);

    internal void SetPlayerMovementSpeedMultiplier(float value) =>
        _inputController.SetPlayerMovementSpeedMultiplier(value);

    internal void SetNoClipEnabled(bool enabled) =>
        SetCollisionMode(enabled ? CollisionCheatMode.NoClip : CollisionCheatMode.Walk);

    internal PlayerDebugPanelState CreatePlayerDebugPanelState() => (_networkPresentation is { World.IsCurrentSession: true } view && _scene.EquipmentUi.Actor is { } actor
        ? new($"Network player {view.World.PlayerSlot}", view.World.LocalHero.BaseState.ObjectType, [],
            actor.EquipmentSlots.Select((slot, index) => new PlayerEquipmentSlotState(index, slot.Type.ToString(), slot.Equipment?.Name, slot.Equipment?.IdemId)).ToArray(), [])
        : _player.CreateDebugPanelState()) with
        {
            Level = _scene.EquipmentUi.Actor?.Progression.Level ?? 1,
            LearnedCombatArts = _scene.EquipmentUi.CombatArts.Available.Count(art => _scene.EquipmentUi.CombatArts.Rank(art.Code) > 0),
            AvailableCombatArts = _scene.EquipmentUi.CombatArts.Available.Count,
            CombatStatus = _combatActions.Status
        };
    internal PlayerParticlePanelState CreatePlayerParticlePanelState() => _playerParticles.CreateState(_camera.WorldCenter);
    internal bool ExecutePlayerParticleRequest(PlayerParticleRequest request) =>
        _playerParticles.Execute(request, _camera.WorldCenter);

    internal bool RemovePlayerEquipment(int slotIndex) => _networkPresentation is null && _player.RemoveEquipment(slotIndex);
    internal bool RemoveAllPlayerEquipment() => _networkPresentation is null && _player.RemoveAllEquipment();

    internal bool EquipPlayerItemSet(int setIndex) => _networkPresentation is null && _player.EquipItemSet(setIndex);

    internal bool SelectPlayerCharacter(uint entryId) => _networkPresentation is null && _player.SelectModel(entryId);

    internal Task<TextureAsset> LoadTextureAsync(string textureName, CancellationToken cancellationToken) =>
        _assets.Textures.LoadTextureAsync(textureName, cancellationToken);

    internal void Teleport(Vector2 destination)
    {
        if (_networkPresentation is not null || _networkClient?.IsWorldApproved == true)
        {
            if (NetworkWorldReady && !NetworkConsoleWalkActive && _networkMovement?.QueueTeleport(destination) == true)
                EngineLog.WriteLine($"Network teleport requested to {destination.X:0.##}, {destination.Y:0.##}.");
            else EngineLog.WriteLine("Network teleport unavailable for the current actor or destination.");
            return;
        }
        ResetLocalPosition(destination);
        EngineLog.WriteLine($"Teleported to {destination.X:0.##}, {destination.Y:0.##}.");
    }

    private void ResetLocalPosition(Vector2 destination)
    {
        _inputController.Teleport(destination);
        _footprints.Reset(destination);
    }

    internal bool TryStartElevationTrace(string route, out string message) =>
        _inputController.TryStartElevationTrace(route, out message);

    internal bool TrySetCheatOption(string option, string value, out string message)
    {
        if (TrySetWeather(option.ToLowerInvariant(), value, out message)) return true;
        if (TrySetCombatOption(option, value, out message)) return true;
        if (ModelVisibilityCheats.TryExecute(option, value, _scene, _camera, out message)) return true;
        if (CreatureModelCheats.TrySetOption(option, value, _scene.Models.FirstOrDefault(), out message)) return true;
        if (TrySetNetworkInteraction(option, value, out message)) return true;
        if (WorldLightingCheats.TryExecute(option, value, _worldLighting, _scene.Lighting, out message)) return true;
        if (_escapeMenu.TrySetCheatOption(option, value, out message)) return true;
        if (option.Equals("server-actors", StringComparison.OrdinalIgnoreCase) && _networkPresentation is { } actors)
        {
            message = value.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["sector", var sector] && ushort.TryParse(sector, out var id)
                ? actors.Diagnostics.DescribeSectorActors(id) : actors.Diagnostics.DescribeNearbyActors();
            return true;
        }
        if (_networkPresentation is { } network &&
            (NetworkStatusEffectCheats.TryExecute(option, value, network.GameplayObjects, out message) ||
             NetworkGroundSymbolCheats.TryExecute(option, value, network, _assets, out message) ||
             NetworkCharacterCheats.TryExecute(option, value, _scene, network.World.Replicas, out message))) return true;
        if (PlayerEquipmentCheats.TryExecute(option, value, _player, out message)) return true;
        if (InventoryPanelCheats.TryExecute(option, value, _scene.EquipmentUi, out message)) return true;
        if (CombatArtPanelCheats.TryExecute(option, value, _scene.EquipmentUi, _scene.Hud!, out message)) return true;
        if (ActorPortraitCheats.TryExecute(option, value, _scene.Portraits, _assets, out message)) return true;
        if (_playerParticles.TrySetCheatOption(option, value, _camera.WorldCenter, out message)) return true;
        if (PlayerMovementCheats.TrySetOption(option, value, _camera, _inputController, out message)) return true;
        if (WorldFocusCheats.TrySetOption(option, value, _inputController, _doors, _camera,
                _scene.Indoor.ActiveGroup?.SurfaceLevel ?? 0, out message)) return true;
        if (TrySetNpcOverheads(option, value, out message)) return true;
        switch (option.ToLowerInvariant())
        {
            case "quest":
                var args = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                message = args.Length == 2 && int.TryParse(args[1], out var questNumber) && args[0] is "status" or "enter"
                    ? _doors.OfflineQuestStatus(questNumber, args[0] == "enter")
                    : "Use set quest <status|enter> <quest number>.";
                return true;
            case "quest-compass" when value.Equals("status", StringComparison.OrdinalIgnoreCase):
                message = _scene.MainQuestDirection is { } direction
                    ? $"Main quest compass tracking offset {direction.X:0.##},{direction.Y:0.##} tiles."
                    : "Main quest compass waiting for an active journal target.";
                return true;
            case "hud" when value.Equals("status", StringComparison.OrdinalIgnoreCase):
                message = $"bottom HUD {(_scene.Hud!.Layout is null ? "loading" : "ready")}; calendar {_worldLighting.DayFraction * 24:0.00}h; " +
                    $"level {_scene.EquipmentUi.Actor?.Progression.Level}; quick slots {_scene.Hud.Layout?.QuickSlots.HandSlots.Count}; " +
                    $"selected weapon {_scene.Hud.SelectedWeaponSlot}, combat art {_scene.Hud.SelectedCombatArtSlot}; inventory, options and map actions available";
                return true;
            case "hud" when Enum.TryParse<HudButton>(value, true, out var hudButton) && Enum.IsDefined(hudButton):
                _scene.Hud!.Activate(hudButton);
                message = $"bottom HUD {hudButton} action requested";
                return true;
            case "render-time" when value.Equals("live", StringComparison.OrdinalIgnoreCase):
                Renderer.SetOffscreenAnimationTime(float.NaN);
                message = "render animation clock resumed"; return true;
            case "render-time" when float.TryParse(value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var renderTime) &&
                    float.IsFinite(renderTime) && renderTime >= 0:
                Renderer.SetOffscreenAnimationTime(renderTime);
                message = $"render animation clock frozen at {renderTime:0.###} seconds"; return true;
            case "portals" when value.Equals("status", StringComparison.OrdinalIgnoreCase):
                foreach (var portal in _portalScript.Billboards)
                    EngineLog.WriteLine($"Portal billboard: world {portal.Position.X:0.###},{portal.Position.Y:0.###}; tile {portal.TileX},{portal.TileY}; {(portal.IsStartup ? "StartCode" : "FunkCode")}+0x{portal.ScriptOffset:X}; {portal.Variant}; unlit animated.");
                foreach (var trigger in _portalScript.Triggers.Where(t => t.HasPortalMapIcon))
                    EngineLog.WriteLine($"Portal trigger: {trigger.Name}; {trigger.MinimumX},{trigger.MinimumY}..{trigger.MaximumX},{trigger.MaximumY}; level {trigger.SurfaceLevel}; destination {trigger.Destination.X},{trigger.Destination.Y},{trigger.Destination.Z}.");
                message = $"default portals: {_portalScript.Billboards.Count} billboards, {_portalScript.Triggers.Count(t => t.HasPortalMapIcon)} marked triggers; {_portalScript.Triggers.Count} total script transitions";
                return true;
            case "transitions" when value.Equals("status", StringComparison.OrdinalIgnoreCase):
                foreach (var trigger in _portalScript.Triggers.Where(t =>
                    Math.Abs(t.MinimumX - _camera.WorldCenter.X) < 32 && Math.Abs(t.MinimumY - _camera.WorldCenter.Y) < 32))
                    EngineLog.WriteLine($"Nearby script transition: {trigger.Name}; {trigger.MinimumX},{trigger.MinimumY}..{trigger.MaximumX},{trigger.MaximumY}; level {trigger.SurfaceLevel}; target {trigger.Destination.X},{trigger.Destination.Y} level {trigger.Destination.Z}.");
                message = $"player {_camera.WorldCenter.X:0.##},{_camera.WorldCenter.Y:0.##}; surface {_scene.Indoor.ActiveGroup?.SurfaceLevel ?? 0}; group {_scene.Indoor.ActiveGroup?.Id.ToString() ?? "exterior"}; height {_scene.Debug.ActorTerrainHeight:0.###}";
                return true;
            case "footprints" when TryParseBoolean(value, out var footprintsEnabled):
                _footprints.Enabled = footprintsEnabled;
                _footprints.Clear();
                message = _footprints.Status;
                return true;
            case "footprints" when value.Equals("clear", StringComparison.OrdinalIgnoreCase):
                _footprints.Clear(); message = _footprints.Status; return true;
            case "footprints" when value.Equals("status", StringComparison.OrdinalIgnoreCase):
                message = _footprints.Status; return true;
            case "overlays" or "debug-overlay" when TryParseBoolean(value, out var overlaysVisible):
                _scene.Debug.OverlaysVisible = overlaysVisible;
                message = $"debug overlays {(overlaysVisible ? "visible" : "hidden")}";
                return true;
            case "debug-panel" or "panel" when TryParseBoolean(value, out var panelVisible):
                _scene.Debug.PanelVisible = panelVisible;
                message = $"ImGui debug panel {(panelVisible ? "visible" : "hidden")}";
                return true;
            case "indoor-paths" when TryParseBoolean(value, out var indoorPathsVisible):
                _scene.Debug.IndoorNavigationVisible = indoorPathsVisible;
                message = $"active floor navigation {(indoorPathsVisible ? "visible" : "hidden")}";
                return true;
            case "lighting" when TryParseLightingMode(value, out var lightingMode):
                _worldLighting.SetMode(lightingMode);
                message = $"world lighting set to {_worldLighting.DisplayName}";
                return true;
            case "stairs" or "stairs-tiles" when TryParseBoolean(value, out var gateTilesVisible):
                _scene.Debug.StairsMapVisible = gateTilesVisible;
                message = $"stairs and door tiles {(gateTilesVisible ? "visible" : "hidden")}";
                return true;
            case "blocked" or "blocked-tiles" when TryParseBoolean(value, out var blockedTilesVisible):
                _scene.Debug.BlockedAreasVisible = blockedTilesVisible;
                message = $"blocked tiles {(blockedTilesVisible ? "visible" : "hidden")}";
                return true;
            case "noclip" or "no-clip" when TryParseBoolean(value, out var noClipEnabled):
                SetNoClipEnabled(noClipEnabled);
                message = $"noclip {(noClipEnabled ? "enabled" : "disabled")}";
                return true;
            case "collision" when TryParseCollisionMode(value, out var collisionMode):
                SetCollisionMode(collisionMode);
                message = $"collision set to {collisionMode}";
                return true;
            case "tessellation" or "tess" or "vertices" when TryParseBoolean(value, out var topologyVisible):
                _scene.Debug.TerrainTopologyVisible = topologyVisible;
                message = topologyVisible
                    ? "terrain topology visible: cyan=perimeter, magenta=native top-bottom diagonal, yellow=vertices"
                    : "terrain topology hidden";
                return true;
            case "item-flags" or "item-flag" when TryParseItemGraphicFlags(value, out var itemFlags):
                _scene.Debug.VisibleItemGraphicFlags = itemFlags;
                message = $"Items.pak graphic flag overlay set to 0x{(ushort)itemFlags:X4}";
                return true;
            case "animation-workers" when int.TryParse(value, out var workers) && workers >= 1 && workers <= Environment.ProcessorCount:
                CharacterAnimationBatch.WorkerLimit = workers;
                message = $"character animation worker limit: {workers}; 1 selects serial evaluation";
                return true;
            case "skin-crowd" when int.TryParse(value, out var crowdCount) && crowdCount >= 0 && crowdCount <= 128:
                _debugCrowd.Count = crowdCount;
                message = $"independent animated debug instances: {crowdCount}";
                return true;
            case "character" when value.Equals("next", StringComparison.OrdinalIgnoreCase):
                _player.CycleModel();
                message = "loading next character";
                return true;
            case "character" when uint.TryParse(value, out var characterIndex) && _player.SelectModel(characterIndex):
                message = $"loading character {characterIndex}";
                return true;
            case "zoom" when float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var zoom) && float.IsFinite(zoom):
                _camera.CenterOnTile(_camera.WorldCenter.X, _camera.WorldCenter.Y, zoom);
                message = $"camera zoom set to {zoom}";
                return true;
            case "animation" when value.Equals("attack", StringComparison.OrdinalIgnoreCase):
                RequestPlayerCombat(new(false, _camera.WorldCenter + _camera.CharacterFacingUnitVector));
                message = _combatActions.Status;
                return true;
            case "facing" when float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                out var facingDegrees) && float.IsFinite(facingDegrees):
                var facingRadians = facingDegrees * (MathF.PI / 180.0f);
                _camera.RotateToward(new Vector2(MathF.Cos(facingRadians), MathF.Sin(facingRadians)));
                EngineLog.WriteLine($"Debug input: character facing set to {facingDegrees:F1} degrees.");
                message = $"character facing set to {facingDegrees:F1} degrees";
                return true;
            case "world-particle-step" when value.Equals("off", StringComparison.OrdinalIgnoreCase):
                _particles.SetFixedStep(null); message = "World particle step follows frame time"; return true;
            case "world-particle-step" when float.TryParse(value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var fixedParticleStep) && float.IsFinite(fixedParticleStep) && fixedParticleStep is >= 0 and <= .1f:
                _particles.SetFixedStep(fixedParticleStep); message = $"World particle fixed step {fixedParticleStep} seconds"; return true;
            case "particle-quality" when Enum.TryParse<SacredParticleQuality>(value, true, out var particleQuality) && Enum.IsDefined(particleQuality):
                _particles.SetQuality(particleQuality); message = $"World particle quality {particleQuality}"; return true;
            case "indoor-floor" when value.Equals("off", StringComparison.OrdinalIgnoreCase):
                _scene.Indoor.ActiveGroup = null; message = "Indoor floor override cleared"; return true;
            case "indoor-floor" when byte.TryParse(value, out var floorLevel):
                var floor = _worldStreamer.VisibleWorld.Sectors.SelectMany(s => s.IndoorTileGroups.Groups)
                    .FirstOrDefault(g => g.SurfaceLevel == floorLevel && g.TryGetLocalTile(
                        (int)MathF.Floor(_camera.WorldCenter.X), (int)MathF.Floor(_camera.WorldCenter.Y), out _, out _));
                if (floor is null) { message = "No decoded floor at the current tile and level"; return false; }
                _scene.Indoor.ActiveGroup = floor; message = $"Indoor floor override: {floor.Id}; level {floorLevel}"; return true;
            case "particles" when TryParseBoolean(value, out var particlesEnabled):
                _particles.Enabled = particlesEnabled;
                message = $"world particles {(particlesEnabled ? "enabled" : "disabled")}";
                return true;
            case "particle-simulation" when Enum.TryParse<ParticleSimulationMode>(value, true, out var simulation) && Enum.IsDefined(simulation):
                _particles.SetSimulationMode(simulation);
                message = $"particle simulation requested {_particles.SimulationMode}; selected {_particles.SelectedSimulationMode}";
                return true;
            case "door" when value.Equals("toggle", StringComparison.OrdinalIgnoreCase):
                var toggled = _doors.TryToggleAt(_camera.WorldCenter);
                message = toggled ? "nearest door interaction handled" : "no door within interaction distance";
                EngineLog.WriteLine($"Debug input: {message}.");
                return true;
            case "door-list":
                foreach (var door in _doors.DebugStates.OrderBy(d => Vector2.DistanceSquared(d.Position, _camera.WorldCenter)))
                    EngineLog.WriteLine($"Door state: static {door.Id}; trigger {door.Trigger}; world {door.Position.X:0.###},{door.Position.Y:0.###}; open {door.Open}; locked {door.Locked}.");
                foreach (var door in _doors.DebugDoors.OrderBy(d => Vector2.DistanceSquared(d.Position, _camera.WorldCenter)))
                    EngineLog.WriteLine($"Door playback: {door.Id}; world {door.Position.X.ToString("R", CultureInfo.InvariantCulture)},{door.Position.Y.ToString("R", CultureInfo.InvariantCulture)}; open {door.Playback.CanActivate}; close {door.Playback.CanReset}; pose {door.Playback.Pose?.Revision ?? 0}");
                message = "loaded door playback candidates listed";
                return true;
            default:
                message = "Unknown in-game option. Use overlays <on|off>, debug-panel <on|off>, lighting <day|night|cycle|black>, stairs <on|off>, blocked <on|off>, collision <walk|fly|noclip>, noclip <on|off>, tessellation <on|off>, particles <on|off>, particle-simulation <Auto|CpuSimd|CpuScalar|Gpu|GpuOnly>, item-flags <hex>, character <next|index>, zoom <0.25..3>, facing <degrees>, path <x>,<y>, door toggle, door-list show, or animation attack.";
                return false;
        }
    }

    private static bool TryParseCollisionMode(string value, out CollisionCheatMode mode) =>
        Enum.TryParse(value, ignoreCase: true, out mode);

    public SacredCamera Camera => _camera;
    public float CameraZoom => _camera.Zoom;

    public void OnActivated()
    {
        _window.Input.ClearTransientEvents();
        _scene.Hud!.Visible = !_scene.Debug.SuppressDebugReadout && _scene.EquipmentUi.Actor is not null;
        _inputController.OnActivated();
        _window.RequestFocus();
    }
    public void OnDeactivated()
    {
        _scene.EquipmentUi.SetOpen(false);
        _scene.EscapeMenu!.Close();
        _scene.Hud!.Visible = false;
        _hudInput.Cancel();
        _inputController.OnDeactivated();
        _window.SetHandCursor(false);
    }
    public void Update(float deltaSeconds)
    {
        if (_networkPresentation is { World.IsCurrentSession: true } network)
            deltaSeconds = network.World.Replicas.Session.SimulationSeconds(deltaSeconds);
        var input = _window.Input;
        _scene.NpcOverheads.ShowStates = _scene.NpcOverheads.ShowStatesOverride ?? (!input.UiWantsKeyboard && input.IsDown(VirtualKey.Alt));
        if (!_scene.EscapeMenu!.IsOpen && !input.UiWantsKeyboard)
        {
            if (_scene.EquipmentUi.Actor is not null && input.ConsumePressed(VirtualKey.I)) _scene.EquipmentUi.SetOpen(!_scene.EquipmentUi.IsOpen);
            if (_scene.EquipmentUi.IsOpen && input.ConsumePressed(VirtualKey.Escape))
                _scene.EquipmentUi.SetOpen(false);
        }
        var stageStart = FrameProfiler.Begin();
        if (_escapeMenu.Update()) { FrameProfiler.End(FrameStage.UiInput, stageStart); UpdatePausedNetworkMovement(deltaSeconds); return; }
        input.HudWantsMouse = false;
        _inventoryInput.Update();
        _hudInput.Update();
        _portraitInput.Update();
        FrameProfiler.End(FrameStage.UiInput, stageStart);
        if (_scene.EscapeMenu!.IsOpen) { UpdatePausedNetworkMovement(deltaSeconds); return; }
        if (_inputController.UpdateMapInput(deltaSeconds))
        {
            UpdatePausedNetworkMovement(deltaSeconds);
            return;
        }
        UpdateNetworkBinding(deltaSeconds);
        if (_networkPresentation is null)
        {
            stageStart = FrameProfiler.Begin();
            _player.CombatReady = _combatActions.InFightMode;
            UpdateLabResolutionTour(deltaSeconds);
            _inputController.Update(deltaSeconds);
            FrameProfiler.End(FrameStage.PlayerInput, stageStart);
            stageStart = FrameProfiler.Begin();
            _combatActions.Update(_player.CombatContext, deltaSeconds);
            _combatActions.UpdateAggro(_inputController.UpdateCreatureMarkers(deltaSeconds));
            _inputController.OfflineCombat?.UpdateReadouts(deltaSeconds);
            _inputController.OfflineCombat?.AddPlayerRing(_player.CombatContext, _combatActions.RingAlpha);
            FrameProfiler.End(FrameStage.Combat, stageStart);
        }
        else _combatActions.Reset();
        _scene.Hud!.DayFraction = _worldLighting.DayFraction;
        stageStart = FrameProfiler.Begin();
        _footprints.Update(deltaSeconds, _camera);
        FrameProfiler.End(FrameStage.Footprints, stageStart);
        Renderer.UpdateAutoRenderResolution(_camera.Zoom);
        stageStart = FrameProfiler.Begin();
        _doors.Update(PresentedWorld, _camera.WorldCenter, deltaSeconds, _scene.Indoor.ActiveGroup);
        if (_networkPresentation is null)
            _scene.MainQuestDirection = _doors.OfflineMainQuestTarget is { } target ? target - _camera.WorldCenter : null;
        _particles.ObjectSparkles.SetObjects(_doors.DroppedItemSparkles);
        _debugCrowd.Update(_scene, deltaSeconds);
        FrameProfiler.End(FrameStage.Doors, stageStart);
        if (_networkPresentation is null) _playerParticles.Update();
        stageStart = FrameProfiler.Begin();
        using (AnimationPerformance.Measure(AnimationCpuStage.Particles))
        _particles.Update(deltaSeconds, PresentedWorld, _scene.Indoor.ActiveGroup,
            _camera.WorldCenter, _playerParticles.SelfHeight);
        FrameProfiler.End(FrameStage.ParticleUpdate, stageStart);
        _scene.GpuParticlesEnabled = _particles.GpuEmissionEnabled || _particles.SelectedSimulationMode is ParticleSimulationMode.Gpu or ParticleSimulationMode.GpuOnly;
        _scene.GpuWorldEmitters = _particles.GpuEmitters;
        _scene.GpuParticleBatches = _particles.GpuBatches;
        stageStart = FrameProfiler.Begin();
        UpdateWeather(deltaSeconds);
        FrameProfiler.End(FrameStage.Weather, stageStart);
        UpdateRegionDisplayName();
    }

    private readonly VampiressHandGlow _vampiressHandGlow = new();

    public ValueTask RenderAsync(SceneRenderContext context)
    {
        var particles = _vampiressHandGlow.Collect(_scene.Models, _particles.Particles, _particles.Catalogue);
        return context.Renderer.RenderFrameAsync(
            _camera,
            PresentedWorld,
            _scene,
            particles,
            ReferenceEquals(particles, _particles.Particles) ? _particles.Revision : context.FrameId | (1UL << 63),
            context.VerticalSyncEnabled,
            context.FramePacingStatus,
            context.FrameId,
            context.CancellationToken);
    }

    public WorldPreloadRequest CreatePreloadRequest()
    {
        // The loading scene renders preload frames before this scene receives Update.
        // Select and request its initial world models here, so doors and containers
        // do not wait for the player to cross a sector boundary.
        _doors.Update(_worldStreamer.VisibleWorld, _camera.WorldCenter, 0.0f, _scene.Indoor.ActiveGroup);
        return new WorldPreloadRequest(_camera, _worldStreamer.VisibleWorld, _scene);
    }

    /// <summary>Starts sector streaming and the loading-screen-driven GPU upload pipeline.</summary>
    public Task StartWorldPreparation() =>
        _worldPreparationTask ??= Renderer.StartWorldPreparation();

    private void Bootstrap()
    {
        var startLocation = _saveState.LastLocation ?? new Vector2(
            _worldStreamer.StartSector.X * WorldStreamer.SectorTileCount + WorldStreamer.SectorTileCount * 0.5f,
            _worldStreamer.StartSector.Y * WorldStreamer.SectorTileCount + WorldStreamer.SectorTileCount * 0.5f);
        _worldStreamer.Update(startLocation);
        _camera.CenterOnTile(startLocation.X, startLocation.Y, 0.75f);
        _inputController.InitializeLocation(startLocation);
        UpdateRegionDisplayName();
        var zone = _scene.Indoor.ActiveGroup is null
            ? _worldStreamer.GetZone(_camera.WorldCenter)
            : WorldZone.Indoors;
        _worldLighting.Update(0.0f, _scene.Lighting, zone);
        _player.Initialize(_camera.WorldCenter);
    }

    private void UpdateRegionDisplayName()
    {
        var regionDisplayName = _regionNames?.GetDisplayName(_scene.Minimap.PlayerPosition ?? _camera.WorldCenter) ?? string.Empty;
        _scene.Minimap.RegionDisplayName = regionDisplayName;
        if (string.Equals(_lastRegionDisplayName, regionDisplayName, StringComparison.Ordinal))
            return;

        _lastRegionDisplayName = regionDisplayName;
        EngineLog.WriteLine($"Minimap region changed: {regionDisplayName}.");
    }

    private static bool TryParseLightingMode(string value, out WorldLightingMode mode)
    {
        mode = value.ToLowerInvariant() switch
        {
            "day" => WorldLightingMode.Day,
            "night" => WorldLightingMode.Night,
            "cycle" or "timed" => WorldLightingMode.TimedDayNightCycle,
            "black" or "pitchblack" => WorldLightingMode.PitchBlack,
            _ => default
        };
        return value.Equals("day", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("night", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("cycle", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("timed", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("black", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("pitchblack", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseBoolean(string value, out bool enabled)
    {
        enabled = value.Equals("on", StringComparison.OrdinalIgnoreCase) ||
                  value.Equals("true", StringComparison.OrdinalIgnoreCase);
        return enabled || value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseItemGraphicFlags(string value, out SacredItemGraphicFlags flags)
    {
        var digits = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        var parsed = ushort.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits);
        flags = (SacredItemGraphicFlags)bits;
        return parsed;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _combatActions.Reset();
        DisposeNetworkBinding();
        _window.SetHandCursor(false);
        _player.Dispose();
        _worldStreamer.Dispose();
        _assets.Dispose();
    }
}


