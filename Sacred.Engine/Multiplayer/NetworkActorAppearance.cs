using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sacred.Engine.Assets;
using Sacred.Inventory.Actors;
using Sacred.Inventory.Items;
using Sacred.Network.Gameplay;

namespace Sacred.Engine.Multiplayer;

/// <summary>Resolves received equipment instance references through current replicated item resources.</summary>
internal static class NetworkActorAppearance
{
    public static string Key(GoldReplicatedObject creature, GoldWorldReplica replicas) => BuildKey(creature, replicas, includeHands: true);

    public static string BodyKey(GoldReplicatedObject creature, GoldWorldReplica replicas) => BuildKey(creature, replicas, includeHands: false);

    private static string BuildKey(GoldReplicatedObject creature, GoldWorldReplica replicas, bool includeHands)
    {
        var key = new StringBuilder().Append(creature.BaseState.ObjectType);
        var references = creature.Creature!.EquipmentReferences;
        for (var index = 0; index < references.Length; index++)
        {
            if (!includeHands && IsHandIndex(index)) continue;
            var reference = references[index];
            key.Append(':').Append(reference).Append('/');
            if (replicas.Objects.TryGetValue(reference, out var item) &&
                (item.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 && item.Item is not null)
                key.Append(item.BaseState.ObjectType).Append('/').Append(item.ItemValuesVersion);
            else key.Append(0);
        }
        return key.ToString();
    }

    public static bool IsHandIndex(int index) =>
        index is GoldCreatureStateLayout.LeftHandEquipmentIndex or GoldCreatureStateLayout.RightHandEquipmentIndex;

    public static void UpdateHands(AssetManager assets, SacredGameActor actor, GoldReplicatedObject creature, GoldWorldReplica replicas)
    {
        var references = creature.Creature!.EquipmentReferences;
        var left = ResolveHand(references[GoldCreatureStateLayout.LeftHandEquipmentIndex]);
        var rightReference = references[GoldCreatureStateLayout.RightHandEquipmentIndex];
        var right = rightReference == references[GoldCreatureStateLayout.LeftHandEquipmentIndex] ? left : ResolveHand(rightReference);
        actor.Inventory.SetReceivedHands(left, right);
        actor.SetNativeMovementEquipment(actor.Inventory.EquippedItems);

        SacredItemInstance? ResolveHand(uint reference) =>
            replicas.Objects.TryGetValue(reference, out var item) &&
            (item.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 && item.Item is { } values &&
            assets.Catalog.TryGetEquipmentDefinition(item.BaseState.ObjectType, out var definition) && !definition.IsAppearanceFallback
                ? SacredItemInstance.FromNativeObjectRecords(definition, item.BaseState.ObjectType, values.ItemData, values.Records)
                : null;
    }

    public static SacredGameActor Create(AssetManager assets, GoldReplicatedObject creature, GoldWorldReplica replicas)
    {
        var item = assets.Catalog.GetItem(creature.BaseState.ObjectType)!.Value;
        var actor = assets.CreateNetworkActor(assets.CreatureTemplates?.ResolveTemplate(item));
        if (creature.BaseState.ObjectReference == replicas.LocalPlayerSlot && replicas.LocalCharacterValues is { } saved)
            actor.Progression.ImportNativeObjectValues(saved.Block08);
        else if (creature.Values is { IsFull: true } full)
            actor.Progression.ImportNativeObjectValues(full.FullBlock08);
        var instances = new Dictionary<uint, SacredItemInstance>();
        var references = creature.Creature!.EquipmentReferences;
        for (var index = 0; index < references.Length; index++)
        {
            if (!replicas.Objects.TryGetValue(references[index], out var equipped) ||
                (equipped.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 ||
                !assets.Catalog.TryGetEquipmentDefinition(equipped.BaseState.ObjectType, out var definition) || definition.IsAppearanceFallback) continue;
            var type = index switch
            {
                GoldCreatureStateLayout.LeftHandEquipmentIndex => EquipmentSlotType.LeftHand,
                GoldCreatureStateLayout.RightHandEquipmentIndex => EquipmentSlotType.RightHand,
                _ => EquipmentSlotRules.GetSlotType(definition)
            };
            var slots = actor.EquipmentSlots.Where(slot => EquipmentSlotRules.Accepts(slot.Type, type)).ToArray();
            var slot = type == EquipmentSlotType.Ring && index is >= 8 and <= 11
                ? slots.ElementAtOrDefault(index - 8)
                : type == EquipmentSlotType.Amulet && index is 6 or 7
                    ? slots.ElementAtOrDefault(index - 6) : slots.FirstOrDefault(slot => slot.Equipment is null);
            // Native slot authority permits offhand weapons. Shared inventory assignment
            // still removes the opposite hand when either weapon occupies both hands.
            if (equipped.Item is { } itemState)
            {
                if (!instances.TryGetValue(references[index], out var instance))
                    instances[references[index]] = instance = SacredItemInstance.FromNativeObjectRecords(definition, equipped.BaseState.ObjectType, itemState.ItemData, itemState.Records);
                if (slot is not null) actor.Inventory.EquipReceived(actor.EquipmentSlots.IndexOf(slot), instance);
            }
        }
        actor.SetNativeMovementEquipment(actor.Inventory.EquippedItems);
        return actor;
    }
}
