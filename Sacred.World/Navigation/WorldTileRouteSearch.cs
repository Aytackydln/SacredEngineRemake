using System.Numerics;

namespace Sacred.World.Navigation;

/// <summary>Runs one bounded tile search across the ranked click destinations.</summary>
internal sealed class WorldTileRouteSearch(WorldCollisionResolver collision)
{
    private const int MaximumSearchNodes = 48_000;
    private const int MaximumTargetCandidates = 16;
    private static readonly TileOffset[] Neighbours =
    [
        new(-1, -1), new(0, -1), new(1, -1),
        new(-1, 0),               new(1, 0),
        new(-1, 1),  new(0, 1),  new(1, 1)
    ];

    public bool TryFind(
        Vector2 start,
        TileCoordinate startTile,
        IReadOnlyList<TargetCandidate> candidates,
        Vector2 target,
        SearchBounds bounds,
        out List<TileCoordinate> route,
        out Vector2 selectedTarget)
    {
        var open = new PriorityQueue<TileCoordinate, float>();
        var cameFrom = new Dictionary<TileCoordinate, TileCoordinate>();
        var costs = new Dictionary<TileCoordinate, float> { [startTile] = 0.0f };
        open.Enqueue(startTile, EstimateCost(startTile, target));
        var targets = candidates.Take(MaximumTargetCandidates).Select((candidate, rank) => (candidate, rank))
            .ToDictionary(pair => pair.candidate.Tile);
        var bestRank = int.MaxValue;
        TargetCandidate? best = null;
        var traversable = new Dictionary<TileCoordinate, bool>();
        var closed = new HashSet<TileCoordinate>();

        var inspected = 0;
        while (open.TryDequeue(out var current, out _))
        {
            if (!closed.Add(current))
                continue;

            if (++inspected > MaximumSearchNodes)
                break;

            if (targets.TryGetValue(current, out var goal) && goal.rank < bestRank)
            {
                best = goal.candidate;
                bestRank = goal.rank;
                // The nearest occupiable target has been reached. Otherwise keep searching
                // for a closer candidate without restarting A* for each unreachable cell.
                if (bestRank == 0) break;
            }

            var currentWorld = current.ToWorld();
            foreach (var offset in Neighbours)
            {
                var next = new TileCoordinate(current.X + offset.X, current.Y + offset.Y);
                if (!bounds.Contains(next) || closed.Contains(next) || !CanTraverse(next))
                    continue;

                var nextWorld = next.ToWorld();
                var edgeStart = current == startTile ? start : currentWorld;
                if (!collision.CanMoveDirectly(edgeStart, nextWorld))
                    continue;

                var nextCost = costs[current] + Vector2.Distance(edgeStart, nextWorld);
                if (costs.TryGetValue(next, out var knownCost) && knownCost <= nextCost)
                    continue;

                costs[next] = nextCost;
                cameFrom[next] = current;
                open.Enqueue(next, nextCost + EstimateCost(next, target));
            }
        }

        if (best is { } found)
        {
            route = ReconstructRoute(cameFrom, found.Tile);
            selectedTarget = found.Position;
            return true;
        }
        route = [];
        selectedTarget = target;
        return false;

        bool CanTraverse(TileCoordinate tile)
        {
            if (traversable.TryGetValue(tile, out var allowed)) return allowed;
            allowed = !collision.IsMovementBlocked(tile.X, tile.Y) && collision.CanOccupy(tile.ToWorld());
            traversable[tile] = allowed;
            return allowed;
        }
    }

    private static List<TileCoordinate> ReconstructRoute(
        IReadOnlyDictionary<TileCoordinate, TileCoordinate> cameFrom,
        TileCoordinate current)
    {
        var route = new List<TileCoordinate> { current };
        while (cameFrom.TryGetValue(current, out var previous))
        {
            route.Add(previous);
            current = previous;
        }

        route.Reverse();
        return route;
    }

    private static float EstimateCost(TileCoordinate from, Vector2 requestedTarget) =>
        Vector2.Distance(from.ToWorld(), requestedTarget);

    private readonly record struct TileOffset(int X, int Y);
}
