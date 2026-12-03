using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Weapon.Names;
using Sacred.Core.Runtime;
using Sacred.Engine.Animation;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.GameplayHost.World;
using Sacred.Network.Gameplay;
using Sacred.Particles;
using Sacred.World;
using Sacred.World.Networking;
using Sacred.World.Particles;

namespace Sacred.Engine.Multiplayer;

/// <summary>Independent equipped, animated actors resolved from received references and original archives.</summary>
internal sealed class NetworkScenePresentation : IDisposable
{
    private readonly AssetManager _assets;
    private readonly SceneState _scene;
    private readonly NetworkCharacterUiBinding _characterUi;
    private readonly NetworkCombatPresentation _combat = new();
    private readonly NetworkCreatureAnimationConsumer _creatureAnimations = new();
    private readonly NetworkHitReactionConsumer _hitReactions = new();
    private readonly NetworkCreatureDeathConsumer _deaths = new();
    private readonly NetworkWorldTextPresentation _worldText = new();
    private readonly NetworkHudPresentation _hudNotices = new();
    private readonly SacredNetworkCreatureMarkers _markers = new();
    private readonly NetworkEnemyProtection _enemyProtection = new();
    private readonly WorldMeleeDeflectionPrediction _meleeDeflections = new();
    public void UpdateMeleeDeflections(float seconds, WorldCombatDeflectionSystem effects) =>
        _meleeDeflections.Update(World.Replicas, World.Replicas.Session.SimulationSeconds(seconds),
            subject => World.IsSectorInitialized(subject.BaseState.Sector) ? FxActor(subject) : null,
            attack => _actors.TryGetValue(attack.ObjectReference, out var entry) ? entry.Actor.MeleeImpactTime(attack) : null,
            effects.EmitPredicted);
    public IReadOnlyList<WorldCreatureMarker> GroundMarkers => _markers.Markers;
    public WorldReceivedFxSystem? DeathEffects { get; init; }
    public SacredParticleQuality ParticleQuality { get; set; } = SacredParticleQuality.High;
    private uint? _hoveredCreature;
    private uint? _pointedCreature;
    private SceneModel? _highlightedEnemy;
    internal Func<Vector2, Vector2, bool>? HasClearThreatPath { get; init; }
    private (uint Reference, long Instance)? _attackTarget;
    internal bool DebugHealthHoverEnabled { get; set; }
    internal uint? DebugHealthHover { get; set; }
    internal Vector2? DebugCreaturePointer { get; set; }
    public void UpdateCreatureHover(SacredCamera camera, Vector2 pointer, int width, int height, bool enabled)
    {
        _pointedCreature = null;
        _hoveredCreature = DebugHealthHoverEnabled ? DebugHealthHover : null;
        if (!enabled) return;
        var best = float.PositiveInfinity;
        var playerSlot = World.PlayerSlot;
        var objects = World.Replicas.Objects;
        if (!objects.TryGetValue(playerSlot, out var hero)) return;
        foreach (var (reference, entry) in _actors)
            if (reference != playerSlot && objects.TryGetValue(reference, out var current) &&
                current.InstanceVersion == entry.Actor.InstanceVersion && current.BaseState.Surface == hero.BaseState.Surface &&
                !current.IsDead && !_deaths.IsHidden(current) &&
                (current.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 &&
                CreaturePointerPicker.TryScore(entry.Actor.Model, current.BaseState.ObjectType, _assets.CreatureSelection,
                    camera, pointer, width, height, out var score) && score < best)
            { _pointedCreature = reference; best = score; }
        if (!DebugHealthHoverEnabled && _pointedCreature is { } pointed) _hoveredCreature = pointed;
    }

    internal GoldReplicatedObject? AttackTarget => _attackTarget is { } target &&
        ResolveAttackTarget(target.Reference) is { } current && current.InstanceVersion == target.Instance ? current : null;

    internal string AttackTargetStatus => AttackTarget is { } target
        ? $"Selected hostile creature {target.BaseState.ObjectReference}."
        : "No hostile creature selected for attack.";

    internal GoldReplicatedObject? SelectAttackTarget(uint reference)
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

    internal GoldReplicatedObject? SelectNearestAttackTarget()
    {
        var origin = World.LocalPosition;
        var best = float.PositiveInfinity;
        uint reference = 0;
        foreach (var candidate in _actors.Keys)
        {
            if (candidate <= 16 || ResolveAttackTarget(candidate) is not { } target) continue;
            var distance = Vector2.DistanceSquared(origin, SacredNetworkPosition.ToTiles(target.BaseState));
            if (distance >= best) continue;
            best = distance;
            reference = candidate;
        }
        return SelectAttackTarget(reference);
    }

    internal GoldReplicatedObject? SelectPointedAttackTarget(SacredCamera camera, Vector2 pointer, int width, int height)
    {
        UpdateCreatureHover(camera, pointer, width, height, enabled: true);
        return SelectAttackTarget(_pointedCreature.GetValueOrDefault());
    }

    internal bool HasRangedWeapon()
    {
        if (World.LocalHero.Creature is not { } hero) return false;
        return IsRanged(hero.EquipmentReferences[GoldCreatureStateLayout.LeftHandEquipmentIndex]) ||
               IsRanged(hero.EquipmentReferences[GoldCreatureStateLayout.RightHandEquipmentIndex]);

        bool IsRanged(uint reference) => World.Replicas.Objects.TryGetValue(reference, out var equipped) &&
            equipped.Item is not null && (equipped.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 &&
            _assets.TryGetEquipmentDefinition(equipped.BaseState.ObjectType, out var definition) &&
            !definition.IsAppearanceFallback && definition.IsRangedAttackWeapon;
    }

    internal GoldReplicatedObject? ResolveAttackTarget(uint reference)
    {
        if (!World.IsCurrentSession || World.Replicas.Session.IsPaused == true ||
            !World.Replicas.Objects.TryGetValue(World.PlayerSlot, out var hero) || hero.IsDead ||
            hero.Creature is not { IsSleeping: false } || hero.BaseState.Owner != World.PlayerSlot ||
            !World.CanNavigateSector(hero.BaseState.Sector) ||
            !World.Replicas.Objects.TryGetValue(reference, out var target) || target.Creature is null || target.IsDead ||
            (target.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 || _deaths.IsHidden(target) ||
            target.BaseState.Surface != hero.BaseState.Surface || !World.CanNavigateSector(target.BaseState.Sector) ||
            !SacredNetworkCreatureRelations.AreEnemies(World.Replicas, hero, target)) return null;
        return target;
    }
    private readonly NetworkBowProjectiles _projectiles;
    private readonly CharacterAnimationBatch _animationBatch = new();
    private readonly Dictionary<uint, (string Key, Task<NetworkActorPresentation> Load)> _pending = [];
    private readonly Dictionary<uint, (string Key, NetworkActorPresentation Actor)> _actors = [];
    private readonly Dictionary<uint, string> _failed = [];
    private readonly CancellationTokenSource _stop = new();
    private SceneModel[] _published = [];
    // Per-frame scratch, cleared and refilled in Update: nothing here is retained across frames except as a cache.
    private readonly List<GoldReplicatedObject> _creatures = [];
    private readonly HashSet<uint> _creatureReferences = [];
    private readonly HashSet<uint> _visible = [];
    private readonly List<uint> _stale = [];
    private readonly List<KeyValuePair<uint, (string Key, Task<NetworkActorPresentation> Load)>> _completedPending = [];
    private readonly List<NpcOverheadActor> _overheads = [];
    private NpcOverheadActor[] _publishedOverheads = [];
    private readonly List<WorldCreatureMarkerActor> _markerActors = [];
    private readonly List<(uint Reference, SceneModel Model)> _modelOrder = [];
    private readonly List<SceneModel> _nextModels = [];
    private readonly Dictionary<uint, string> _appearanceKeys = [];
    private char[] _keyBuffer = new char[128];
    private bool _localReported;
    private bool _disposed;
    public NetworkScenePresentation(SacredNetworkWorldBinding world, AssetManager assets, SceneState scene)
    {
        (World, _assets, _scene) = (world, assets, scene);
        _projectiles = new(assets);
        _characterUi = new(assets, scene);
        if (assets.NpcConversations is { } definitions) Conversations = new(world.Replicas, definitions);
        scene.NpcOverheads.DialogIcon = world.Replicas.ScriptDialogs.GetIcon;
    }
    public SacredNetworkWorldBinding World { get; }
    public required IGameplayObjectWorld GameplayObjects { get; init; }
    public SacredNetworkNpcConversations? Conversations { get; }
    public int ModelCount => _actors.Count;
    public int AnimatedCount => _actors.Values.Count(entry => entry.Actor.Animated);
    public bool LocalModelReady => _actors.ContainsKey(World.PlayerSlot);
    public (uint Offhand, uint MainHand)? StoredHands(int slot) => _characterUi.StoredHands(World.Replicas, slot);
    public void SelectWeapon(int slot, int previousSlot, (uint Offhand, uint MainHand) previousHands) =>
        _characterUi.SelectWeapon(World.Replicas, slot, previousSlot, previousHands);
    public float LocalLocomotionScale { get; set; } = 1;
    public WorldObjectFxAttachment? FxActor(GoldReplicatedObject snapshot)
    {
        var reference = snapshot.BaseState.ObjectReference;
        if (!_actors.TryGetValue(reference, out var entry) || entry.Actor.InstanceVersion != snapshot.InstanceVersion ||
            snapshot.IsDead && !entry.Actor.DeathPoseReady && !UsesImmediateDeathEffect(snapshot) ||
            _assets.GetItem(snapshot.BaseState.ObjectType) is not { } item) return null;
        var model = entry.Actor.Model;
        var point = GameplayProjectileCoordinates.FromScene(model.RenderPosition);
        return new(GameplayProjectileCoordinates.ToTiles(point), point.Z, item.ModelDesc.BlockRadius,
            new ModelParticleSeedVertices(model, SacredParticleCatalogue.LoadEmbedded().Projection))
        { InstanceVersion = snapshot.InstanceVersion, BoneAttachment = bone =>
            SacredFxAttachments.BoneName(bone) is { } name && entry.Actor.TryGetFxAttachment(name, out var socket)
                ? new(GameplayProjectileCoordinates.ToTiles(socket), socket.Z, item.ModelDesc.BlockRadius)
                    { InstanceVersion = snapshot.InstanceVersion } : null };
    }

    private bool UsesImmediateDeathEffect(GoldReplicatedObject actor) =>
        actor.Creature is { } creature && (creature.BehaviorFlags & 0x02000000) == 0 &&
        _assets.GetItem(actor.BaseState.ObjectType) is { } item &&
        _assets.CreatureTemplates?.ResolveTemplate(item) is { UsesImmediateDeathEffect: true, Class: not SacredCreatureClass.Undead };
    public WorldObjectFxAttachment? ParticleAttachment(uint reference, ushort bone)
    {
        if (!World.Replicas.Objects.TryGetValue(reference, out var actor) ||
            (actor.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0) return null;
        var item = _assets.GetItem(actor.BaseState.ObjectType);
        if (item is null) return null;
        // Sentinel requests lifetime only, allowing assets/poses to load without losing FX.
        if (bone == ushort.MaxValue)
            return new(new(), 0, item.Value.ModelDesc.BlockRadius) { InstanceVersion = actor.InstanceVersion };
        var name = SacredFxAttachments.BoneName(bone);
        if (name is null || !TryGetFxAttachment(reference, name, out var point)) return null;
        return new(GameplayProjectileCoordinates.ToTiles(point), point.Z, item.Value.ModelDesc.BlockRadius)
        { InstanceVersion = actor.InstanceVersion };
    }
    public bool TryGetFxAttachment(uint reference, string bone, out Vector3 position)
    {
        position = default;
        return _actors.TryGetValue(reference, out var entry) && entry.Actor.TryGetFxAttachment(bone, out position);
    }
    public void Update() => Update(1.0f / 60);

    public void Update(float deltaSeconds)
    {
        if (_disposed || !World.IsCurrentSession) return;
        if (_attackTarget.HasValue && AttackTarget is null)
        {
            _attackTarget = null;
            EngineLog.WriteLine("Network attack target cleared because the actor or target is no longer eligible.");
        }
        deltaSeconds = World.Replicas.Session.SimulationSeconds(deltaSeconds);
        _creatureAnimations.Update(World.Replicas, _actors, deltaSeconds);
        _hitReactions.Update(World.Replicas, _actors, type => _assets.GetItem(type) is { } item
            ? _assets.CreatureTemplates?.ResolveTemplate(item)?.Class ?? 0 : 0, deltaSeconds);
        GameplayObjects.Update(World.VisibleWorld, _scene.Indoor.ActiveGroup);
        if (GameplayObjects.CombatArtEffects is { } effects)
            effects.CastSpeedResolver ??= (actor, code) => NetworkCastSpeed.ResolveForArt(_assets, World.Replicas, actor, code);
        GameplayObjects.Advance(deltaSeconds);
        Conversations?.Update(deltaSeconds);
        _characterUi.Update(World.Replicas);
        var creatures = GatherCreatures();
        var threatened = HasNearbyThreat(creatures);
        var visible = _visible;
        visible.Clear();
        foreach (var creature in creatures) visible.Add(creature.BaseState.ObjectReference);
        var overheads = _overheads;
        overheads.Clear();
        PruneActors(visible);
        var completed = _completedPending;
        completed.Clear();
        foreach (var entry in _pending)
            if (entry.Value.Load.IsCompleted) completed.Add(entry);
        foreach (var pair in completed)
        {
            _pending.Remove(pair.Key);
            try
            {
                var actor = pair.Value.Load.GetAwaiter().GetResult();
                if (!visible.Contains(pair.Key) || !World.Replicas.Objects.TryGetValue(pair.Key, out var current) ||
                    NetworkActorAppearance.Key(current, World.Replicas) != pair.Value.Key) continue;
                if (_actors.TryGetValue(pair.Key, out var previous)) actor.ContinueCombatFrom(previous.Actor);
                _actors[pair.Key] = (pair.Value.Key, actor);
                if (pair.Key == World.PlayerSlot) _scene.SetModel(0, actor.Model);
                EngineLog.WriteLine($"Network actor ready: ref {pair.Key}; animated {actor.Animated}; native equipped model composed.");
            }
            catch (Exception error)
            {
                _failed[pair.Key] = pair.Value.Key;
                EngineLog.WriteLine($"Network actor {pair.Key} could not load: {error.Message}.");
            }
        }
        _deaths.Update(creatures, _actors, deltaSeconds);
        foreach (var creature in creatures)
        {
            var reference = creature.BaseState.ObjectReference;
            var key = AppearanceKey(creature);
            if ((!_actors.TryGetValue(reference, out var entry) || entry.Key != key) && _pending.Count < 4 &&
                !_pending.ContainsKey(reference) && _failed.GetValueOrDefault(reference) != key && _assets.GetItem(creature.BaseState.ObjectType) is { } item)
            {
                var loadout = NetworkActorAppearance.Create(_assets, creature, World.Replicas);
                var position = SacredNetworkPosition.ToTiles(creature.BaseState);
                var template = _assets.CreatureTemplates?.ResolveTemplate(item);
                var cancellation = _stop.Token;
                _pending[reference] = (key, Task.Run(async () =>
                {
                    var asset = await _assets.LoadNetworkActorAsync(item, loadout, cancellation).ConfigureAwait(false);
                    var animations = await _assets.LoadNetworkAnimationsAsync(asset, template, cancellation).ConfigureAwait(false);
                    return new NetworkActorPresentation(reference, asset, animations, item, position)
                        { IsLocal = reference == World.PlayerSlot, TerrainHeight = point => ActorHeightAt(reference, point),
                            LocomotionSpeedResolver = (current, action, pathSpeed) => reference == World.PlayerSlot && _scene.Portraits.Player is { } player
                                ? player.LocomotionPlaybackSpeed * LocalLocomotionScale
                                : NetworkLocomotionSpeed.Resolve(_assets.MovementCalculator, current.Values?.MovementSpeedPercent,
                                    current.Creature!.AnimationSpeedMultiplier, template, current.Creature.BehaviorFlags, action, pathSpeed),
                            GlobalAnimationScale = _assets.MovementCalculator?.GlobalAnimationScale ?? 1,
                            CombatArtSelector = current => NetworkCombatArtSelection.Resolve(_assets, World.Replicas, current),
                            CombatArtTiming = (current, duration) => GameplayObjects.StatusEffects?.SetActionTiming(current, duration),
                            CombatTargetPosition = target => World.Replicas.Objects.TryGetValue(target, out var found) &&
                                (found.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0
                                    ? SacredNetworkPosition.ToTiles(found.BaseState) : null,
                            CombatMotionLoader = motion => _assets.LoadNetworkCombatMotionAsync(asset.ModelName, motion, cancellation),
                            CombatMotionAvailable = motion => _assets.HasNetworkCombatMotion(asset.ModelName, motion) };
                }, cancellation));
            }
            if (entry.Actor is { } presentation)
            {
                presentation.LocallyThreatened = presentation.IsLocal && threatened;
                presentation.Update(creature, ActorHeightAt(creature.BaseState.ObjectReference, SacredNetworkPosition.ToTiles(creature.BaseState)), deltaSeconds);
                presentation.QueueAnimation(_animationBatch);
            }
        }
        var animationStart = FrameProfiler.Begin();
        _animationBatch.Run(deltaSeconds);
        FrameProfiler.End(FrameStage.CharacterAnimation, animationStart);
        foreach (var creature in creatures)
        {
            var reference = creature.BaseState.ObjectReference;
            _actors.TryGetValue(reference, out var entry);
            entry.Actor?.CompleteAnimation();
            var conversationFacing = false;
            if (entry.Actor is not null && Conversations is { } conversations)
            {
                if (conversations.States.GetValueOrDefault(reference) is { NeedsAnimation: true } waiting)
                    entry.Actor.ConversationTiming = NetworkNpcAnimationSpeed.Resolve(_assets, World.Replicas, creature, entry.Actor.ConversationMotionFactor(waiting));
                conversationFacing = entry.Actor.ApplyConversation(conversations.States.GetValueOrDefault(reference), conversations);
            }
            if (!creature.IsDead && entry.Actor is not null && _assets.GetItem(creature.BaseState.ObjectType) is { } overheadItem)
            {
                var template = _assets.CreatureTemplates?.ResolveTemplate(overheadItem);
                var overhead = Conversations?.OverheadState(creature, World.LocalHero) ?? SacredNetworkNpcPresentation.OverheadState(creature, World.LocalHero);
                AddOverhead(overheads, reference, entry.Actor.Model, overhead, overheadItem.ModelDesc.HasNpcDialogMarker,
                    template?.Class == SacredCreatureClass.Animal);
                if (!conversationFacing && !entry.Actor.Moving && creature.Values is { CurrentHitPoints: > 0 } &&
                    SacredNpcClientRules.FacesLocalHero(reference, overhead, template?.Class == SacredCreatureClass.Horse))
                    entry.Actor.FaceLocalHero(World.LocalPosition);
            }
        }
        PublishOverheads(overheads);
        if (DeathEffects is { } corpseEffects)
            _deaths.CollectDisappearance(creatures, World.PlayerSlot, ParticleQuality, FxActor, UsesImmediateDeathEffect, corpseEffects);
        _combat.Update(World.Replicas, _scene, _actors, deltaSeconds);
        _worldText.Update(World.Replicas, _assets.Resources, _scene, World.OutdoorHeightAt, deltaSeconds);
        _hudNotices.Update(World.Replicas, _assets.Resources, _scene, deltaSeconds);
        _projectiles.Update(World, GameplayObjects.BowProjectiles, _actors, deltaSeconds);
        UpdateEnemyHighlight();
        if (_assets.CreatureMarkerBalance is { } markerTuning && _assets.CreatureBalance is { } levelTuning)
            _markers.Update(World.Replicas, World.PlayerSlot, CollectMarkerActors(),
                markerTuning, levelTuning, World.Replicas.Session.Difficulty, deltaSeconds);
        UpdateEnemyReadout();
        CollectPublishedModels();
        if (!_localReported && LocalModelReady)
        {
            _localReported = true;
            EngineLog.WriteLine($"Network local model bound: player {World.PlayerSlot}, resource {World.LocalHero.BaseState.ObjectType}, tile {World.LocalPosition.X:0.###}/{World.LocalPosition.Y:0.###}; equipped actor animation ready.");
        }
    }

    private bool HasNearbyThreat(List<GoldReplicatedObject> creatures)
    {
        var hero = World.LocalHero;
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
                SacredNetworkCreatureRelations.AreEnemies(World.Replicas, other, hero) && clearPath(source, position))
                return true;
        }
        return false;
    }

    private void UpdateEnemyHighlight()
    {
        var world = World.Replicas;
        var hero = World.LocalHero;
        var focused = _hoveredCreature is { } reference && _actors.TryGetValue(reference, out var entry) &&
            world.Objects.TryGetValue(reference, out var actor) && actor.InstanceVersion == entry.Actor.InstanceVersion &&
            actor.BaseState.Surface == hero.BaseState.Surface && !actor.IsDead &&
            (actor.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 &&
            SacredNetworkCreatureRelations.AreEnemies(world, hero, actor) ? entry.Actor.Model : null;
        if (ReferenceEquals(_highlightedEnemy, focused)) return;
        if (_highlightedEnemy is not null) _highlightedEnemy.IsFocused = false;
        _highlightedEnemy = focused;
        if (focused is not null) focused.IsFocused = true;
    }

    /// <summary>Present outdoor creatures and creatures on the visible building floor.</summary>
    private List<GoldReplicatedObject> GatherCreatures()
    {
        var creatures = _creatures;
        var seen = _creatureReferences;
        creatures.Clear();
        seen.Clear();
        foreach (var pair in GameplayObjects.Objects)
            if (pair.Value.Replica is { } replica) AddCreature(creatures, seen, replica);
        if (DeathEffects is { } effects)
        {
            var replicas = World.Replicas;
            foreach (var snapshot in effects.AwaitingActors)
            {
                if (!replicas.Objects.TryGetValue(snapshot.BaseState.ObjectReference, out var current) ||
                    current.InstanceVersion != snapshot.InstanceVersion) continue;
                AddCreature(creatures, seen, snapshot with { BaseState = snapshot.BaseState with
                    { Flags = snapshot.BaseState.Flags | GoldObjectLifecycleLayout.InactiveFlag } });
            }
        }
        var playerSlot = World.PlayerSlot;
        for (var index = 1; index < creatures.Count; index++)
        {
            if (creatures[index].BaseState.ObjectReference != playerSlot) continue;
            var player = creatures[index];
            creatures.RemoveAt(index);
            creatures.Insert(0, player);
            break;
        }
        return creatures;
    }

    private void AddCreature(List<GoldReplicatedObject> creatures, HashSet<uint> seen, GoldReplicatedObject candidate)
    {
        // The reference is claimed even when the candidate is filtered out, as DistinctBy before Where did.
        if (!seen.Add(candidate.BaseState.ObjectReference) || candidate.Creature is null) return;
        var state = candidate.BaseState;
        if (state.Surface == 0 || _scene.Indoor.ActiveGroup is { } floor && floor.SurfaceLevel == state.Surface &&
            floor.TryGetAuthoredLocalTile(Sacred.Core.World.SacredWorldCoordinates.WorldToTile(state.X),
                Sacred.Core.World.SacredWorldCoordinates.WorldToTile(state.Y), out _, out _))
            creatures.Add(candidate);
    }

    private float ActorHeightAt(uint reference, Vector2 point)
    {
        var floor = _scene.Indoor.ActiveGroup;
        return floor is not null && World.Replicas.Objects.TryGetValue(reference, out var actor) &&
            actor.BaseState.Surface == floor.SurfaceLevel
            ? WorldElevationSampler.HeightAt(World.Sectors.Values, point, floor)
            : World.OutdoorHeightAt(point);
    }

    private void PruneActors(HashSet<uint> visible)
    {
        var stale = _stale;
        stale.Clear();
        foreach (var reference in _actors.Keys)
            if (!visible.Contains(reference)) stale.Add(reference);
        foreach (var reference in stale) _actors.Remove(reference);
        stale.Clear();
        foreach (var reference in _appearanceKeys.Keys)
            if (!visible.Contains(reference)) stale.Add(reference);
        foreach (var reference in stale) _appearanceKeys.Remove(reference);
    }

    /// <summary>Same text as <see cref="NetworkActorAppearance.Key"/>, formatted into a reusable buffer. The previous
    /// string instance is returned while nothing changed, so steady state allocates nothing.</summary>
    private string AppearanceKey(GoldReplicatedObject creature)
    {
        var replicas = World.Replicas;
        var reference = creature.BaseState.ObjectReference;
        while (true)
        {
            var buffer = _keyBuffer;
            if (TryFormatAppearanceKey(creature, replicas, buffer, out var length))
            {
                var written = new ReadOnlySpan<char>(buffer, 0, length);
                if (_appearanceKeys.TryGetValue(reference, out var cached) && written.SequenceEqual(cached)) return cached;
                var key = new string(written);
                _appearanceKeys[reference] = key;
                return key;
            }
            _keyBuffer = new char[buffer.Length * 2];
        }
    }

    private static bool TryFormatAppearanceKey(GoldReplicatedObject creature, GoldWorldReplica replicas, Span<char> destination, out int length)
    {
        length = 0;
        if (!Append(destination, ref length, creature.BaseState.ObjectType)) return false;
        var equipment = creature.Creature!.EquipmentReferences;
        var objects = replicas.Objects;
        for (var index = 0; index < equipment.Length; index++)
        {
            var reference = equipment[index];
            if (!Append(destination, ref length, ':') || !Append(destination, ref length, reference) ||
                !Append(destination, ref length, '/')) return false;
            if (objects.TryGetValue(reference, out var item) &&
                (item.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 && item.Item is not null)
            {
                if (!Append(destination, ref length, item.BaseState.ObjectType) || !Append(destination, ref length, '/') ||
                    !Append(destination, ref length, item.ItemValuesVersion)) return false;
            }
            else if (!Append(destination, ref length, '0')) return false;
        }
        return true;
    }

    private static bool Append(Span<char> destination, ref int length, char value)
    {
        if (length >= destination.Length) return false;
        destination[length++] = value;
        return true;
    }

    private static bool Append<T>(Span<char> destination, ref int length, T value) where T : ISpanFormattable
    {
        if (!value.TryFormat(destination[length..], out var written, default, CultureInfo.InvariantCulture)) return false;
        length += written;
        return true;
    }

    private void AddOverhead(List<NpcOverheadActor> overheads, uint reference, SceneModel model,
        SacredNpcOverheadState state, bool templateDialog, bool animal)
    {
        var position = overheads.Count;
        var previous = _publishedOverheads;
        if (position < previous.Length && previous[position] is { } last && last.Reference == reference &&
            ReferenceEquals(last.Model, model) && last.State.Equals(state) && last.TemplateDialog == templateDialog &&
            last.Animal == animal)
            overheads.Add(last);
        else overheads.Add(new(reference, model, state, templateDialog, animal));
    }

    private void PublishOverheads(List<NpcOverheadActor> overheads)
    {
        var previous = _publishedOverheads;
        var same = previous.Length == overheads.Count;
        for (var index = 0; same && index < previous.Length; index++)
            same = ReferenceEquals(previous[index], overheads[index]);
        if (!same) _publishedOverheads = overheads.ToArray();
        _scene.NpcOverheads.Actors = _publishedOverheads;
    }

    private List<WorldCreatureMarkerActor> CollectMarkerActors()
    {
        var result = _markerActors;
        result.Clear();
        var replicas = World.Replicas;
        var target = NetworkMainQuestCompass.CreatureTarget(replicas);
        foreach (var entry in _actors)
        {
            var current = replicas.Objects.GetValueOrDefault(entry.Key);
            if (current is null || current.InstanceVersion != entry.Value.Actor.InstanceVersion ||
                _assets.GetItem(current.BaseState.ObjectType) is not { } item) continue;
            var model = entry.Value.Actor.Model;
            result.Add(new WorldCreatureMarkerActor(current,
                GameplayProjectileCoordinates.ToTiles(GameplayProjectileCoordinates.FromScene(model.RenderPosition)),
                // Match the interpolated actor's ground height, rather than the packet's path endpoint.
                GameplayProjectileCoordinates.FromScene(new(0, 0, model.GroundPlaneZ)).Z,
                  item.ModelDesc.BlockRadius, _hoveredCreature == entry.Key)
              {
                  QuestTarget = target == entry.Key,
                  CombatReady = entry.Value.Actor.CombatReady
              });
        }
        return result;
    }

    private void UpdateEnemyReadout()
    {
        _scene.CombatText.HoveredCreature = null;
        if (_hoveredCreature is not { } target || target == World.PlayerSlot ||
            _markers.Markers.FirstOrDefault(entry => entry.ShowHealth && entry.Reference == target) is not { } marker ||
            !World.Replicas.Objects.TryGetValue(target, out var actor) ||
            actor.Values is not { MaximumHitPoints: > 0 } values ||
            _assets.GetItem(actor.BaseState.ObjectType) is not { } item) return;

        var world = World.Replicas;
        var template = _assets.CreatureTemplates?.ResolveTemplate(item);
        var name = SacredEquipmentNameLookup.Resolve(_assets.Resources, actor.BaseState.ScriptResourceId);
        if (string.IsNullOrWhiteSpace(name))
            name = SacredEquipmentNameLookup.Resolve(_assets.Resources, item.ModelDesc.ResourceId);
        if (string.IsNullOrWhiteSpace(name)) name = item.ModelName;
        var level = _assets.CreatureBalance is { } levels
            ? SacredCreatureProgressionRules.BaseLevelForDifficulty(values.Level, world.Session.Difficulty, levels) : values.Level;
        _scene.CombatText.HoveredCreature = new(name, actor.CurrentHitPoints ?? values.CurrentHitPoints,
            values.MaximumHitPoints, (ushort)level, _enemyProtection.Resolve(_assets, world, actor, values, template),
            marker.HealthColor)
        {
            ClassName = SacredEquipmentNameLookup.Resolve(_assets.Resources, template?.HoverClassResource ?? 0)
        };
    }

    /// <summary>Models of every presented actor except the local player (ascending reference), then projectiles.
    /// The published array is replaced, and the scene notified, only when that set actually changes.</summary>
    private void CollectPublishedModels()
    {
        var order = _modelOrder;
        order.Clear();
        var replicas = World.Replicas;
        var playerSlot = World.PlayerSlot;
        foreach (var entry in _actors)
        {
            if (entry.Key == playerSlot || !replicas.Objects.TryGetValue(entry.Key, out var actor) ||
                (actor.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 || _deaths.IsHidden(actor)) continue;
            order.Add((entry.Key, entry.Value.Actor.Model));
        }
        order.Sort(static (left, right) => left.Reference.CompareTo(right.Reference));
        var next = _nextModels;
        next.Clear();
        foreach (var item in order) next.Add(item.Model);
        foreach (var model in _projectiles.Models) next.Add(model);
        var published = _published;
        var same = published.Length == next.Count;
        for (var index = 0; same && index < published.Length; index++)
            same = EqualityComparer<SceneModel>.Default.Equals(published[index], next[index]);
        if (same) return;
        _published = next.ToArray();
        _scene.SetReplicatedModels(_published);
    }

    public string DescribeNearbyActors()
    {
        var count = 0;
        foreach (var pair in _actors)
        {
            var model = pair.Value.Actor.Model;
            if (Vector2.Distance(new(model.Position.X, model.Position.Y), World.LocalPosition) > 25) continue;
            if (!World.Replicas.Objects.TryGetValue(pair.Key, out var replica)) continue;
            var item = _assets.GetItem(replica.BaseState.ObjectType);
            EngineLog.WriteLine($"Nearby actor: ref {pair.Key}, resource {replica.BaseState.ObjectType}, item {item?.ModelName}; position {model.Position}; published {_published.Contains(model)}; flags {replica.BaseState.Flags:X8}; dead {replica.IsDead}; death-hidden {_deaths.IsHidden(replica)}; surface {replica.BaseState.Surface}; highlighted {model.IsFocused}; combat ready {pair.Value.Actor.CombatReady}; clip {model.Geometry.Animation?.Animation.Name}.");
            count++;
        }
        return $"listed {count} loaded actors within 25 tiles";
    }

    public string DescribeSectorActors(ushort sector)
    {
        var replicas = World.Replicas;
        var actors = replicas.Objects.Values.Where(actor => actor.BaseState.Sector == sector && actor.Creature is not null)
            .OrderBy(actor => actor.BaseState.ObjectReference).ToArray();
        var activeCount = 0;
        foreach (var actor in actors)
        {
            var state = actor.BaseState;
            var loaded = _actors.TryGetValue(state.ObjectReference, out var view);
            var visible = loaded && _published.Contains(view!.Actor.Model);
            var sectorFill = (actor.Creature!.Word2B7 & GoldCreatureStateLayout.SectorFillFlag) != 0;
            var active = (state.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0;
            if (active) activeCount++;
            EngineLog.WriteLine($"Sector actor: sector {sector}, ref {state.ObjectReference}, type {state.ObjectType}, owner {state.Owner}, " +
                $"relation {actor.Creature!.RelationClass}, HP {actor.CurrentHitPoints}/{actor.Values?.MaximumHitPoints}, surface {state.Surface}, " +
                $"flags 0x{state.Flags:X8}, model {loaded}, visible {visible}, dead {actor.IsDead}, FillSector {sectorFill}, active {active}.");
        }
        return $"sector {sector}: {activeCount} active actors, {actors.Length - activeCount} retired, confirmed {replicas.Sectors.ContainsKey(sector)}, " +
            $"work complete {replicas.SectorWork.IsSectorComplete(sector)}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_highlightedEnemy is not null) _highlightedEnemy.IsFocused = false;
        Conversations?.Clear();
        GameplayObjects.Dispose();
        World.Dispose();
        _stop.Cancel();
        var pending = _pending.Values.Select(entry => entry.Load).ToArray();
        foreach (var entry in _pending.Values)
            _ = entry.Load.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _pending.Clear(); _actors.Clear(); _scene.SetReplicatedModels([]);
        _scene.NpcOverheads.Actors = [];
        _scene.CombatText.Damage = [];
        _scene.CombatText.HudNotices = [];
        _scene.CombatText.ChatLines = [];
        _scene.Allies = [];
        _scene.CombatText.DrawnHudNotices = 0;
        _scene.CombatText.DragDropClears = 0;
        _scene.CombatText.DroppedWorldText = 0;
        _scene.CombatText.WorldText = [];
        _scene.NpcOverheads.DialogIcon = _ => null;
        _ = Task.WhenAll(pending).ContinueWith(task => { _ = task.Exception; _stop.Dispose(); }, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}


