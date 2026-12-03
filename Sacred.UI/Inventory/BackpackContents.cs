using System;
using System.Collections.Generic;
using System.Numerics;
using Sacred.Core.Pax.Hero.Inventory;
using Sacred.Core.Runtime;
using Sacred.Inventory.Items;
using Sacred.UI.Hud;

namespace Sacred.UI.Inventory;

public readonly record struct BackpackPlacement(uint ObjectReference, int X, int Y, int Width, int Height);

public sealed record BackpackItem(BackpackPlacement Placement, SacredItemInstance Instance);

/// <summary>Read-only backpack presentation in saved cell order.</summary>
public sealed record BackpackContents(int Width, int Height, IReadOnlyList<BackpackItem> Items)
{
    public const float NativeCellSize = 32;
    public static BackpackContents Empty { get; } = new(SacredInventoryEntryLayout.DefaultWidth,
        SacredInventoryEntryLayout.DefaultHeight, Array.Empty<BackpackItem>());
    public float CellSize => MathF.Min(NativeCellSize,
        MathF.Min(InventoryTabsLayout.Width / Width, InventoryTabsLayout.ContentHeight / Height));

    public HudRectangle GetItemBounds(BackpackItem item)
    {
        var area = item.Placement;
        return new(new Vector2(area.X, area.Y) * CellSize, new Vector2(area.Width, area.Height) * CellSize);
    }

    public BackpackItem? HitTest(Vector2 local)
    {
        var cell = local / CellSize;
        if (cell.X < 0 || cell.X >= Width || cell.Y < 0 || cell.Y >= Height) return null;
        foreach (var item in Items)
        {
            var area = item.Placement;
            if (cell.X >= area.X && cell.X < area.X + area.Width &&
                cell.Y >= area.Y && cell.Y < area.Y + area.Height) return item;
        }
        return null;
    }

    public static IReadOnlyList<BackpackPlacement> ReadPlacements(SacredSavedInventory inventory)
    {
        var cellCount = (uint)inventory.Width * inventory.Height;
        if (cellCount == 0 || cellCount > SacredSavedInventoryLayout.CellCount)
            return Array.Empty<BackpackPlacement>();
        var items = new List<BackpackPlacement>();
        for (var index = 0; index < cellCount; index++)
        {
            var cell = inventory.GetCell(index);
            if (cell.ObjectReference == 0) continue;
            var x = index % inventory.Width;
            var y = index / inventory.Width;
            var width = cell.WidthOrAnchorX;
            var height = cell.HeightOrAnchorY;
            if (width == 0 || height == 0 || x + width > inventory.Width || y + height > inventory.Height) continue;
            items.Add(new(cell.ObjectReference, x, y, width, height));
        }
        return items.AsReadOnly();
    }
}
