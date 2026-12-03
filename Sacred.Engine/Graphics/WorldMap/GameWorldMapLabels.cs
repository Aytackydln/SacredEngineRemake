using System.Numerics;
using Sacred.Engine.Graphics.GameUi;
using Sacred.Engine.Rendering;
using Sacred.World.Map;

namespace Sacred.Engine.Graphics.WorldMap;

internal static class GameWorldMapLabels
{
    // Ink on parchment, with a faint warm highlight rather than a bright HUD outline.
    private const uint Ink = 0xF21E241E;
    private const uint Highlight = 0x507CB4C8;

    public static void Draw(WorldMapFrame frame, int width, int height, GameUiFont font, GameUiDrawList draw)
    {
        if (frame.Annotations is not { } annotations) return;
        var viewportCenter = new Vector2(width, height) * 0.5f;
        var mapStart = viewportCenter - frame.Center * frame.Zoom;
        var mapEnd = mapStart + new Vector2(frame.Map.Width, frame.Map.Height) * frame.Zoom;
        var clipMin = Vector2.Max(Vector2.Zero, mapStart);
        var clipMax = Vector2.Min(new(width, height), mapEnd);
        if (clipMax.X <= clipMin.X || clipMax.Y <= clipMin.Y) return;
        draw.PushClipRect(clipMin, clipMax, true);
        foreach (var label in annotations.Labels)
        {
            // The native label path starts at the center of its integer grid cell.
            var anchor = WorldMapProjection.WorldToMap(label.WorldPosition + new Vector2(0.5f), frame.Map.Width, frame.Kind);
            if (anchor.X < 0 || anchor.Y < 0 || anchor.X >= frame.Map.Width || anchor.Y >= frame.Map.Height) continue;
            var screen = viewportCenter + (anchor - frame.Center) * frame.Zoom;
            var scale = frame.Zoom * (frame.Map.Width / 2048.0f);
            var extent = 180 * scale;
            if (screen.X + extent < 0 || screen.Y + extent < 0 || screen.X - extent > width || screen.Y - extent > height) continue;
            var textWidth = font.CalcTextSizeA(font.FontSize, float.PositiveInfinity, 0, label.Text).X;
            DrawText(draw, font, label, textWidth, screen + new Vector2(0, 0.7f), scale, Highlight);
            DrawText(draw, font, label, textWidth, screen, scale, Ink);
        }
        draw.PopClipRect();
    }

    private static void DrawText(GameUiDrawList draw, GameUiFont font, WorldMapLabel label,
        float textWidth, Vector2 anchor, float scale, uint color) =>
        font.Layout(font.FontSize, float.PositiveInfinity, 0, label.Text, draw, Vector2.Zero, color,
            position => anchor + WorldMapLabelTransform.Transform(position, textWidth,
                label.Curvature, label.AngleDegrees) * scale);
}
