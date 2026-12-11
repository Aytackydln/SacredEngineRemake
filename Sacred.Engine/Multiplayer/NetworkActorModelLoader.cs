using System;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Creature;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkActorModelLoader(SacredNetworkWorldBinding world, AssetManager assets, SceneState scene,
    NetworkCreatureVisibility visibility, Func<float> localLocomotionScale, Action<GoldReplicatedObject, float> combatArtTiming)
{
    public Task<NetworkActorPresentation> LoadAsync(GoldReplicatedObject creature, ItemsPakEntry item, CancellationToken cancellation)
    {
        var reference = creature.BaseState.ObjectReference;
        var isLocal = reference == world.PlayerSlot;
        var loadout = NetworkActorAppearance.Create(assets, creature, world.Replicas);
        var position = SacredNetworkPosition.ToTiles(creature.BaseState);
        var template = assets.CreatureTemplates?.ResolveTemplate(item);
        return Task.Run(async () =>
        {
            var asset = await assets.LoadNetworkActorAsync(item, loadout, cancellation).ConfigureAwait(false);
            var animations = await assets.LoadNetworkAnimationsAsync(asset, template, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            var presentation = new NetworkActorPresentation(reference, asset, animations, item, position)
            {
                IsLocal = isLocal,
                TerrainHeight = point => visibility.HeightAt(reference, point),
                LocomotionSpeedResolver = (current, action, pathSpeed) => isLocal && scene.Portraits.Player is { } player
                    ? player.LocomotionPlaybackSpeed * localLocomotionScale()
                    : NetworkLocomotionSpeed.Resolve(assets.MovementCalculator, current.Values?.MovementSpeedPercent,
                        current.Creature!.AnimationSpeedMultiplier, template, current.Creature.BehaviorFlags, action, pathSpeed),
                GlobalAnimationScale = assets.MovementCalculator?.GlobalAnimationScale ?? 1,
                CombatArtSelector = current => NetworkCombatArtSelection.Resolve(assets, world.Replicas,
                    item.ItemIndex is VampiressForm.Knight or VampiressForm.Vampire
                        ? current with { BaseState = current.BaseState with
                        {
                            ObjectType = item.ItemIndex,
                            Flags = item.ItemIndex == VampiressForm.Vampire
                                ? current.BaseState.Flags | VampiressForm.ActiveFlag
                                : current.BaseState.Flags & ~VampiressForm.ActiveFlag
                        } }
                        : current),
                CombatArtTiming = combatArtTiming,
                CombatTargetPosition = target => world.Replicas.Objects.TryGetValue(target, out var found) &&
                    (found.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0
                        ? SacredNetworkPosition.ToTiles(found.BaseState) : null,
                CombatMotionLoader = motion => assets.LoadNetworkCombatMotionAsync(asset.ModelName, motion, cancellation),
                CombatMotionAvailable = motion => assets.HasNetworkCombatMotion(asset.ModelName, motion)
            };
            if (template?.Class == SacredCreatureClass.Hero)
                presentation.Model.EquipmentActor = loadout;
            return presentation;
        }, cancellation);
    }
}
