using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;
using Sacred.Engine.Animation;
using Sacred.GameplayHost.World;
using Sacred.Granny.Animation;
using Sacred.Granny.Assets;
using Sacred.Particles;
using Sacred.World.Networking;
using Sacred.World.Particles;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class DoorSceneController
{
    private readonly Dictionary<uint, OfflineDeath> _offlineDeaths = [];
    private readonly Dictionary<uint, GrnAsset> _offlineDeathRigs = [];
    internal WorldParticleSystem? OfflineParticles { private get; init; }

    internal void KillOfflineCreature(GameplayWorldObject creature, SacredRandomSequence random)
    {
        var model = creature.Definition.ModelName;
        var placement = creature.Placement;
        var dialog = placement.ScriptNpcOverheads?.Offline.State.DialogIndex ?? 0;
        var canDisappear = (placement.ScriptCreatureBehavior & 0x2000) == 0 && dialog is not (> 0 and < 60000);
        var effect = canDisappear ? SelectDeathEffect(creature, placement.ScriptCreatureBehavior) : DeathEffect.Ordinary;
        var immediate = effect is not (DeathEffect.Ordinary or DeathEffect.FireGhoulFlames);
        var slot = SacredCreatureDeathMotion.Select(0, motion => _assets.HasNetworkCombatMotion(model, motion),
            random.Next, creature.Placement.TypeId is >= 0x8C and <= 0x92);
        var clip = immediate ? Task.FromResult<GrnAnimationClip?>(null) : LoadDeath(model, slot);
        _offlineDeaths[creature.Reference] = new(clip, creature.InstanceVersion,
            creature.Definition.ModelDesc.BlockRadius, canDisappear, immediate, effect);
    }

    private DeathEffect SelectDeathEffect(GameplayWorldObject creature, uint behavior)
    {
        var type = creature.Placement.TypeId;
        var template = _assets.CreatureTemplates?.ResolveTemplate(creature.Definition);
        // Gold 0x541653, type switch at 0x542A30. This is the terminal death path.
        if (type == 73) return DeathEffect.FireGhoulFlames;
        if (template?.Class == SacredCreatureClass.Undead)
            return type switch
            {
                32 or 33 or 34 or 36 or 50 or >= 112 and <= 117 => DeathEffect.Cloud,
                48 or 80 or 81 => DeathEffect.SkeletonFlames,
                142 or 143 => DeathEffect.GoblinSparks,
                _ => DeathEffect.UndeadDust
            };
        return (behavior & 0x02000000) == 0 && template is { UsesImmediateDeathEffect: true }
            ? DeathEffect.Ghost : DeathEffect.Ordinary;
    }

    private async Task<GrnAnimationClip?> LoadDeath(string model, uint slot)
    {
        try { return await _assets.LoadNetworkCombatMotionAsync(model, slot, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) { EngineLog.WriteLine($"Offline death motion {slot:X2} for {model} unavailable: {error.Message}"); return null; }
    }

    private void UpdateOfflineDeaths(float seconds)
    {
        if (_gameplay.IsNetwork) return;
        var refresh = false;
        foreach (var (reference, death) in _offlineDeaths)
        {
            if (death.Hidden || death.WithoutMotion || death.Immediate) continue;
            death.Age += seconds;
            if (!_models.TryGetValue(reference, out var model))
            {
                death.Model = null;
                continue;
            }
            if (ReferenceEquals(model, death.Model) || !death.Clip.IsCompleted) continue;
            death.Model = model;
            var clip = death.Clip.GetAwaiter().GetResult();
            var rate = (clip?.PlaybackSpeedMultiplier ?? 0) * (_assets.MovementCalculator?.GlobalAnimationScale ?? 1);
            if (clip is null || !float.IsFinite(rate) || rate <= 0 || ResolveDeathAnimation(reference, model, clip) is not { } animation)
            {
                death.WithoutMotion = true;
                death.Model = null;
                refresh = true;
                EngineLog.WriteLine($"Offline death: ref {reference}, removed model without a playable death pose.");
                continue;
            }
            animation.PlayNpcAnimation(clip, new(rate, 0, 1), MathF.Min(death.Age * rate, clip.DurationSeconds));
            EngineLog.WriteLine($"Offline death animation: ref {reference}, {clip.Name}.");
        }
        if (refresh) PublishModels();
    }

    private void CollectOfflineCorpseDisappearance()
    {
        if (_gameplay.IsNetwork || OfflineParticles is not { } particles) return;
        var delay = SacredNetworkCorpseRules.CleanupDelay(particles.Quality);
        var refresh = false;
        foreach (var (reference, death) in _offlineDeaths)
        {
            if (death.Hidden || death.WithoutMotion || !death.CanDisappear ||
                !_models.TryGetValue(reference, out var model) ||
                !_gameplay.Objects.TryGetValue(reference, out var corpse) || corpse.InstanceVersion != death.Instance)
                continue;
            if (!death.Immediate)
            {
                if (death.Effect == DeathEffect.Ordinary && death.Age <= delay ||
                    !ReferenceEquals(death.Model, model) ||
                    death.Clip.GetAwaiter().GetResult() is not { } clip) continue;
                var rate = clip.PlaybackSpeedMultiplier * (_assets.MovementCalculator?.GlobalAnimationScale ?? 1);
                if (death.Age * rate < clip.DurationSeconds) continue;
            }

            var position = GameplayProjectileCoordinates.FromScene(model.RenderPosition);
            var source = new WorldObjectFxAttachment(GameplayProjectileCoordinates.ToTiles(position), position.Z,
                death.Radius, death.Effect is DeathEffect.Cloud or DeathEffect.SkeletonFlames or DeathEffect.FireGhoulFlames
                    ? null : new ModelParticleSeedVertices(model, SacredParticleCatalogue.LoadEmbedded().Projection));
            var effects = particles.ReceivedEffects;
            switch (death.Effect)
            {
                case DeathEffect.Cloud:
                    effects.EmitDeathCloud(reference, source, SacredCreatureBlood.Color(corpse.Definition.ModelDesc));
                    break;
                case DeathEffect.SkeletonFlames:
                case DeathEffect.FireGhoulFlames:
                    effects.EmitDeathFlames(reference, source, death.Effect == DeathEffect.SkeletonFlames);
                    break;
                case DeathEffect.GoblinSparks: effects.EmitUndeadGoblinSparks(reference, source); break;
                case DeathEffect.UndeadDust: effects.EmitUndeadDust(reference, source); break;
                case DeathEffect.Ghost: effects.EmitImmediateDeathEffect(reference, source); break;
                default: effects.EmitOfflineCorpseDisappearance(reference, source); break;
            }
            death.Hidden = refresh = true;
            death.Model = null;
            _models.Remove(reference);
            _npcAnimations.Remove(reference);
            _offlineDeathRigs.Remove(reference);
            EngineLog.WriteLine($"Offline corpse hidden: ref {reference}; elapsed {death.Age:0.###}; quality {particles.Quality}.");
        }
        if (refresh) PublishModels();
    }

    private CharacterAnimationState? ResolveDeathAnimation(uint reference, SceneModel model, GrnAnimationClip clip)
    {
        if (_npcAnimations.TryGetValue(reference, out var animation)) return animation;
        if (!_offlineDeathRigs.Remove(reference, out var asset) || asset.Mesh is not { } mesh) return null;
        animation = new(asset, new(clip, clip, clip, clip, clip), mesh, null);
        if (animation.AnimatedMesh is not { } animated) return null;
        model.SetAnimatedMesh(animated);
        return _npcAnimations[reference] = animation;
    }

    private bool RetainOfflineModel(uint reference) =>
        _gameplay.IsNetwork || !_offlineDeaths.TryGetValue(reference, out var death) || !(death.WithoutMotion || death.Hidden);

    private enum DeathEffect { Ordinary, Ghost, Cloud, UndeadDust, SkeletonFlames, FireGhoulFlames, GoblinSparks }

    private sealed record OfflineDeath(Task<GrnAnimationClip?> Clip, long Instance, uint Radius, bool CanDisappear,
        bool Immediate, DeathEffect Effect)
    {
        public float Age { get; set; }
        public SceneModel? Model { get; set; }
        public bool WithoutMotion { get; set; }
        public bool Hidden { get; set; }
    }
}
