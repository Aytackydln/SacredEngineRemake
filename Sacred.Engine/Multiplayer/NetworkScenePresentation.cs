using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Sacred.Engine.Animation;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.GameplayHost.World;
using Sacred.Network.Gameplay;
using Sacred.Particles;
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
    private readonly WorldMeleeDeflectionPrediction _meleeDeflections = new();
    private readonly NetworkBowProjectiles _projectiles;
    private readonly CharacterAnimationBatch _animationBatch = new();
    private readonly NetworkActorModels _models;
    private readonly NetworkCreatureVisibility _visibility;
    private readonly NetworkActorOverheads _overheads;
    private readonly NetworkCreatureIndicators _indicators;
    private readonly NetworkActorModelPublication _publication;
    private readonly NetworkActorEffects _effects;
    private bool _localReported;
    private bool _disposed;

    private IReadOnlyDictionary<uint, NetworkActorModelEntry> Actors => _models.Actors;

    public void UpdateMeleeDeflections(float seconds, WorldCombatDeflectionSystem effects) =>
        _meleeDeflections.Update(World.Replicas, World.Replicas.Session.SimulationSeconds(seconds),
            subject => World.IsSectorInitialized(subject.BaseState.Sector) ? FxActor(subject) : null,
            attack => Actors.TryGetValue(attack.ObjectReference, out var entry) ? entry.Actor.MeleeImpactTime(attack) : null,
            effects.EmitPredicted);
    public IReadOnlyList<WorldCreatureMarker> GroundMarkers => _indicators.Markers;
    public WorldReceivedFxSystem? DeathEffects { get; init; }
    public SacredParticleQuality ParticleQuality { get; set; } = SacredParticleQuality.High;

    public NetworkScenePresentation(SacredNetworkWorldBinding world, AssetManager assets, SceneState scene)
    {
        (World, _assets, _scene) = (world, assets, scene);
        _projectiles = new(assets);
        _characterUi = new(assets, scene);
        _visibility = new(world, scene);
        var loader = new NetworkActorModelLoader(world, assets, scene, _visibility, () => LocalLocomotionScale, SetCombatArtTiming);
        _models = new(world, assets, scene, loader);
        Targeting = new(world, assets, Actors, _deaths);
        _overheads = new(world, assets, scene);
        _indicators = new(world, assets, scene, Actors);
        _publication = new(world, scene, Actors, _deaths, _projectiles);
        Diagnostics = new(world, assets.Catalog, Actors, _deaths, _publication);
        _effects = new(world, assets, Actors);
        if (assets.NpcConversations is { } definitions) Conversations = new(world.Replicas, definitions);
        scene.NpcOverheads.DialogIcon = world.Replicas.ScriptDialogs.GetIcon;
    }
    public SacredNetworkWorldBinding World { get; }
    public required IGameplayObjectWorld GameplayObjects { get; init; }
    public SacredNetworkNpcConversations? Conversations { get; }
    public int ModelCount => Actors.Count;
    public int AnimatedCount => Actors.Values.Count(entry => entry.Actor.Animated);
    public bool LocalModelReady => _models.HasCurrentModel(World.PlayerSlot);
    public (uint Offhand, uint MainHand)? StoredHands(int slot) => _characterUi.StoredHands(World.Replicas, slot);
    public void SelectWeapon(int slot, int previousSlot, (uint Offhand, uint MainHand) previousHands) =>
        _characterUi.SelectWeapon(World.Replicas, slot, previousSlot, previousHands);
    public float LocalLocomotionScale { get; set; } = 1;

    private void SetCombatArtTiming(GoldReplicatedObject actor, float duration) =>
        GameplayObjects.StatusEffects?.SetActionTiming(actor, duration);

    internal Func<Vector2, Vector2, bool>? HasClearThreatPath { init => Targeting.HasClearThreatPath = value; }
    internal NetworkCreatureTargeting Targeting { get; }
    internal NetworkActorDiagnostics Diagnostics { get; }

    public WorldObjectFxAttachment? FxActor(GoldReplicatedObject snapshot) => _effects.FxActor(snapshot);
    public WorldObjectFxAttachment? ParticleAttachment(uint reference, ushort bone) => _effects.ParticleAttachment(reference, bone);
    public bool TryGetFxAttachment(uint reference, string bone, out Vector3 position) => _effects.TryGetFxAttachment(reference, bone, out position);

    public void Update() => Update(1.0f / 60);

    public void Update(float deltaSeconds)
    {
        if (_disposed || !World.IsCurrentSession) return;
        Targeting.ClearInvalidSelection();
        deltaSeconds = World.Replicas.Session.SimulationSeconds(deltaSeconds);
        _creatureAnimations.Update(World.Replicas, Actors, deltaSeconds);
        _hitReactions.Update(World.Replicas, Actors, type => _assets.Catalog.GetItem(type) is { } item
            ? _assets.CreatureTemplates?.ResolveTemplate(item)?.Class ?? 0 : 0, deltaSeconds);
        GameplayObjects.Update(World.VisibleWorld, _scene.Indoor.ActiveGroup);
        if (GameplayObjects.CombatArtEffects is { } effects)
            effects.CastSpeedResolver ??= (actor, code) => NetworkCastSpeed.ResolveForArt(_assets, World.Replicas, actor, code);
        GameplayObjects.Advance(deltaSeconds);
        Conversations?.Update(deltaSeconds);
        _characterUi.Update(World.Replicas);
        var creatures = _visibility.Gather(GameplayObjects, DeathEffects);
        var threatened = Targeting.HasNearbyThreat(creatures);
        _models.AcceptCompleted(creatures);
        _deaths.Update(creatures, Actors, deltaSeconds);
        foreach (var creature in creatures)
        {
            if (_models.GetOrRequest(creature) is { } presentation)
            {
                presentation.LocallyThreatened = presentation.IsLocal && threatened;
                presentation.Update(creature, _visibility.HeightAt(creature.BaseState.ObjectReference, SacredNetworkPosition.ToTiles(creature.BaseState)), deltaSeconds);
                _models.ObserveVampiressForm(creature, presentation);
                presentation.QueueAnimation(_animationBatch);
            }
        }
        var animationStart = FrameProfiler.Begin();
        _animationBatch.Run(deltaSeconds);
        FrameProfiler.End(FrameStage.CharacterAnimation, animationStart);
        _overheads.Update(creatures, Actors, Conversations);
        if (DeathEffects is { } corpseEffects)
            _deaths.CollectDisappearance(creatures, World.PlayerSlot, ParticleQuality, _effects.FxActor, _effects.UsesImmediateDeathEffect, corpseEffects);
        _combat.Update(World.Replicas, _scene, Actors, deltaSeconds);
        _worldText.Update(World.Replicas, _assets.Resources, _scene, World.OutdoorHeightAt, deltaSeconds);
        _hudNotices.Update(World.Replicas, _assets.Resources, _scene, deltaSeconds);
        _projectiles.Update(World, GameplayObjects.BowProjectiles, Actors, deltaSeconds);
        Targeting.UpdateEnemyHighlight();
        _indicators.Update(Targeting.HoveredCreature, deltaSeconds);
        _publication.Publish();
        if (!_localReported && LocalModelReady)
        {
            _localReported = true;
            EngineLog.WriteLine($"Network local model bound: player {World.PlayerSlot}, resource {World.LocalHero.BaseState.ObjectType}, tile {World.LocalPosition.X:0.###}/{World.LocalPosition.Y:0.###}; equipped actor animation ready.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Targeting.ClearHighlight();
        Conversations?.Clear();
        GameplayObjects.Dispose();
        World.Dispose();
        _models.Dispose();
        _scene.SetReplicatedModels([]);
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
    }
}
