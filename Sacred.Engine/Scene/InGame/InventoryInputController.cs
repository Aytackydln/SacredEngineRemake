using System;
using System.Numerics;
using Sacred.Engine.Platform;
using Sacred.Inventory.Actors;
using Sacred.UI.CombatArts;
using Sacred.UI.Hud;
using Sacred.UI.Inventory;

namespace Sacred.Engine.Scene.InGame;

/// <summary>Consumes inventory gestures before click-to-move without capturing the rest of the world.</summary>
internal sealed class InventoryInputController(EquipmentUiState state, InputState input, Func<Vector2> viewport)
{
    private bool _captured;
    private Target? _pressed;
    private SacredGameActor? _actor;
    private InventoryTab _tab;
    public BottomHudState? Hud { get; init; }
    public Action<int>? WeaponSlotSelected { get; set; }

    public void Update()
    {
        if (!ReferenceEquals(_actor, state.Actor) || _tab != state.ActiveTab)
        { _actor = state.Actor; _tab = state.ActiveTab; _captured = false; _pressed = null; state.ItemHover.Update(null, default); }
        if (state.Actor is null || input.ImGuiWantsMouse || Hud is not { Visible: true })
        { _captured = false; _pressed = null; state.ItemHover.Update(null, default); return; }
        var size = viewport();
        var contentPoint = InventoryTabsLayout.ToLocal(input.MousePosition, size) - InventoryTabsLayout.ContentOrigin;
        if (state.IsOpen && state.ActiveTab == InventoryTab.Inventory && state.Backpack.HitTest(contentPoint) is { } item)
            state.ItemHover.UpdateBackpack(item, InventoryItemHoverLayout.BackpackAnchor(state.Backpack, item, size));
        else if (HoverEquipment(input.MousePosition, size) is { } hover &&
            InventoryItemHoverLayout.EquipmentAnchor(state, Hud, hover, size) is { } anchor)
            state.ItemHover.Update(hover, anchor);
        else state.ItemHover.Update(null, default);
        if (input.PendingLeftClickPosition is { } point && Contains(point, size))
        {
            input.TryConsumeLeftClick(out _);
            _captured = true; _pressed = Hit(point, size);
        }
        var captured = _captured;
        if (_captured && input.ConsumeLeftMouseButtonReleased())
        {
            var released = Hit(input.MousePosition, size);
            if (_pressed?.Art is { } code && released?.QuickSlot is { } slot)
                Assign(code, slot);
            else if (_pressed is { } target && target == released)
            {
                if (target.Close.HasValue) state.SetOpen(false);
                else if (target.Tab is { } tab) state.SetTab(tab);
                else if (target.Art is { } art)
                {
                    var selected = state.CombatArts.Select(art);
                    EngineLog.WriteLine($"Debug input: combat art {art}; {(selected ? "selected for a quickslot" : "unlearned")}.");
                }
                else if (target.QuickSlot is { } quickSlot)
                {
                    if (state.CombatArts.SelectedCode is { } selected) Assign(selected, quickSlot);
                    else Hud.SelectedCombatArtSlot = quickSlot;
                    EngineLog.WriteLine($"Debug input: combat quickslot {quickSlot} selected.");
                }
                else if (target.WeaponSlot is { } weaponSlot) WeaponSlotSelected?.Invoke(weaponSlot);
                else if (target.Equipment is { } index)
                {
                    state.Select(index);
                    var equipment = state.Actor!.EquipmentSlots[index];
                    EngineLog.WriteLine($"Debug input: inventory slot {index}; {equipment.Type}; {equipment.Equipment?.Name ?? "empty"} selected.");
                }
            }
            _captured = false; _pressed = null;
        }
        else if (!input.IsLeftMouseButtonDown) { _captured = false; _pressed = null; }
        input.HudWantsMouse |= captured || Contains(input.MousePosition, size);
    }

    private bool Contains(Vector2 point, Vector2 size) =>
        state.IsOpen && (InventoryPanelLayout.Bounds(size).Contains(point) || InventoryTabsLayout.Bounds(size).Contains(point)) ||
        QuickSlot(point, size).HasValue || WeaponSlot(point, size).HasValue;

    private int? HoverEquipment(Vector2 point, Vector2 size)
    {
        if (state.IsOpen && state.Layout?.HitTest(point, size) is { } slot) return slot;
        if (Hud?.Layout is not { } layout || state.Actor is not { } actor ||
            (uint)Hud.SelectedWeaponSlot >= (uint)layout.QuickSlots.HandSlots.Count) return null;
        var bounds = BottomHudQuickSlotLayout.GetBounds(layout.QuickSlots.HandSlots[Hud.SelectedWeaponSlot], size);
        if (!bounds.Contains(point)) return null;
        int? left = null, right = null;
        for (var index = 0; index < actor.EquipmentSlots.Count; index++)
        {
            if (actor.EquipmentSlots[index].Instance is null) continue;
            if (actor.EquipmentSlots[index].Type == EquipmentSlotType.LeftHand) left = index;
            if (actor.EquipmentSlots[index].Type == EquipmentSlotType.RightHand) right = index;
        }
        if (!left.HasValue) return right;
        if (!right.HasValue) return left;
        return point.X < bounds.Position.X + bounds.Size.X / 2 ? left : right;
    }

    private int? QuickSlot(Vector2 point, Vector2 size)
    {
        if (Hud?.Layout is not { } layout) return null;
        for (var index = 0; index < layout.QuickSlots.CombatArtSlots.Count; index++)
            if (BottomHudQuickSlotLayout.GetBounds(layout.QuickSlots.CombatArtSlots[index], size).Contains(point)) return index;
        return null;
    }

    private Target? Hit(Vector2 point, Vector2 size)
    {
        if (WeaponSlot(point, size) is { } weapon) return new(WeaponSlot: weapon);
        if (QuickSlot(point, size) is { } slot) return new(QuickSlot: slot);
        if (!state.IsOpen) return null;
        if (state.Layout?.ContainsStatsClose(point, size) == true) return new(Close: CloseControl.CharacterSheet);
        if (InventoryTabsLayout.CloseBounds.Contains(InventoryTabsLayout.ToLocal(point, size)))
            return new(Close: CloseControl.InventoryTabs);
        if (state.Layout?.HitTest(point, size) is { } equipment) return new(Equipment: equipment);
        if (InventoryTabsLayout.HitTestTab(point, size) is { } tab) return new(Tab: tab);
        if (state.ActiveTab == InventoryTab.CombatArts && state.Actor is { } actor && InventoryTabsLayout.Bounds(size).Contains(point))
        {
            var local = InventoryTabsLayout.ToLocal(point, size) - InventoryTabsLayout.ContentOrigin;
            return CombatArtPanelLayout.HitTest(actor, local) is { } code ? new(Art: code) : null;
        }
        return null;
    }

    private int? WeaponSlot(Vector2 point, Vector2 size)
    {
        if (WeaponSlotSelected is null || Hud?.Layout is not { } layout) return null;
        var slots = layout.QuickSlots.HandSlots;
        for (var index = 0; index < slots.Count; index++)
            if (BottomHudQuickSlotLayout.GetBounds(slots[index], size).Contains(point)) return index;
        return null;
    }

    private void Assign(ushort code, int slot)
    {
        if (!state.CombatArts.Assign(code, slot, Hud?.Layout?.QuickSlots.CombatArtSlots.Count ?? 0)) return;
        Hud!.SelectedCombatArtSlot = slot;
        EngineLog.WriteLine($"Debug input: combat art {code} assigned to combat quickslot {slot}.");
    }

    private enum CloseControl { CharacterSheet, InventoryTabs }

    private readonly record struct Target(InventoryTab? Tab = null, int? Equipment = null, ushort? Art = null,
        int? QuickSlot = null, int? WeaponSlot = null, CloseControl? Close = null);
}
