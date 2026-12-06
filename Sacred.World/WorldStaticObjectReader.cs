using Sacred.Assets.World.Static;
using Sacred.Core.World;
using Sacred.Core.World.Sector;

namespace Sacred.World;

/// <summary>Reads authored object chains in native diagonal visitation order.</summary>
internal sealed class WorldStaticObjectReader(StaticPakArchive archive)
{
    private const int StaticChainMaxDepth = 4096;

    public void ReadChains(StaticObjectLayer staticObjects, List<StaticTileVisit> staticTileVisits)
    {
        LoadObjectChains(staticObjects.Add, () => staticObjects.Count, staticTileVisits);
    }

    public void ReadChains(WorldObjectLayer worldObjects, List<StaticTileVisit> staticTileVisits)
    {
        LoadObjectChains(worldObjects.Add, () => worldObjects.Count, staticTileVisits);
    }

    private void LoadObjectChains(
        Action<StaticWorldObject> addObject,
        Func<int> getInsertionOrder,
        List<StaticTileVisit> staticTileVisits)
    {
        staticTileVisits.Sort(static (left, right) =>
        {
            var depth = left.Depth.CompareTo(right.Depth);
            if (depth != 0)
                return depth;

            // Native drawLine walks left to right on a diagonal (tile index -= 63).
            return left.WorldX.CompareTo(right.WorldX);
        });

        var reached = new HashSet<uint>();
        foreach (var visit in staticTileVisits)
        {
            var localSeen = new HashSet<uint>();
            var staticId = visit.StaticHeadId;
            var depth = 0;
            while (staticId != 0 && depth < StaticChainMaxDepth)
            {
                if (!localSeen.Add(staticId))
                    break;

                var record = archive.Get(staticId);
                if (record is null)
                    break;

                if (!reached.Add(staticId))
                    break;

                addObject(new StaticWorldObject(
                    staticId,
                    record.Value.TypeId,
                    record.Value.Flags,
                    record.Value.SectorId,
                    record.Value.ProjectedX,
                    record.Value.ProjectedY,
                    record.Value.NextStaticId,
                    record.Value.SurfaceVisibilityState,
                    record.Value.HeightLevelId,
                    record.Value.SpriteParam2E,
                    record.Value.SpriteParam2F,
                    record.Value.OrientationOrFrame,
                    record.Value.AnimationFrameDurationTicks,
                    record.Value.AnimationFrameCount,
                    visit.Depth,
                    visit.WorldY,
                    visit.WorldX,
                    depth,
                    getInsertionOrder())
                {
                    IndoorAnchor = visit.IndoorAnchor,
                    GeometricHeightLayer = record.Value.GeometricHeightLayer
                });

                staticId = record.Value.NextStaticId;
                depth++;
            }
        }
    }
}

internal readonly record struct StaticTileVisit(int Depth, int WorldY, int WorldX, uint StaticHeadId)
{
    public (int X, int Y)? IndoorAnchor { get; init; }
}
