using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Weapon.Names;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.Engine.Assets;
using Sacred.GameplayHost.Scripting;
using Sacred.GameplayHost.World;
using Sacred.Inventory.Actors;
using Sacred.Inventory.Stats;
using Sacred.World;
using Sacred.World.Particles;

namespace Sacred.Engine.Scene.InGame;

/// <summary>Ordinary combat and threat detection for streamed authored creatures.</summary>
internal sealed partial class OfflineCreatureCombat(AssetManager assets, DoorSceneController creatures,
    WorldCreatureMarkerSystem markers, SacredCamera camera, Func<byte> surface, CombatTextSceneState combatText,
    uint difficulty)
{
    // Gold 0x4EFB21..0x4EFB31 accepts a nearby enemy at less than 500 world units.
    private const float NearbyEnemyRangeTiles = 500f / SacredSectorCoordinates.WorldUnitsPerTile;

    private readonly Dictionary<SceneModel, float> _enemyRingTimers = [];
    private readonly Dictionary<uint, OfflineCreatureVitals> _vitals = [];
    private readonly OfflineCreatureFightStats _stats = new(assets, difficulty);
    private readonly SacredRandomSequence _random = new(unchecked((uint)Environment.TickCount));
    private readonly List<CombatDamageText> _damage = [];
    internal OfflineBowProjectiles? Projectiles { get; init; }
    internal Func<SectorCoord, SectorEnvironmentLayout?>? SectorEnvironment { get; init; }
    private Attack? _pending;
    internal uint? PendingTargetReference => _pending?.Reference;
    private uint? _debugHover;
    internal string Status { get; private set; } = "No offline attack queued.";
    internal string Diagnostics
    {
        get
        {
            if (_pending is { } approach)
                return $"{Status} Player tile {camera.WorldCenter} approaching {Position(approach.Model)} (reach {approach.Reach}).";
            if (_debugHover is { } reference && markers.Markers.FirstOrDefault(marker => marker.Reference == reference) is { } hovered &&
                _vitals.TryGetValue(reference, out var vitals))
                return $"{Status} Hover {reference}, level {vitals.Level}, ring {hovered.HealthColor:X8}, HP {vitals.Current}/{vitals.Maximum}.";
            return Status;
        }
    }

    public void Cancel() => _pending = null;

    public void ClearPresentation()
    {
        Cancel();
        _enemyRingTimers.Clear();
        _debugHover = null;
        combatText.HoveredCreature = null;
        _damage.Clear();
        combatText.Damage = [];
        Projectiles?.Clear();
    }

    internal void DebugHover(uint? reference) => _debugHover = reference;
    internal void SetRandomSeed(uint seed) => _random.Reset(seed);

    internal IEnumerable<(GameplayWorldObject Creature, SceneModel Model)> Enemies(PlayerCombatContext hero) =>
        HostileCreatures(hero, towardHero: false);

    private IEnumerable<(GameplayWorldObject Creature, SceneModel Model)> HostileCreatures(
        PlayerCombatContext hero, bool towardHero)
    {
        if (hero.Actor.Progression.Template is not { } heroTemplate || assets.CreatureTemplates is not { } templates)
            yield break;

        var floor = surface();
        foreach (var (creature, model) in creatures.OfflineCreatures)
        {
            var placement = creature.Placement;
            if (placement.ScriptSurfaceLevel.GetValueOrDefault() != floor ||
                (_vitals.TryGetValue(creature.Reference, out var vitals) && vitals.Current <= 0) ||
                templates.ResolveTemplate(creature.Definition) is not { } template)
                continue;

            var behavior = placement.ScriptCreatureBehavior;
            var relation = WorldCreatureScriptControl.ResolveRelation(behavior, placement.ScriptCreatureAggression, (uint)template.Class);
            var heroClass = (uint)heroTemplate.Class;
            var hostile = towardHero
                ? SacredCreatureRelations.AreDefaultEnemies(relation, heroClass, behavior, 0)
                : SacredCreatureRelations.AreDefaultEnemies(heroClass, relation, 0, behavior);
            if (hostile) yield return (creature, model);
        }
    }

    internal uint? UpdateCreatureMarkers(PlayerCombatContext? hero, WorldCollisionResolver collision, Vector2? pointer,
        int width, int height, float seconds)
    {
        combatText.HoveredCreature = null;
        if (hero is not { } player)
        {
            _enemyRingTimers.Clear();
            markers.Markers = [];
            return null;
        }

        var enemies = HostileCreatures(player, towardHero: true).ToArray();
        var hovered = _debugHover is { } reference ? enemies.FirstOrDefault(entry => entry.Creature.Reference == reference)
            : pointer is { } screen ? Pick(Enemies(player), screen, width, height) : default;
        var hoverOnly = hovered.Model is not null && !enemies.Contains(hovered);
        var origin = camera.WorldCenter;
        var canBeThreatened = player.Actor.Character.Health.Fraction > 0;
        const float rangeSquared = NearbyEnemyRangeTiles * NearbyEnemyRangeTiles;
        var nearest = rangeSquared;
        uint? aggroSource = null;
        var result = new List<WorldCreatureMarker>();
        var remainingModels = new HashSet<SceneModel>();
        foreach (var (creature, model) in hoverOnly ? enemies.Append(hovered) : enemies)
        {
            var focused = ReferenceEquals(model, hovered.Model);
            var position = Position(model);
            var distance = Vector2.DistanceSquared(origin, position);
            var engaged = !(focused && hoverOnly) && canBeThreatened && distance < rangeSquared &&
                collision.HasClearFlightPath(position, origin);
            if (engaged && distance < nearest)
            {
                nearest = distance;
                aggroSource = creature.Reference;
            }

            var remaining = SacredCreatureHealthDisplay.Advance(_enemyRingTimers.GetValueOrDefault(model), seconds);
            if (engaged || focused)
                remaining = SacredCreatureHealthDisplay.Hover(remaining);
            var elite = creature.Placement.ScriptCreatureLevel == WorldCreatureScriptLevel.SpecialHealthRequestLevel;
            var questTarget = creatures.IsOfflineQuestTarget(creature);
            if (remaining <= 0 && !elite && !questTarget) continue;
            if (remaining > 0)
            {
                _enemyRingTimers[model] = remaining;
                remainingModels.Add(model);
            }
            var alpha = SacredCreatureHealthDisplay.Alpha(remaining) << 24;
            var vitals = FindVitals(creature, player.Actor.Progression.Level);
            var level = vitals?.Level ?? (ushort)1;
            var normalized = assets.CreatureBalance is { } levels
                ? SacredCreatureProgressionRules.BaseLevelForDifficulty(level, difficulty, levels) : level;
            var color = alpha | (assets.CreatureMarkerBalance?.LevelColor((int)normalized, player.Actor.Progression.Level) ?? 0x808080u);
            if (focused && vitals is not null)
                combatText.HoveredCreature = new(CreatureName(creature), vitals.Current, vitals.Maximum,
                    (ushort)normalized, vitals.Fight.Protection, color) { ClassName = vitals.ClassName };
            result.Add(new(creature.Reference, position,
                GameplayProjectileCoordinates.FromScene(new(0, 0, model.GroundPlaneZ)).Z,
                (creature.Definition.ModelDesc.BlockRadius is 0 ? 50 : creature.Definition.ModelDesc.BlockRadius) >> 1,
                vitals is not null ? (float)vitals.Current / vitals.Maximum : 1,
                color, (color & 0xFFFF0000) | 0xFF0000, remaining > 0, false, elite) { QuestTarget = questTarget });
        }
        foreach (var stale in _enemyRingTimers.Keys.Where(model => !remainingModels.Contains(model)).ToArray())
            _enemyRingTimers.Remove(stale);
        AddNonHostileQuestMarkers(result);
        markers.Markers = result;
        return aggroSource;
    }

    private string CreatureName(GameplayWorldObject creature)
    {
        if (creature.Placement.ScriptName is { } name && name.StartsWith("res:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var resource = WorldScriptResourceReference.Resolve(name, assets.Resources);
                var label = SacredEquipmentNameLookup.Resolve(assets.Resources, resource);
                if (!string.IsNullOrWhiteSpace(label)) return label;
            }
            catch (System.IO.InvalidDataException) { }
        }
        var fallback = SacredEquipmentNameLookup.Resolve(assets.Resources, creature.Definition.ModelDesc.ResourceId);
        return string.IsNullOrWhiteSpace(fallback) ? creature.Definition.ModelName : fallback;
    }

    public bool RequestPointer(PlayerCombatContext hero, Vector2 pointer, int width, int height,
        WorldCollisionResolver collision, Action<Vector2?> navigate)
    {
        var target = Pick(Enemies(hero), pointer, width, height);
        return target.Model is not null && Request(hero, target.Creature, target.Model, collision, navigate);
    }

    public bool RequestInPlace(PlayerCombatContext hero, Vector2 pointer, int width, int height,
        WorldCollisionResolver collision, Func<PlayerCombatRequest, bool>? play)
    {
        Cancel();
        var target = Pick(Enemies(hero), pointer, width, height);
        if (target.Model is null) return false;
        var attack = CreateAttack(hero, target.Creature, target.Model);
        return InReach(attack, camera.WorldCenter, collision) && StartAttack(attack, collision, play);
    }

    public bool RequestGroundAttack(PlayerCombatContext hero, Vector2 target, Func<PlayerCombatRequest, bool>? play)
    {
        if (hero.IsVampire || Projectiles is not { } projectiles || !hero.Actor.EquipmentSlots.Any(slot =>
                slot.Type is EquipmentSlotType.LeftHand or EquipmentSlotType.RightHand && slot.Equipment?.IsRangedAttackWeapon == true))
            return false;
        var floor = surface();
        projectiles.Prepare();
        return play?.Invoke(new PlayerCombatRequest(false, target)
        {
            Ranged = true,
            Contact = () => { if (surface() == floor) projectiles.ReleaseGround(hero, target, camera.CharacterFacingUnitVector, floor); }
        }) == true;
    }

    public bool RequestReference(PlayerCombatContext hero, uint reference, WorldCollisionResolver collision, Action<Vector2?> navigate)
    {
        var target = Enemies(hero).FirstOrDefault(entry => entry.Creature.Reference == reference);
        return target.Model is not null && Request(hero, target.Creature, target.Model, collision, navigate);
    }

    private Attack CreateAttack(PlayerCombatContext hero, GameplayWorldObject creature, SceneModel model)
    {
        var left = hero.Actor.EquipmentSlots.FirstOrDefault(slot => slot.Type == EquipmentSlotType.LeftHand)?.Equipment;
        var right = hero.Actor.EquipmentSlots.FirstOrDefault(slot => slot.Type == EquipmentSlotType.RightHand)?.Equipment;
        var ranged = !hero.IsVampire && (left?.IsRangedAttackWeapon == true || right?.IsRangedAttackWeapon == true);
        var stance = hero.IsVampire ? (ushort)0 : SacredAttackSpeedCalculator.WeaponStance(left, right);
        var targetArmed = creature.Placement.ScriptEquipmentTypes?.Any(type =>
            assets.Catalog.TryGetEquipmentDefinition(type, out var item) && item.UsageIdentifier != 0) == true;
        var reach = ranged ? 800 : (assets.MeleeReach?.Pair(PlayerCombatArtRules.CreatureType(assets, hero),
            stance != 0, creature.Placement.TypeId, targetArmed) ?? 130) + 30;
        return new(creature, model, reach, ranged, hero, surface());
    }

    private bool Request(PlayerCombatContext hero, GameplayWorldObject creature, SceneModel model,
        WorldCollisionResolver collision, Action<Vector2?> navigate)
    {
        var attack = CreateAttack(hero, creature, model);
        var (reach, ranged) = (attack.Reach, attack.Ranged);
        navigate(null);
        var target = Position(model);
        if (!InReach(attack, camera.WorldCenter, collision))
        {
            var path = new WorldClickPathFinder(collision);
            var angle = MathF.Atan2(camera.WorldCenter.Y - target.Y, camera.WorldCenter.X - target.X);
            var radius = (reach - (ranged ? 20 : 15)) / SacredSectorCoordinates.WorldUnitsPerTile;
            var found = false;
            // Start on the player's side, then try positions around the target.
            for (var step = 0; step < 16 && !found; step++)
            {
                var side = step % 2 == 0 ? step / 2 : -(step + 1) / 2;
                var direction = angle + side * MathF.Tau / 16;
                var candidate = target + new Vector2(MathF.Cos(direction), MathF.Sin(direction)) * radius;
                if (!collision.CanOccupy(candidate) || !InReach(attack, candidate, collision) ||
                    !path.TryFindRoute(camera.WorldCenter, candidate, camera.Zoom, out var route) ||
                    route.Count == 0 || !InReach(attack, route[^1], collision)) continue;
                navigate(route[^1]);
                found = true;
            }
            if (!found)
            {
                Report($"Offline attack target {creature.Reference} has no reachable {(ranged ? "firing" : "melee")} position.");
                return true;
            }
        }
        _pending = attack;
        Report($"Offline attack target {creature.Reference} selected at {target}; {(ranged ? "ranged" : "melee")}.");
        return true;
    }

    public void UpdateAttack(WorldCollisionResolver collision, bool hasRoute, Func<PlayerCombatRequest, bool>? attackRequested)
    {
        if (_pending is not { } attack) return;
        if (!IsPresent(attack))
        { Cancel(); return; }
        if (!InReach(attack, camera.WorldCenter, collision))
        {
            if (!hasRoute) { Cancel(); Report($"Offline attack approach to {attack.Reference} stopped before reaching range."); }
            return;
        }
        Cancel();
        StartAttack(attack, collision, attackRequested);
    }

    private bool StartAttack(Attack attack, WorldCollisionResolver collision, Func<PlayerCombatRequest, bool>? play)
    {
        if (attack.Ranged) Projectiles?.Prepare();
        if (play?.Invoke(new PlayerCombatRequest(false, Position(attack.Model))
            { Ranged = attack.Ranged, Contact = () => Contact(attack, collision) }) != true) return false;
        Report($"Offline attack {attack.Reference}: played one {(attack.Ranged ? "ranged" : "melee")} action.");
        return true;
    }

    private bool IsPresent(Attack attack) => attack.Surface == surface() &&
        (!_vitals.TryGetValue(attack.Reference, out var vitals) || vitals.Current > 0) &&
        creatures.OfflineCreatures.Any(entry => entry.Creature.Reference == attack.Reference &&
            ReferenceEquals(entry.Model, attack.Model));

    private void Contact(Attack attack, WorldCollisionResolver collision)
    {
        if (!IsPresent(attack) || !InReach(attack, camera.WorldCenter, collision))
        {
            Report($"Offline attack {attack.Reference}: target unavailable at contact.");
            return;
        }
        if (attack.Ranged)
            Projectiles?.Release(attack.Hero, attack.Model, attack.Surface,
                () => IsPresent(attack), () => Resolve(attack));
        else Resolve(attack);
    }

    private void Resolve(Attack attack)
    {
        if (assets.OrdinaryAttackBalance is not { } balance || _stats.Hero(attack.Hero) is not { } hero)
        { Report($"Offline attack {attack.Reference}: original fighting stats unavailable."); return; }
        if (FindVitals(attack.Creature, attack.Hero.Actor.Progression.Level) is not { } target)
        { Report($"Offline attack {attack.Reference}: original creature values unavailable."); return; }
        _enemyRingTimers[attack.Model] = SacredCreatureHealthDisplay.PlayerAttackSeconds;
        var result = SacredOrdinaryAttack.Resolve(hero, target.Fight,
            balance.ForHeroAttack(difficulty, attack.Hero.Actor.Progression.Level, target.Level, target.Special),
            target.Resistance, _random);
        if (result.Hit)
        {
            attack.Hero.Model.RecordVampireHit();
            target.Current = Math.Max(0, target.Current - result.Damage);
            _damage.Add(new(attack.Model, (ushort)Math.Min(result.Damage, ushort.MaxValue), 0));
            if (target.Current == 0)
            {
                creatures.KillOfflineCreature(attack.Creature, _random);
                creatures.NotifyOfflineCreatureDefeated(attack.Creature);
            }
        }
        Report($"Offline attack {attack.Reference}: {(result.Hit ? $"hit for {result.Damage}" : "miss")}; " +
            $"roll {result.Roll}/1000 at {result.Chance:P2}; target HP {target.Current}/{target.Maximum}.");
    }

    private OfflineCreatureVitals? FindVitals(GameplayWorldObject creature, ushort heroLevel)
    {
        if (_vitals.TryGetValue(creature.Reference, out var current)) return current;
        var template = assets.CreatureTemplates?.ResolveTemplate(creature.Definition);
        if (template is null) return null;
        var placement = creature.Placement;
        var sector = new SectorCoord(placement.TileWorldX / Sector.TileCount, placement.TileWorldY / Sector.TileCount);
        var environment = SectorEnvironment?.Invoke(sector);
        var levelInputs = new WorldCreatureAutomaticLevelInputs(heroLevel, [], 0, 0, 0,
            environment.HasValue, environment.HasValue, environment?.MonsterMinLevel ?? 0, environment?.MonsterMaxLevel ?? 0);
        // The offline world has no shared spawn RNG. Keep each authored actor's
        // level draw stable independently of hover order and the attack RNG.
        var levelRandom = new SacredRandomSequence(creature.Reference);
        if (_stats.Creature(creature, template, levelInputs, levelRandom.Next) is not { Health: > 0 } initial) return null;
        return _vitals[creature.Reference] = new(initial.Fight, initial.Health, initial.Level, initial.Resistance, initial.Special)
        {
            ClassName = SacredEquipmentNameLookup.Resolve(assets.Resources, template.HoverClassResource)
        };
    }

    public void UpdateReadouts(float seconds)
    {
        for (var index = _damage.Count - 1; index >= 0; index--)
        {
            var text = _damage[index];
            var age = text.AgeSeconds + seconds;
            if (age >= 1) _damage.RemoveAt(index);
            else _damage[index] = text with { AgeSeconds = age };
        }
        combatText.Damage = _damage;
    }

    public void AddPlayerRing(PlayerCombatContext? context, uint alpha)
    {
        if (context is not { } hero || alpha == 0 || hero.Actor.Character.Health.Fraction <= 0 ||
            assets.CreatureMarkerBalance is not { } tuning) return;
        var model = hero.Model;
        var opacity = alpha << 24;
        var radius = ((uint)model.GroundShadowRadius >> 1) * 3 / 2;
        markers.Markers = [.. markers.Markers, new(0, Position(model),
            GameplayProjectileCoordinates.FromScene(new(0, 0, model.GroundPlaneZ)).Z, radius,
            hero.Actor.Character.Health.Fraction, (tuning.PlayerHealthColor & 0xFFFFFFu) | opacity,
            (tuning.PlayerBorderColor & 0xFFFFFFu) | opacity, true, false, false)];
    }

    private static bool InReach(Attack attack, Vector2 origin, WorldCollisionResolver collision)
    {
        var target = Position(attack.Model);
        var distance = MathF.Round(Vector2.Distance(origin, target) * SacredSectorCoordinates.WorldUnitsPerTile);
        return distance <= attack.Reach && (attack.Ranged ? collision.HasClearFlightPath(origin, target) : collision.CanMoveDirectly(origin, target));
    }

    private (GameplayWorldObject Creature, SceneModel Model) Pick(
        IEnumerable<(GameplayWorldObject Creature, SceneModel Model)> candidates, Vector2 screen, int width, int height)
    {
        (GameplayWorldObject Creature, SceneModel Model) selected = default;
        var best = float.PositiveInfinity;
        foreach (var candidate in candidates)
            if (CreaturePointerPicker.TryScore(candidate.Model, candidate.Creature.Placement.TypeId, assets.CreatureSelection,
                camera, screen, width, height, out var score) && score < best)
                (selected, best) = (candidate, score);
        return selected;
    }

    private void Report(string message) { Status = message; EngineLog.WriteLine(message); }
    private static Vector2 Position(SceneModel model) => new(model.Position.X, model.Position.Y);
    private sealed record Attack(GameplayWorldObject Creature, SceneModel Model, int Reach, bool Ranged,
        PlayerCombatContext Hero, byte Surface)
    {
        public uint Reference => Creature.Reference;
    }

    private sealed record OfflineCreatureVitals(SacredAttackValues Fight, int Maximum, ushort Level, Vector4 Resistance, bool Special)
    {
        public int Current { get; set; } = Maximum;
        public string ClassName { get; init; } = "";
    }
}
