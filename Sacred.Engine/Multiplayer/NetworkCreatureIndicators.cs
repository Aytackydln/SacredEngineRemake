using System.Linq;
using System.Collections.Generic;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;
using Sacred.Core.Pak.Weapon.Names;
using Sacred.Core.Runtime;
using Sacred.GameplayHost.World;
using Sacred.World;
using Sacred.World.Particles;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkCreatureIndicators(SacredNetworkWorldBinding world, AssetManager assets, SceneState scene,
    IReadOnlyDictionary<uint, NetworkActorModelEntry> actors)
{
    private readonly SacredNetworkCreatureMarkers _markers = new();
    private readonly NetworkEnemyProtection _enemyProtection = new();
    private readonly List<WorldCreatureMarkerActor> _markerActors = [];

    public IReadOnlyList<WorldCreatureMarker> Markers => _markers.Markers;

    public void Update(uint? hoveredCreature, float seconds)
    {
        if (assets.CreatureMarkerBalance is { } markerTuning && assets.CreatureBalance is { } levelTuning)
            _markers.Update(world.Replicas, world.PlayerSlot, CollectMarkerActors(hoveredCreature),
                markerTuning, levelTuning, world.Replicas.Session.Difficulty, seconds);
        UpdateEnemyReadout(hoveredCreature);
    }

    private List<WorldCreatureMarkerActor> CollectMarkerActors(uint? hoveredCreature)
    {
        var result = _markerActors;
        result.Clear();
        var replicas = world.Replicas;
        var target = NetworkMainQuestCompass.CreatureTarget(replicas);
        foreach (var entry in actors)
        {
            var current = replicas.Objects.GetValueOrDefault(entry.Key);
            if (current is null || current.InstanceVersion != entry.Value.Actor.InstanceVersion ||
                assets.Catalog.GetItem(current.BaseState.ObjectType) is not { } item) continue;
            var model = entry.Value.Actor.Model;
            result.Add(new WorldCreatureMarkerActor(current,
                GameplayProjectileCoordinates.ToTiles(GameplayProjectileCoordinates.FromScene(model.RenderPosition)),
                // Match the interpolated actor's ground height, rather than the packet's path endpoint.
                GameplayProjectileCoordinates.FromScene(new(0, 0, model.GroundPlaneZ)).Z,
                  item.ModelDesc.BlockRadius, hoveredCreature == entry.Key)
              {
                  QuestTarget = target == entry.Key,
                  CombatReady = entry.Value.Actor.CombatReady
              });
        }
        return result;
    }

    private void UpdateEnemyReadout(uint? hoveredCreature)
    {
        scene.CombatText.HoveredCreature = null;
        if (hoveredCreature is not { } target || target == world.PlayerSlot ||
            _markers.Markers.FirstOrDefault(entry => entry.ShowHealth && entry.Reference == target) is not { } marker ||
            !world.Replicas.Objects.TryGetValue(target, out var actor) ||
            actor.Values is not { MaximumHitPoints: > 0 } values ||
            assets.Catalog.GetItem(actor.BaseState.ObjectType) is not { } item) return;

        var replicas = world.Replicas;
        var template = assets.CreatureTemplates?.ResolveTemplate(item);
        var name = SacredEquipmentNameLookup.Resolve(assets.Resources, actor.BaseState.ScriptResourceId);
        if (string.IsNullOrWhiteSpace(name))
            name = SacredEquipmentNameLookup.Resolve(assets.Resources, item.ModelDesc.ResourceId);
        if (string.IsNullOrWhiteSpace(name)) name = item.ModelName;
        var level = assets.CreatureBalance is { } levels
            ? SacredCreatureProgressionRules.BaseLevelForDifficulty(values.Level, replicas.Session.Difficulty, levels) : values.Level;
        scene.CombatText.HoveredCreature = new(name, actor.CurrentHitPoints ?? values.CurrentHitPoints,
            values.MaximumHitPoints, (ushort)level, _enemyProtection.Resolve(assets, replicas, actor, values, template),
            marker.HealthColor)
        {
            ClassName = SacredEquipmentNameLookup.Resolve(assets.Resources, template?.HoverClassResource ?? 0)
        };
    }
}
