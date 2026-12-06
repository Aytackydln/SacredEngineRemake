using System.Numerics;

namespace Sacred.World.Navigation;

/// <summary>Ranks occupiable target cells and refines a blocked click toward the requested point.</summary>
internal sealed class WorldClickTargetSearch(WorldCollisionResolver collision)
{
    private const int TargetSearchRadius = 8;
    private const int TargetPositionRefinementIterations = 12;
    private const float TargetContactPadding = 0.002f;

    public List<TargetCandidate> Find(
        TileCoordinate targetTile,
        Vector2 requestedTarget,
        SearchBounds bounds)
    {
        var candidates = new List<TargetCandidate>();
        for (var radius = 0; radius <= TargetSearchRadius; radius++)
        {
            for (var y = -radius; y <= radius; y++)
            for (var x = -radius; x <= radius; x++)
            {
                if (Math.Max(Math.Abs(x), Math.Abs(y)) != radius)
                    continue;

                var candidate = new TileCoordinate(targetTile.X + x, targetTile.Y + y);
                var center = candidate.ToWorld();
                if (bounds.Contains(candidate) &&
                    !collision.IsMovementBlocked(candidate.X, candidate.Y) &&
                    collision.CanOccupy(center))
                {
                    var position = ClosestOccupiablePoint(candidate, requestedTarget, center);
                    candidates.Add(new TargetCandidate(
                        candidate,
                        position,
                        Vector2.DistanceSquared(position, requestedTarget)));
                }
            }
        }

        candidates.Sort(static (left, right) => left.DistanceSquared.CompareTo(right.DistanceSquared));
        return candidates;
    }

    /// <summary>
    /// Keeps a blocked click as close as possible to the requested point. Falling back to the
    /// cell centre caused a visible half-tile horizontal jump on narrow walkways such as bridges.
    /// </summary>
    private Vector2 ClosestOccupiablePoint(
        TileCoordinate tile,
        Vector2 requestedTarget,
        Vector2 knownOccupiableCenter)
    {
        var inset = WorldCollisionResolver.CharacterRadius + TargetContactPadding;
        var desired = Vector2.Clamp(
            requestedTarget,
            new Vector2(tile.X + inset, tile.Y + inset),
            new Vector2(tile.X + 1.0f - inset, tile.Y + 1.0f - inset));
        if (collision.CanOccupy(desired))
            return desired;

        var occupiable = knownOccupiableCenter;
        var blocked = desired;
        for (var iteration = 0; iteration < TargetPositionRefinementIterations; iteration++)
        {
            var middle = (occupiable + blocked) * 0.5f;
            if (collision.CanOccupy(middle))
                occupiable = middle;
            else
                blocked = middle;
        }

        return occupiable;
    }
}
