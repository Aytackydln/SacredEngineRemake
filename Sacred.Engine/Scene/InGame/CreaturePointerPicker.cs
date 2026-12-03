using System;
using System.Numerics;
using Sacred.Assets.Executable;
using Sacred.GameplayHost.World;

namespace Sacred.Engine.Scene.InGame;

internal static class CreaturePointerPicker
{
    // Gold 0x44D3BB..0x44D3F8 expands each axis before the viewport zoom.
    private const float MinimumExtent = 35f;

    public static bool TryScore(SceneModel model, uint type, SacredCreatureSelectionDefinitions? definitions,
        SacredCamera camera, Vector2 pointer, int width, int height, out float score)
    {
        score = float.PositiveInfinity;
        if (!(pointer.X >= 0 && pointer.X < width && pointer.Y >= 0 && pointer.Y < height))
            return false;

        var dimensions = definitions?.ForCreature(type) ?? SacredCreatureSelectionDefinitions.Dimensions.Default;
        var anchor = model.RenderPosition;
        // Gold 0x44D0D1..0x44D17F projects two endpoints in model-camera space.
        // The base and top share the actor's current elevation.
        var first = anchor + GameplayProjectileCoordinates.ToScene(
            new(-dimensions.HalfWidth, dimensions.Height / 6 - dimensions.Offset, 0));
        var second = anchor + GameplayProjectileCoordinates.ToScene(
            new(dimensions.HalfWidth, -dimensions.Height - dimensions.Offset, 0));
        var transform = camera.View * camera.Projection;
        var projectedFirst = Project(first);
        var projectedSecond = Project(second);
        var center = (projectedFirst + projectedSecond) * 0.5f;
        var extent = Vector2.Max(Vector2.Abs(projectedSecond - projectedFirst),
            new(MinimumExtent * camera.GetViewportZoom(height)));
        var offset = pointer - center;
        if (!(MathF.Abs(offset.X) <= extent.X * 0.5f && MathF.Abs(offset.Y) <= extent.Y * 0.5f))
            return false;

        score = offset.LengthSquared();
        return true;

        Vector2 Project(Vector3 point)
        {
            var clip = Vector3.Transform(point, transform); // The scene camera is orthographic.
            return new((clip.X + 1) * width * 0.5f, (1 - clip.Y) * height * 0.5f);
        }
    }
}
