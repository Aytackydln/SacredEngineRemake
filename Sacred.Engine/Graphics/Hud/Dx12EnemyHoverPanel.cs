using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Sacred.Engine.Graphics.GameUi;
using Sacred.Core.Runtime;
using Sacred.Engine.Scene;
using Sacred.UI.Hud;
using Sacred.UI.Inventory;
using Sacred.UI.Textures;

namespace Sacred.Engine.Graphics.Hud;

internal static class Dx12EnemyHoverPanel
{
    public static int Draw(CreatureHoverReadout target, Vector2 viewport, GameUiFont font,
        IReadOnlyDictionary<int, UiTextureRegion> icons, IReadOnlyDictionary<string, int> textures, string levelLabel)
    {
        var scale = BottomHudLayout.GetScale(viewport);
        if (scale <= 0) return 0;
        const float height = 28;
        const float inset = 8;
        const float iconStep = 18;
        var alpha = SacredCreatureProtection.HoverIconAlpha(target.Protection);
        var iconCount = 0;
        for (var element = 0; element < CombatElementIcons.Count; element++)
            if (alpha[element] > 0) iconCount++;

        var level = $"{levelLabel} {target.Level}";
        var caption = string.IsNullOrWhiteSpace(target.ClassName) ? target.Name : $"{target.Name} · {target.ClassName}";
        var levelSize = 13 * scale;
        var captionSize = 17 * scale;
        var levelWidth = font.CalcTextSizeA(levelSize, float.MaxValue, 0, level).X / scale;
        var captionWidth = font.CalcTextSizeA(captionSize, float.MaxValue, 0, caption).X / scale;
        var maxCaptionWidth = 540 - levelWidth - iconCount * iconStep - inset * 4;
        captionSize *= MathF.Min(1, maxCaptionWidth / MathF.Max(1, captionWidth));
        captionWidth = MathF.Min(captionWidth, maxCaptionWidth);
        var labelWidth = levelWidth + captionWidth + inset * 3;
        var width = labelWidth + iconCount * iconStep + (iconCount > 0 ? inset : 0);

        var anchor = BottomHudLayout.ToScreen(new(512, 620), viewport);
        var origin = anchor - new Vector2(width * scale / 2, 0);
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        var draw = GameUiFrame.Current.Background;
        draw.AddRectFilled(origin, At(width, height), 0xEF252021, 5 * scale);
        draw.AddRect(origin, At(width, height), 0xAA8CA5B9, 5 * scale);
        const float healthInset = 3;
        var health = target.HealthFraction;
        var fillWidth = (labelWidth - 2 * healthInset) * health;
        if (fillWidth > 0)
        {
            // Gold 0x75C4FC sets the leading edge's RGB from the remaining health.
            const uint leftTint = 0xFF101040; // RGB #401010, packed for ImGui.
            var red = (uint)(64 + 119d * health);
            var greenBlue = (uint)(16 + 69d * health);
            var rightTint = 0xFF000000u | greenBlue << 16 | greenBlue << 8 | red;
            draw.AddRectFilledMultiColor(At(healthInset, healthInset), At(healthInset + fillWidth, height - healthInset),
                leftTint, rightTint, rightTint, leftTint);
        }
        var ringTint = ItemDescriptionPopupLayout.ToAbgr(0xFF000000u | target.LevelColor);
        var levelTint = ColorWithWarmHighlight(ringTint);
        draw.AddText(font, levelSize, At(inset, (height - levelSize / scale) * .5f), levelTint, level);
        draw.AddText(font, captionSize, At(inset * 2 + levelWidth, (height - captionSize / scale) * .5f),
            0xFFF9EEE2, caption);

        var art = new Dx12UiArtwork(draw, textures, origin, scale);
        var iconX = labelWidth;
        for (var element = 0; element < CombatElementIcons.Count; element++)
        {
            if (alpha[element] <= 0) continue;
            var icon = icons[CombatElementIcons.Resistance(element)];
            art.Draw(icon, new(iconX, (height - icon.Size.Y) / 2), 0xFFFFFFu | (uint)alpha[element] << 24);
            iconX += iconStep;
        }
        return iconCount;
    }

    private static uint ColorWithWarmHighlight(uint color)
    {
        static uint Blend(uint channel, float highlight) =>
            (uint)MathF.Round((channel & 255) * .35f + highlight * 255 * .65f);
        return 0xFF000000u | Blend(color, .89f) | Blend(color >> 8, .83f) << 8 |
            Blend(color >> 16, .72f) << 16;
    }

    public static bool ReadEnabled(string gameDirectory)
    {
        var path = Path.Combine(gameDirectory, "Settings.cfg");
        if (!File.Exists(path)) return true;
        foreach (var line in File.ReadLines(path))
        {
            var separator = line.IndexOf(':');
            if (separator >= 0 && line.AsSpan(0, separator).Trim().Equals("SHOW_ENEMYINFO", StringComparison.OrdinalIgnoreCase))
                return int.TryParse(line.AsSpan(separator + 1).Trim(), out var value) && value != 0;
        }
        return true;
    }
}
