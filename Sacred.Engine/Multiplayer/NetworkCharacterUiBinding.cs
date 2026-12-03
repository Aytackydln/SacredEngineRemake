using System;
using System.Linq;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Inventory.Actors;
using Sacred.Inventory.Stats;
using Sacred.Network.Gameplay;

namespace Sacred.Engine.Multiplayer;

/// <summary>One local received loadout shared by the existing equipment, quick-slot and portrait views.</summary>
internal sealed class NetworkCharacterUiBinding(AssetManager assets, SceneState scene)
{
    private readonly GoldItemState?[] _items = new GoldItemState?[GoldCreatureStateLayout.EquipmentCount];
    private string? _appearance;
    private string? _bodyAppearance;
    private long _heroVersion = -1;
    private SacredGameActor? _actor;
    private GoldCreatureValuesState? _values;
    private SacredMovementSpeeds? _movement;
    private readonly NetworkQuickbarUiBinding _quickbar = new(assets, scene.Hud!);
    private readonly NetworkBackpackUiBinding _backpack = new(assets, scene.EquipmentUi);
    public (uint Offhand, uint MainHand)? StoredHands(GoldWorldReplica world, int slot) => _quickbar.StoredHands(world, slot);
    public void SelectWeapon(GoldWorldReplica world, int slot, int previousSlot, (uint Offhand, uint MainHand) previousHands) =>
        _quickbar.SelectWeapon(world, slot, previousSlot, previousHands);

    public void Update(GoldWorldReplica world)
    {
        if (!world.Objects.TryGetValue(world.LocalPlayerSlot, out var hero) || hero.Creature is null) return;
        _backpack.Update(world);
        var key = NetworkActorAppearance.Key(hero, world);
        var bodyKey = NetworkActorAppearance.BodyKey(hero, world);
        var rebuild = _actor is null || hero.InstanceVersion != _heroVersion || bodyKey != _bodyAppearance;
        var changed = false;
        var references = hero.Creature.EquipmentReferences;
        for (var index = 0; index < references.Length; index++)
        {
            var item = world.Objects.TryGetValue(references[index], out var equipment) ? equipment.Item : null;
            if (!ReferenceEquals(item, _items[index]))
            {
                changed = true;
                rebuild |= !NetworkActorAppearance.IsHandIndex(index);
            }
            _items[index] = item;
        }
        if (rebuild)
        {
            _actor = NetworkActorAppearance.Create(assets, hero, world);
            _bodyAppearance = bodyKey;
            _heroVersion = hero.InstanceVersion;
            _values = null;
            scene.EquipmentUi.Bind(_actor);
            scene.Portraits.BindPlayer(_actor);
            scene.Hud!.Visible = true;
            EngineLog.WriteLine($"Network character UI bound: ref {world.LocalPlayerSlot}; {_actor.EquipmentSlots.Count(slot => slot.Instance is not null)} received equipment instances; portrait and quick slots share the local actor.");
        }
        else if (changed || key != _appearance)
            NetworkActorAppearance.UpdateHands(assets, _actor!, hero, world);
        _appearance = key;
        if (_actor is not null && hero.Values is { } values && !ReferenceEquals(_values, values))
        {
            if (values.Level != 0)
            {
                if (values.IsFull) _actor.Progression.ImportNativeObjectValues(values.FullBlock08);
                _actor.Progression.ImportNativeProgression(values.Level, values.Experience, values.Gold, values.RemainingSkillPoints,
                    values.Block1C, values.Block24, values.Block2C, values.Byte58);
            }
            _values = values;
        }
        if (_actor is not null)
        {
            if (hero.Values is { MaximumHitPoints: > 0 } healthValues)
            {
                var maximum = healthValues.MaximumHitPoints;
                var current = Math.Clamp(hero.CurrentHitPoints ?? healthValues.CurrentHitPoints, 0, maximum);
                var health = _actor.Character.Health;
                if (health.CurrentHitPoints != current || health.MaximumHitPoints != maximum)
                    health.SetHitPoints(current, maximum);
            }
            _actor.SetMovementRuntime(hero.Creature.AnimationSpeedMultiplier, hero.BaseState.Flags, hero.Values?.Word148 ?? 0, hero.Creature.BehaviorFlags);
            if (scene.EquipmentUi.IsOpen)
                scene.EquipmentUi.ReportedAttackSpeedPercent = NetworkAttackSpeed.ResolveSheet(assets, world, hero, _actor);
            if (_actor.Movement is { } movement && _movement != movement)
            {
                _movement = movement;
                EngineLog.WriteLine($"Network movement speed calculated: {movement.Percent}%; walk {movement.Walk} native units/s ({movement.WalkTilesPerSecond:0.###} tiles/s), run {movement.Run} ({movement.RunTilesPerSecond:0.###} tiles/s); animation factor {_actor.LocomotionPlaybackSpeed:0.###} before motion multiplier; profile {_actor.Progression.MovementProfileSelector}.");
            }
        }
        if (_actor is not null) _quickbar.Update(world, _actor);
    }
}
