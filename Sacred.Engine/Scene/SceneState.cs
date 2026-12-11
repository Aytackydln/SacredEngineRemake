using System;
using System.Collections.Generic;
using System.Numerics;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.Core.World.Pathing;
using Sacred.Core.World.Sector;
using Sacred.Engine.Rendering;
using Sacred.Granny.Animation;
using Sacred.Granny.Meshes;
using Sacred.UI.Character;
using Sacred.UI.Hud;
using Sacred.UI.Inventory;
using Sacred.UI.Menus;
using Sacred.World.Particles;

namespace Sacred.Engine.Scene;

public sealed class SceneState
{
    public NpcOverheadSceneState NpcOverheads { get; } = new();
    public CombatTextSceneState CombatText { get; } = new();
    internal IReadOnlyList<AllyHudEntry> Allies { get; set; } = [];
    public BottomHudState? Hud { get; set; }
    internal Vector2? MainQuestDirection { get; set; }
    public EquipmentUiState EquipmentUi { get; } = new();
    public ActorPortraitPanelState Portraits { get; } = new();
    public EscapeMenuState? EscapeMenu { get; set; }
    private readonly List<SceneModel> _models = new(capacity: 32);
    private IReadOnlyList<SceneModel> _worldModels = Array.Empty<SceneModel>();
    private IReadOnlyList<SceneModel> _replicatedModels = Array.Empty<SceneModel>();
    private IReadOnlyList<SceneModel> _combatProjectileModels = Array.Empty<SceneModel>();

    public bool GpuParticlesEnabled { get; set; }
    public IReadOnlyList<TerrainStaticSprite> FootprintSprites { get; set; } = Array.Empty<TerrainStaticSprite>();
    public ulong FootprintRevision { get; set; }
    public IReadOnlyList<WorldGpuEmitter> GpuWorldEmitters { get; set; } = Array.Empty<WorldGpuEmitter>();
    public IReadOnlyList<WorldGpuParticleBatch> GpuParticleBatches { get; set; } = Array.Empty<WorldGpuParticleBatch>();
    public IReadOnlyList<WorldParticle> CpuParticleInputs { get; set; } = Array.Empty<WorldParticle>();

    public IReadOnlyList<SceneModel> Models => _models;
    public SceneLighting Lighting { get; } = new();
    public SceneWeather Weather { get; } = new();
    public SceneDebugState Debug { get; } = new();
    public IndoorSceneState Indoor { get; } = new();
    public MinimapOverlayState Minimap { get; } = new();

    /// <summary>Changes only when model geometry or material bindings change.</summary>
    public ulong ModelSetRevision { get; private set; }

    public void AddModel(SceneModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _models.Add(model);
        ModelSetRevision++;
    }

    /// <summary>Clears an offline scene without reserving a player slot.</summary>
    public void ClearModels()
    {
        _worldModels = Array.Empty<SceneModel>(); _replicatedModels = Array.Empty<SceneModel>();
        _combatProjectileModels = Array.Empty<SceneModel>();
        _models.Clear();
        ModelSetRevision++;
    }

    public void SetModel(int index, SceneModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _models[index] = model;
        ModelSetRevision++;
    }

    public void SetModelMesh(int index, Mesh mesh)
    {
        if (_models[index].SetMesh(mesh))
            ModelSetRevision++;
    }

    public void SetModelAnimation(int index, GrnAnimatedMesh animation)
    {
        if (_models[index].SetAnimatedMesh(animation)) ModelSetRevision++;
    }

    public void SetModelGeometry(int index, SceneModelGeometry geometry)
    {
        if (_models[index].SetGeometry(geometry)) ModelSetRevision++;
    }

    /// <summary>
    /// Replaces model-backed world scenery while retaining the player at index zero.
    /// The player controller relies on that stable slot for animation updates.
    /// </summary>
    public void SetWorldModels(IReadOnlyList<SceneModel> models)
    {
        _worldModels = models;
        if (_replicatedModels.Count != 0 || _combatProjectileModels.Count != 0)
        {
            var combined = new List<SceneModel>(models.Count + _replicatedModels.Count + _combatProjectileModels.Count);
            combined.AddRange(models);
            combined.AddRange(_replicatedModels);
            combined.AddRange(_combatProjectileModels);
            models = combined;
        }
        if (_models.Count == 0)
            throw new InvalidOperationException("World models require the player model to be initialized first.");

        if (_models.Count - 1 == models.Count)
        {
            var matches = true;
            for (var index = 0; index < models.Count; index++)
            {
                if (ReferenceEquals(_models[index + 1], models[index]))
                    continue;

                matches = false;
                break;
            }

            if (matches)
                return;
        }

        _models.RemoveRange(1, _models.Count - 1);
        for (var index = 0; index < models.Count; index++)
            _models.Add(models[index]);
        ModelSetRevision++;
    }

    public void SetReplicatedModels(IReadOnlyList<SceneModel> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        if (ReferenceEquals(_replicatedModels, models)) return;
        _replicatedModels = models;
        SetWorldModels(_worldModels);
    }

    internal void SetCombatProjectileModels(IReadOnlyList<SceneModel> models)
    {
        _combatProjectileModels = models;
        SetWorldModels(_worldModels);
    }
}

public sealed class IndoorSceneState
{
    public IndoorTileGroup? ActiveGroup { get; internal set; }
}

public sealed class MinimapOverlayState
{
    private bool _inputVisible;
    internal bool InputVisible => _inputVisible;
    internal bool CheatVisible { get; set; }
    public bool IsVisible { get => _inputVisible || CheatVisible; internal set => _inputVisible = value; }
    public string DifficultyDisplayName { get; set; } = string.Empty;
    public string RegionDisplayName { get; set; } = string.Empty;
    internal Vector2? PlayerPosition { get; set; }
}

public sealed class SceneDebugState
{
    public bool OverlaysVisible { get; set; } = true;
    public bool SuppressDebugReadout { get; set; }
    public bool PanelVisible { get; set; }
    public bool StairsMapVisible { get; set; }
    public bool BlockedAreasVisible { get; set; }
    public bool IndoorNavigationVisible { get; set; }
    public bool TerrainTopologyVisible { get; set; }
    public bool TileCoordinatesVisible { get; set; }
    public WorldPathFlags VisiblePathFlags { get; set; }
    public WldxTileFlags VisibleTileFlags { get; set; }
    public WldxTerrainSurface VisibleSurfaceFlags { get; set; }
    public SectorEnvironmentFlags VisibleSectorFlags { get; set; }
    public StaticObjectFlags VisibleStaticObjectFlags { get; set; }
    public SacredItemGraphicFlags VisibleItemGraphicFlags { get; set; }
    public int ItemDescriptorByteOffset { get; set; }
    public byte VisibleItemDescriptorByteBits { get; set; }
    public byte ItemDescriptorByteMatchValue { get; set; }
    public bool ItemDescriptorByteMatchEnabled { get; set; }
    public bool ItemDescriptorByteValuesVisible { get; set; }
    public bool MovementFlagTilesVisible { get; set; }
    public bool EntranceTilesVisible { get; set; }
    public bool TerrainSurfacesVisible { get; set; }
    public bool VisualElevationVisible { get; set; }
    public bool GameplayElevationVisible { get; set; }
    public bool BakedLightingVisible { get; set; }
    public bool SectorBoundsVisible { get; set; }
    public bool WorldLightBoundsVisible { get; set; }
    public bool StaticSpriteBoundsVisible { get; set; }
    /// <summary>Shows each rendered 3D model's name and transform anchor in the world overlay.</summary>
    public bool ModelNamesVisible { get; set; }
    public uint? HoveredStaticObjectId { get; set; }
    public float ActorTerrainHeight { get; set; }
}

public sealed class SceneLighting
{
    public Vector3 DirectionToLight { get; set; } = Vector3.UnitZ;
    public Vector3 DirectionToSun { get; set; } = Vector3.UnitZ;
    public Vector3 LightColor { get; set; } = new(1.0f, 0.93f, 0.82f);
    public Vector3 AmbientColor { get; set; } = new(0.76f, 0.84f, 1.0f);
    public float AmbientIntensity { get; set; } = 0.28f;
    public float DiffuseIntensity { get; set; } = 0.85f;
    public float SpecularIntensity { get; set; } = 0.14f;
    public float Shininess { get; set; } = 24.0f;
    public Vector3 WorldSurfaceAmbientColour { get; set; } = Vector3.One;
    public float NightBlend { get; set; }
    public float PlayerLightDiameter { get; set; }
    public Vector3 PlayerLightColour { get; set; } = Vector3.One;
    public float PlayerLightOpacity { get; set; } = 0.35f;
    /// <summary>Normalized solar elevation: zero at/below the horizon and one at noon.</summary>
    public float SunHeight { get; set; } = 1.0f;
    /// <summary>Solar shadow opacity used by objects on the outdoor surface.</summary>
    public float OutdoorShadowOpacity { get; set; } = 1f;
    /// <summary>Contact-shadow opacity used by objects on the active indoor surface.</summary>
    public float IndoorShadowOpacity { get; set; }
    public float ShadowOpacity { get; set; } = 1f;
    public SceneShadowMode ShadowMode { get; set; } = SceneShadowMode.Directional;
}

public enum SceneShadowMode
{
    None,
    Directional,
    SoftContact,
}
