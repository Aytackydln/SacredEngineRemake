using Sacred.Core.Pax.Hero.Inventory;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>Prepare the native quickbar hand changes against the current owned character and item references.</summary>
public static class WorldNetworkWeaponSets
{
    public static IReadOnlyList<GoldMessage> Prepare(GoldWorldReplica world, int slot) => Prepare(world, slot, null);

    public static IReadOnlyList<GoldMessage> Prepare(GoldWorldReplica world, int slot,
        (uint Offhand, uint MainHand)? storedHands)
    {
        if ((uint)slot >= SacredSavedInventoryLayout.ItemBarCount / SacredSavedItemBarRecordLayout.HandsPerSet)
            throw new ArgumentOutOfRangeException(nameof(slot));
        var owner = world.LocalPlayerSlot;
        if (owner == 0 || world.Session.IsPaused == true || !world.Objects.TryGetValue(owner, out var hero) ||
            hero.BaseState.Owner != owner || hero.Creature is not { IsSleeping: false } creature ||
            hero.IsDead || (hero.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0)
            throw new InvalidOperationException("Weapon switching requires the active owned hero.");
        if (world.FindInventory(owner) is not { } inventory ||
            (inventory.Flags & SacredSavedInventoryLayout.WeaponSwitchBlockedFlag) != 0)
            throw new InvalidOperationException("Weapon switching requires an available primary inventory.");

        const int left = GoldCreatureStateLayout.LeftHandEquipmentIndex;
        const int right = GoldCreatureStateLayout.RightHandEquipmentIndex;
        var offhand = storedHands?.Offhand ?? inventory.GetWeaponSetReference(slot, mainHand: false);
        var mainHand = storedHands?.MainHand ?? inventory.GetWeaponSetReference(slot, mainHand: true);
        RequireItem(offhand);
        RequireItem(mainHand);
        if (offhand != 0 && offhand == mainHand)
            throw new InvalidOperationException("A weapon set cannot equip the same item in both hands.");

        var messages = new List<GoldMessage>(4);
        if (creature.EquipmentReferences[left] != 0)
            messages.Add(GoldEquipmentRemovalCodec.Create(owner, owner, owner, left, 0));
        if (creature.EquipmentReferences[right] != 0)
            messages.Add(GoldEquipmentRemovalCodec.Create(owner, owner, owner, right, 0));
        if (offhand != 0)
            messages.Add(GoldEquipmentAssignmentCodec.Create(owner, owner, owner, left, offhand));
        if (mainHand != 0)
            messages.Add(GoldEquipmentAssignmentCodec.Create(owner, owner, owner, right, mainHand));
        return messages;

        void RequireItem(uint reference)
        {
            if (reference == 0) return;
            if (!world.Objects.TryGetValue(reference, out var item) || item.BaseState.Owner != owner ||
                (item.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 ||
                item.Item is not { } saved || saved.InventoryId != 0 && saved.InventoryId != owner)
                throw new InvalidOperationException($"Weapon set item {reference} is unavailable.");
        }
    }
}
