using System;
using System.Numerics;
using System.Collections.Generic;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;
using Sacred.Core.Runtime;
using Sacred.Engine.Scene.InGame;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkCreatureTargeting(SacredNetworkWorldBinding world, AssetManager assets,
    IReadOnlyDictionary<uint, NetworkActorModelEntry> actors, NetworkCreatureDeathConsumer deaths)
{
    private uint? _hoveredCreature;
    private uint? _pointedCreature;
    private SceneModel? _highlightedEnemy;
    public Func<Vector2, Vector2, bool>? HasClearThreatPath { get; set; }
    private (uint Reference, long Instance)? _attackTarget;
    public bool DebugHealthHoverEnabled { get; set; }
    public uint? DebugHealthHover { get; set; }
    public Vector2? DebugCreaturePointer { get; set; }
    public void UpdateCreatureHover(SacredCamera camera, Vector2 pointer, int width, int height, bool enabled)
    {
        _pointedCreature = null;
        _hoveredCreature = DebugHealthHoverEnabled ? DebugHealthHover : null;
        if (!enabled) return;
        var best = float.PositiveInfinity;
        var playerSlot = world.PlayerSlot;
        var objects = world.Replicas.Objects;
        if (!objects.TryGetValue(playerSlot, out var hero)) return;
        foreach (var (reference, entry) in actors)
            if (reference != playerSlot && objects.TryGetValue(reference, out var current) &&
                current.InstanceVersion == entry.Actor.InstanceVersion && current.BaseState.Surface == hero.BaseState.Surface &&
                !current.IsDead && !deaths.IsHidden(current) &&
                (current.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 &&
                CreaturePointerPicker.TryScore(entry.Actor.Model, current.BaseState.ObjectType, assets.CreatureSelection,
                    camera, pointer, width, height, out var score) && score < best)
            { _pointedCreature = reference; best = score; }
        if (!DebugHealthHoverEnabled && _pointedCreature is { } pointed) _hoveredCreature = pointed;
    }

    public GoldReplicatedObject? AttackTarget => _attackTarget is { } target &&
        ResolveAttackTarget(target.Reference) is { } current && current.InstanceVersion == target.Instance ? current : null;

    public string AttackTargetStatus => AttackTarget is { } target
        ? $"Selected hostile creature {target.BaseState.ObjectReference}."
        : "No hostile creature selected for attack.";

    public GoldReplicatedObject? SelectAttackTarget(uint reference)
    {
        var target = ResolveAttackTarget(reference);
        (uint Reference, long Instance)? selection = target is null ? null : (reference, target.InstanceVersion);
        if (_attackTarget != selection)
        {
            _attackTarget = selection;
            EngineLog.WriteLine($"Network input: {AttackTargetStatus}");
        }
        return target;
    }

    public GoldReplicatedObject? SelectNearestAttackTarget()
    {
        var origin = world.LocalPosition;
        var best = float.PositiveInfinity;
        uint reference = 0;
        foreach (var candidate in actors.Keys)
        {
            if (candidate <= 16 || ResolveAttackTarget(candidate) is not { } target) continue;
            var distance = Vector2.DistanceSquared(origin, SacredNetworkPosition.ToTiles(target.BaseState));
            if (distance >= best) continue;
            best = distance;
            reference = candidate;
        }
        return SelectAttackTarget(reference);
    }

    public GoldReplicatedObject? SelectPointedAttackTarget(SacredCamera camera, Vector2 pointer, int width, int height)
    {
        UpdateCreatureHover(camera, pointer, width, height, enabled: true);
        return SelectAttackTarget(_pointedCreature.GetValueOrDefault());
    }

    public bool HasRangedWeapon()
    {
        if (world.LocalHero.Creature is not { } hero) return false;
        return IsRanged(hero.EquipmentReferences[GoldCreatureStateLayout.LeftHandEquipmentIndex]) ||
               IsRanged(hero.EquipmentReferences[GoldCreatureStateLayout.RightHandEquipmentIndex]);

        bool IsRanged(uint reference) => world.Replicas.Objects.TryGetValue(reference, out var equipped) &&
            equipped.Item is not null && (equipped.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 &&
            assets.Catalog.TryGetEquipmentDefinition(equipped.BaseState.ObjectType, out var definition) &&
            !definition.IsAppearanceFallback && definition.IsRangedAttackWeapon;
    }

    public GoldReplicatedObject? ResolveAttackTarget(uint reference)
    {
        if (!world.IsCurrentSession || world.Replicas.Session.IsPaused == true ||
            !world.Replicas.Objects.TryGetValue(world.PlayerSlot, out var hero) || hero.IsDead ||
            hero.Creature is not { IsSleeping: false } || hero.BaseState.Owner != world.PlayerSlot ||
            !world.CanNavigateSector(hero.BaseState.Sector) ||
            !world.Replicas.Objects.TryGetValue(reference, out var target) || target.Creature is null || target.IsDead ||
            (target.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 || deaths.IsHidden(target) ||
            target.BaseState.Surface != hero.BaseState.Surface || !world.CanNavigateSector(target.BaseState.Sector) ||
            !SacredNetworkCreatureRelations.AreEnemies(world.Replicas, hero, target)) return null;
        return target;
    }

    public uint? HoveredCreature => _hoveredCreature;

    public void ClearInvalidSelection()
    {
        if (!_attackTarget.HasValue || AttackTarget is not null) return;
        _attackTarget = null;
        EngineLog.WriteLine("Network attack target cleared because the actor or target is no longer eligible.");
    }

    public void ClearHighlight()
    {
        if (_highlightedEnemy is not null) _highlightedEnemy.IsFocused = false;
    }

    public bool HasNearbyThreat(IReadOnlyList<GoldReplicatedObject> creatures)
    {
        var hero = world.LocalHero;
        if (hero.IsDead || hero.Creature is not { IsSleeping: false } || HasClearThreatPath is not { } clearPath)
            return false;
        var position = SacredNetworkPosition.ToTiles(hero.BaseState);
        const float range = 500f / SacredNetworkPosition.NativeUnitsPerTile; // Gold 0x4EFB21.
        foreach (var other in creatures)
        {
            if (other.IsDead || other.BaseState.Surface != hero.BaseState.Surface ||
                (other.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0) continue;
            var source = SacredNetworkPosition.ToTiles(other.BaseState);
            if (Vector2.DistanceSquared(position, source) < range * range &&
                SacredNetworkCreatureRelations.AreEnemies(world.Replicas, other, hero) && clearPath(source, position))
                return true;
        }
        return false;
    }

    public void UpdateEnemyHighlight()
    {
        var replicas = world.Replicas;
        var hero = world.LocalHero;
        var focused = _hoveredCreature is { } reference && actors.TryGetValue(reference, out var entry) &&
            replicas.Objects.TryGetValue(reference, out var actor) && actor.InstanceVersion == entry.Actor.InstanceVersion &&
            actor.BaseState.Surface == hero.BaseState.Surface && !actor.IsDead &&
            (actor.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 &&
            SacredNetworkCreatureRelations.AreEnemies(replicas, hero, actor) ? entry.Actor.Model : null;
        if (ReferenceEquals(_highlightedEnemy, focused)) return;
        if (_highlightedEnemy is not null) _highlightedEnemy.IsFocused = false;
        _highlightedEnemy = focused;
        if (focused is not null) focused.IsFocused = true;
    }
}
