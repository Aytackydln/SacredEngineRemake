using System.Numerics;
using Sacred.World.Navigation;

namespace Sacred.World;

/// <summary>
/// Finds routes through the streamed WLDX grid and live door patches. Detour bounds
/// scale with both click distance and zoom, with one bounded search for target fallbacks.
/// </summary>
public sealed class WorldClickPathFinder(WorldCollisionResolver collision)
{
    private readonly WorldClickTargetSearch _targets = new(collision);
    private readonly WorldTileRouteSearch _search = new(collision);

    /// <summary>
    /// Returns a simplified route from the current location to the clicked location.
    /// A click on a blocker ends at the closest reachable navigation cell instead.
    /// </summary>
    public bool TryFindRoute(Vector2 start, Vector2 target, float zoom, out IReadOnlyList<Vector2> route)
    {
        if (collision.CanMoveDirectly(start, target))
        {
            route = [target];
            return true;
        }

        var bounds = SearchBounds.Create(start, target, zoom);
        var startTile = TileCoordinate.FromWorld(start);
        var targetCandidates = _targets.Find(TileCoordinate.FromWorld(target), target, bounds);
        if (targetCandidates.Count == 0 || !bounds.Contains(startTile))
        {
            route = Array.Empty<Vector2>();
            return false;
        }

        return TryBuildRoute(start, target, out route, startTile, targetCandidates, bounds);
    }

    private bool TryBuildRoute(Vector2 start, Vector2 target, out IReadOnlyList<Vector2> route, TileCoordinate startTile,
        List<TargetCandidate> targetCandidates, SearchBounds bounds)
    {
        if (!_search.TryFind(start, startTile, targetCandidates, target, bounds,
                out var tiles, out var selectedTarget))
        {
            route = Array.Empty<Vector2>();
            return false;
        }

        route = Simplify(start, selectedTarget, tiles);
        return route.Count > 0;
    }

    private IReadOnlyList<Vector2> Simplify(
        Vector2 start,
        Vector2 requestedTarget,
        IReadOnlyList<TileCoordinate> tileRoute)
    {
        var points = new List<Vector2>(tileRoute.Count + 2) { start };
        for (var index = 1; index < tileRoute.Count; index++)
        {
            var tile = tileRoute[index];
            points.Add(tile.ToWorld());
        }

        var finalPoint = collision.CanMoveDirectly(points[^1], requestedTarget)
            ? requestedTarget
            : points[^1];
        if (Vector2.DistanceSquared(points[^1], finalPoint) > float.Epsilon)
            points.Add(finalPoint);

        if (points.Count == 1)
            return Array.Empty<Vector2>();

        var simplified = new List<Vector2>(points.Count);
        var from = 0;
        while (from < points.Count - 1)
        {
            var to = points.Count - 1;
            while (to > from + 1 && !collision.CanMoveDirectly(points[from], points[to]))
                to--;

            simplified.Add(points[to]);
            from = to;
        }

        return simplified;
    }
}
