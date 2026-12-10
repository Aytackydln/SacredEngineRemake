using System.Numerics;

namespace Sacred.UI.Inventory;

/// <summary>Transient item hover target. A console override allows pointer-free rendering checks.</summary>
public sealed class ItemHoverState
{
    public int? PointerSlot { get; private set; }
    public int? DebugSlot { get; private set; }
    public bool DebugEquipmentBonuses { get; private set; }
    public int? Slot => !DebugEquipmentBonuses && DebugBackpackItem is null ? DebugSlot ?? PointerSlot : null;
    public BackpackItem? DebugBackpackItem { get; private set; }
    public BackpackItem? BackpackItem => DebugEquipmentBonuses || DebugSlot.HasValue ? null : DebugBackpackItem ?? PointerBackpackItem;
    /// <summary>The hovered item's screen position, independent of the pointer within the hit area.</summary>
    public Vector2 Anchor { get; private set; }
    private BackpackItem? PointerBackpackItem { get; set; }

    public void Update(int? slot, Vector2 anchor) { PointerSlot = slot; PointerBackpackItem = null; Anchor = anchor; }
    public void UpdateBackpack(BackpackItem item, Vector2 anchor) { Update(null, anchor); PointerBackpackItem = item; }
    public void Override(int? slot) { Clear(); DebugSlot = slot; }
    public void OverrideBackpack(BackpackItem item) { Clear(); DebugBackpackItem = item; }
    public void OverrideEquipmentBonuses() { Clear(); DebugEquipmentBonuses = true; }
    public void Clear()
    {
        DebugEquipmentBonuses = false;
        PointerSlot = DebugSlot = null;
        PointerBackpackItem = DebugBackpackItem = null;
        Anchor = default;
    }
}
