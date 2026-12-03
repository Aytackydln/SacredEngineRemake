using System.Numerics;
using Sacred.UI.Hud;

namespace Sacred.UI.Inventory;

/// <summary>Lower-left backpack/art pages, independent of the right-hand character column.</summary>
public static class InventoryTabsLayout
{
    public const float Width = 640;
    public const float ContentHeight = 256;
    public const float TabHeight = 43;
    private const float TabWidth = 128;
    private const float TabGap = 16;
    private const float TabLabelHeight = 24;
    public const float Height = TabHeight + ContentHeight;
    public static Vector2 ContentOrigin => new(0, TabHeight);

    public static Vector2 Origin(Vector2 viewport) => new(0,
        viewport.Y - (768 - (392 - TabHeight)) * BottomHudLayout.GetScale(viewport));
    public static Vector2 ContentToScreen(Vector2 local, Vector2 viewport) =>
        Origin(viewport) + (ContentOrigin + local) * BottomHudLayout.GetScale(viewport);
    public static HudRectangle Bounds(Vector2 viewport) =>
        new(Origin(viewport), new Vector2(Width, Height) * BottomHudLayout.GetScale(viewport));
    public static HudRectangle TabBounds(InventoryTab tab) =>
        new(new Vector2((int)tab * (TabWidth + TabGap), 7), new(TabWidth, TabLabelHeight));
    public static HudRectangle CloseBounds => new(new(Width - 32, 4), new(28));
    public static Vector2 ToLocal(Vector2 point, Vector2 viewport) =>
        (point - Origin(viewport)) / BottomHudLayout.GetScale(viewport);

    public static InventoryTab? HitTestTab(Vector2 point, Vector2 viewport)
    {
        var local = ToLocal(point, viewport);
        if (TabBounds(InventoryTab.Inventory).Contains(local)) return InventoryTab.Inventory;
        if (TabBounds(InventoryTab.CombatArts).Contains(local)) return InventoryTab.CombatArts;
        return null;
    }
}
