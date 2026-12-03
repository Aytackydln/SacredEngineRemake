using System.Collections.Generic;
using System.Numerics;
using Sacred.Core.UI;
using Sacred.UI.Textures;

namespace Sacred.UI.Inventory;

/// <summary>Gold's inventory window trim, tab skin and backpack cell.</summary>
public sealed class InventoryPageArtwork
{
    public IReadOnlyList<EquipmentPanelDecoration> Frame { get; }
    public UiTextureRegion TabLeft { get; }
    public UiTextureRegion TabMiddle { get; }
    public UiTextureRegion TabRight { get; }
    public UiTextureRegion BackpackCell { get; }
    public UiTextureRegion CloseButton { get; }

    public InventoryPageArtwork(IReadOnlyList<SacredExecutableUiTextureDefinitionLayout> table)
    {
        // cUI_Inventory3 uses randomized variants of each middle trim. Use a stable set.
        Frame = BuildFrame(table);
        TabLeft = new(table[105]);
        TabMiddle = new(table[107]);
        TabRight = new(table[106]);
        BackpackCell = new(table[165]);
        // The original inventory is toggled from the taskbar. Use its sibling
        // map control's original close artwork for the explicit inventory button.
        CloseButton = new(table[table.Count > 1500 ? 232 : 224]);
    }

    private static IReadOnlyList<EquipmentPanelDecoration> BuildFrame(
        IReadOnlyList<SacredExecutableUiTextureDefinitionLayout> table)
    {
        var pieces = new List<EquipmentPanelDecoration>();
        for (var segment = 0; segment < 10; segment++)
        {
            var top = new UiTextureRegion(table[segment == 0 ? 5 : segment == 9 ? 12 : 23]);
            var bottom = new UiTextureRegion(table[segment == 0 ? 3 : segment == 9 ? 13 : 16]);
            var x = segment * 64;
            pieces.Add(new(top, new(x, -top.Anchor.Y)));
            pieces.Add(new(bottom, new(segment * 64, InventoryTabsLayout.ContentHeight - bottom.Anchor.Y)));
        }

        var y = 4f;
        for (var segment = 0; segment < 9; segment++)
        {
            var side = new UiTextureRegion(table[segment == 0 ? 32 : segment == 8 ? 33 : 29]);
            var rightAnchor = side.Authored.AnchorX2 == 0 ? 0 : side.Authored.AnchorX2 - side.Authored.U0;
            pieces.Add(new(side, new(InventoryTabsLayout.Width + 1 - rightAnchor, y)));
            y += side.Size.Y;
        }
        return pieces.AsReadOnly();
    }
}
