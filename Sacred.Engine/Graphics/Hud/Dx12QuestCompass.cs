using System;
using System.Numerics;
using Sacred.Engine.Graphics.GameUi;
using Sacred.UI.Hud;
using Sacred.UI.Textures;

namespace Sacred.Engine.Graphics.Hud;

internal static class Dx12QuestCompass
{
    public static void Draw(GameUiDrawList draw, UiTextureRegion needle, nint texture, Vector2 worldDirection, Vector2 viewport)
    {
        if (worldDirection.LengthSquared() < 0.01f) return;

        // Gold rotates the unflattened world bearing by a quarter turn for the up-facing artwork.
        var angle = MathF.Atan2(worldDirection.X + worldDirection.Y, worldDirection.X - worldDirection.Y) + MathF.PI / 2;
        var (sin, cos) = MathF.SinCos(angle);
        var radius = needle.Size / 2;
        Vector2 Corner(float x, float y) => BottomHudLayout.ToScreen(
            BottomHudLayout.QuestCompassCenter + new Vector2(x * cos - y * sin, x * sin + y * cos), viewport);

        var uvMin = needle.UvMinimum;
        var uvMax = needle.UvMaximum;
        draw.AddImageQuad(texture, Corner(-radius.X, -radius.Y), Corner(radius.X, -radius.Y),
            Corner(radius.X, radius.Y), Corner(-radius.X, radius.Y),
            uvMin, new(uvMax.X, uvMin.Y), uvMax, new(uvMin.X, uvMax.Y));
    }
}
