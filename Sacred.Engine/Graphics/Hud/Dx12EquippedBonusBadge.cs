using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Sacred.Engine.Graphics.GameUi;
using Sacred.Inventory.Actors;
using Sacred.UI.Hud;
using Sacred.UI.Inventory;

namespace Sacred.Engine.Graphics.Hud;

internal static class Dx12EquippedBonusBadge
{
    public static void Build(EquipmentPanelAssets assets, EquipmentPanelLayout layout, EquippedBonusContent content, SacredGameActor actor,
        bool debugHover, GameUiFont font, IReadOnlyDictionary<string, int> textures, Vector2 origin, float scale, Vector2 viewport)
    {
        if (!content.HasBonuses(actor)) return;
        var frame = GameUiFrame.Current;
        var head = layout.Slots.First(slot => actor.EquipmentSlots[slot.Index].Type == EquipmentSlotType.Head);
        var cell = new Vector2(layout.Slots.Min(slot => slot.Position.X), head.Position.Y);
        var badgePosition = cell + (head.Art.Size - assets.BonusMask.Size) / 2;
        var bounds = new HudRectangle(badgePosition, assets.BonusMask.Size);
        var hovered = debugHover || bounds.Contains((frame.Pointer - origin) / scale);
        new Dx12UiArtwork(frame.Background, textures, origin, scale)
            .Draw(hovered ? assets.BonusMaskHovered : assets.BonusMask, badgePosition, size: bounds.Size);
        if (!hovered) return;

        const float fontSize = 17;
        const float wrap = 360;
        const float padding = 8;
        var rows = content.Build(actor).Select(line =>
            (Line: line, Size: font.CalcTextSizeA(fontSize, float.MaxValue, wrap, line.Text))).ToArray();
        if (rows.Length == 0) return;
        var size = new Vector2(rows.Max(row => row.Size.X) + 2 * padding,
            rows.Sum(row => MathF.Max(20, row.Size.Y)) + 2 * padding);
        var (position, popupScale) = ItemDescriptionPopupLayout.Place(debugHover ? origin + bounds.Maximum * scale : frame.Pointer, size, viewport, scale);
        var draw = frame.Foreground;
        draw.AddRectFilled(position, position + size * popupScale, ItemDescriptionFrame.BackgroundArgb);
        draw.AddRect(position, position + size * popupScale, 0xFF597787, 0, popupScale);
        var y = padding;
        foreach (var (line, measured) in rows)
        {
            draw.AddText(font, fontSize * popupScale, position + new Vector2(padding, y) * popupScale,
                ItemDescriptionPopupLayout.ToAbgr(line.Color), line.Text, wrap * popupScale);
            y += MathF.Max(20, measured.Y);
        }
    }
}
