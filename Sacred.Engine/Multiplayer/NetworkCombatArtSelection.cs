using System;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Weapon;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene.InGame;
using Sacred.GameplayHost.World;
using Sacred.Inventory.Stats;
using Sacred.Network.Gameplay;

namespace Sacred.Engine.Multiplayer;

/// <summary>Supplies received values and archive equipment inputs to shared action rules.</summary>
internal static class NetworkCombatArtSelection
{
    public static GameplayCombatArtAnimation? Resolve(AssetManager assets, GoldWorldReplica world, GoldReplicatedObject actor)
    {
        if (actor.Cast is { } cast)
        {
            var template = assets.Catalog.GetItem(actor.BaseState.ObjectType) is { } item
                ? assets.CreatureTemplates?.ResolveTemplate(item) : null;
            var mounted = (actor.BaseState.Flags & 2) != 0 && actor.MountPartnerReference is > 0;
            var motion = GameplayCastMotion.Select(cast.Code, actor.BaseState.ObjectType,
                template?.Class ?? SacredCreatureClass.Unknown, mounted);
            var speed = NetworkCastSpeed.ResolveForArt(assets, world, actor, cast.Code);
            return motion is { } slot && speed is > 0 ? new(slot, speed.Value * .01f, .2f) : null;
        }
        if (actor.SpecialMove is not { } special) return null;
        SacredEquipment? Equipment(int index) => world.Objects.TryGetValue(actor.Creature!.EquipmentReferences[index], out var equipped) &&
            (equipped.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 && equipped.Item is not null &&
            assets.Catalog.TryGetEquipmentDefinition(equipped.BaseState.ObjectType, out var definition) && !definition.IsAppearanceFallback
                ? definition : null;
        var vampire = actor.BaseState.ObjectType == VampiressForm.Vampire;
        var left = vampire ? null : Equipment(GoldCreatureStateLayout.LeftHandEquipmentIndex);
        var right = vampire ? null : Equipment(GoldCreatureStateLayout.RightHandEquipmentIndex);
        var stance = SacredAttackSpeedCalculator.WeaponStance(left, right);
        var specialMounted = (actor.BaseState.Flags & 2) != 0 && actor.MountPartnerReference is > 0;
        if (actor.BaseState.ObjectType is 6 or 7 && special.Code is >= 1030 and <= 1037)
            return GameplayVampiressArtMotion.Select(special.Code, actor.BaseState.Flags, specialMounted);
        if (GameplayDaemonTargetedArt.Handles(actor.BaseState.ObjectType, special.Code))
            return GameplayDaemonTargetedArt.Select(actor.BaseState.ObjectType, special.Code, specialMounted,
                world.Objects.TryGetValue(special.TargetReference, out var target) && assets.Catalog.GetItem(target.BaseState.ObjectType) is { } targetItem &&
                GameplayDaemonTargetedArt.IsTargetCategory((byte)targetItem.ModelDesc.Category));
        if (specialMounted) return null;
        var selected = actor.BaseState.ObjectType is 6 or 7 && (actor.BaseState.Flags & 0x2000) != 0 &&
            special.Code is 1073 or 1074 or 1075 && stance is not (7 or 12)
                ? GameplayVampiressArtMotion.Select(special.Code, actor.BaseState.Flags, false)
                : GameplayCombatArtMotion.SelectSpecialMove(special.Code, actor.BaseState.ObjectType, stance);
        if (selected is not { } art || art.RateSource == GameplayCombatArtRateSource.Fixed) return selected;
        var percent = art.RateSource == GameplayCombatArtRateSource.CastSpeed
            ? NetworkCastSpeed.ResolveForArt(assets, world, actor, special.Code)
            : NetworkAttackSpeed.Resolve(assets, world, actor, stance, left, right);
        return percent is > 0 ? art with { Speed = art.Speed *
            (art.RateSource == GameplayCombatArtRateSource.AttackSpeed ? Math.Min(220, (int)percent.Value) : percent.Value) * .01f } : null;
    }
}
