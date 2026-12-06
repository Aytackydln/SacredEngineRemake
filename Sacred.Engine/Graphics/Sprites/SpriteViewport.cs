
namespace Sacred.Engine.Graphics.Sprites;

internal static class SpriteViewport
{
    public static bool Intersects(
        float x,
        float y,
        float width,
        float height,
        int renderWidth,
        int renderHeight) =>
        x < renderWidth && y < renderHeight && x + width > 0.0f && y + height > 0.0f;
}
