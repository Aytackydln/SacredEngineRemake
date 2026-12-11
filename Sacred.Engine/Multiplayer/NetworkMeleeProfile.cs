using System;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Core.Pak.Weapon;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene.InGame;
using Sacred.Granny.Animation;
using Sacred.Inventory.Stats;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

internal sealed record NetworkMeleeProfile(int Reach, uint Motion, float Rate, float PlaybackFactor, uint WeaponType,
    Func<Task<GrnAnimationClip?>> Load)
{
    internal static NetworkMeleeProfile? Resolve(AssetManager assets, SacredNetworkWorldBinding world,
        GoldReplicatedObject target)
    {
        var hero = world.LocalHero;
        if (hero.Creature is not { } creature || (hero.BaseState.Flags & 2) != 0 ||
            assets.Catalog.GetItem(hero.BaseState.ObjectType) is not { } item)
            return null;

        var leftRef = creature.EquipmentReferences[GoldCreatureStateLayout.LeftHandEquipmentIndex];
        var rightRef = creature.EquipmentReferences[GoldCreatureStateLayout.RightHandEquipmentIndex];
        var vampire = hero.BaseState.ObjectType == VampiressForm.Vampire;
        var left = vampire ? null : Equipment(leftRef);
        var right = vampire ? null : Equipment(rightRef);
        if (!vampire && ((leftRef != 0 && left is null) || (rightRef != 0 && right is null) ||
            left?.IsRangedAttackWeapon == true || right?.IsRangedAttackWeapon == true))
            return null;
        if (leftRef == rightRef) left = null;
        var stance = SacredAttackSpeedCalculator.WeaponStance(left, right);
        // Gold 0x546BC4 selects the first authored swing in the stance table at 0x956F80.
        if (stance > 12) return null;
        var motion = 79u + stance * 5u;
        var speed = NetworkAttackSpeed.Resolve(assets, world.Replicas, hero, stance, left, right);
        var factor = creature.AnimationSpeedMultiplier * (assets.MovementCalculator?.GlobalAnimationScale ?? 1);
        if (speed is not > 0 || !float.IsFinite(factor) || factor <= 0 ||
            !assets.HasNetworkCombatMotion(item.ModelName, motion)) return null;

        var defender = target.Creature!;
        var defenderArmed = target.BaseState.ObjectType != VampiressForm.Vampire && SacredAttackSpeedCalculator.WeaponStance(
            Equipment(defender.EquipmentReferences[GoldCreatureStateLayout.LeftHandEquipmentIndex]),
            Equipment(defender.EquipmentReferences[GoldCreatureStateLayout.RightHandEquipmentIndex])) != 0;
        var reach = (assets.MeleeReach?.Pair(hero.BaseState.ObjectType, stance != 0,
            target.BaseState.ObjectType, defenderArmed) ?? 130) + 30;
        var weaponType = right?.Item.ItemIndex ?? left?.Item.ItemIndex ?? 0;
        return new(reach, motion, speed.Value * .01f, factor, weaponType,
            () => assets.LoadNetworkCombatMotionAsync(item.ModelName, motion, CancellationToken.None));

        SacredEquipment? Equipment(uint reference) =>
            world.Replicas.Objects.TryGetValue(reference, out var itemReplica) && itemReplica.Item is not null &&
            (itemReplica.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 &&
            assets.Catalog.TryGetEquipmentDefinition(itemReplica.BaseState.ObjectType, out var definition) && !definition.IsAppearanceFallback
                ? definition : null;
    }
}
