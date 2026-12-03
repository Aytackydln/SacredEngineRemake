using System.Linq;
using System.Numerics;
using Sacred.Inventory.Actors;
using Sacred.UI.Hud;

namespace Sacred.UI.Inventory;

public static class InventoryItemHoverLayout
{
    public static Vector2 BackpackAnchor(BackpackContents backpack, BackpackItem item, Vector2 viewport)
    {
        var bounds = backpack.GetItemBounds(item);
        return InventoryTabsLayout.ContentToScreen(bounds.Position + bounds.Size / 2, viewport);
    }

    public static Vector2? EquipmentAnchor(EquipmentUiState state, BottomHudState? hud, int slotIndex, Vector2 viewport)
    {
        var actor = state.Actor;
        if (actor is null || (uint)slotIndex >= (uint)actor.EquipmentSlots.Count) return null;
        var scale = BottomHudLayout.GetScale(viewport);
        var slot = state.IsOpen ? state.Layout?.Slots.FirstOrDefault(entry => entry.Index == slotIndex) : null;
        if (slot is not null)
            return InventoryPanelLayout.Origin(viewport) + (slot.Position + slot.Art.Size / 2) * scale;

        if (hud?.Layout is not { } layout || (uint)hud.SelectedWeaponSlot >= (uint)layout.QuickSlots.HandSlots.Count)
            return null;
        var equipment = actor.EquipmentSlots[slotIndex];
        if (equipment.Type is not (EquipmentSlotType.LeftHand or EquipmentSlotType.RightHand)) return null;
        var main = actor.EquipmentSlots.FirstOrDefault(entry => entry.Type == EquipmentSlotType.RightHand)?.Equipment;
        var offhand = actor.EquipmentSlots.FirstOrDefault(entry => entry.Type == EquipmentSlotType.LeftHand)?.Equipment;
        var hand = WeaponQuickSlotLayout.Items(main, offhand).FirstOrDefault(item => item.Hand == equipment.Type);
        return hand is null ? null :
            BottomHudLayout.ToScreen(layout.QuickSlots.HandSlots[hud.SelectedWeaponSlot].Position, viewport) +
            (WeaponSlotLayout.ItemCenter(hand.Equipment) + hand.Offset) * scale;
    }
}
