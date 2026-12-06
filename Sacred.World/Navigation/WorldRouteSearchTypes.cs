using System.Numerics;

namespace Sacred.World.Navigation;

internal readonly record struct TargetCandidate(
    TileCoordinate Tile,
    Vector2 Position,
    float DistanceSquared);

internal readonly record struct TileCoordinate(int X, int Y)
{
    public static TileCoordinate FromWorld(Vector2 world) =>
        new((int)MathF.Floor(world.X), (int)MathF.Floor(world.Y));

    public Vector2 ToWorld() => new(X + 0.5f, Y + 0.5f);
}

internal readonly record struct SearchBounds(int MinimumX, int MaximumX, int MinimumY, int MaximumY)
{
    public static SearchBounds Create(Vector2 start, Vector2 target, float zoom)
    {
        var safeZoom = Math.Max(zoom, 0.25f);
        var distance = Vector2.Distance(start, target);
        var detourPadding = Math.Clamp((int)MathF.Ceiling(MathF.Max(24.0f / safeZoom, distance * 0.5f)), 24, 96);
        return new SearchBounds(
            (int)MathF.Floor(MathF.Min(start.X, target.X)) - detourPadding,
            (int)MathF.Ceiling(MathF.Max(start.X, target.X)) + detourPadding,
            (int)MathF.Floor(MathF.Min(start.Y, target.Y)) - detourPadding,
            (int)MathF.Ceiling(MathF.Max(start.Y, target.Y)) + detourPadding);
    }

    public bool Contains(TileCoordinate tile) =>
        tile.X >= MinimumX && tile.X <= MaximumX &&
        tile.Y >= MinimumY && tile.Y <= MaximumY;
}
