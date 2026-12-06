using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.World.Objects;

namespace Sacred.World;

/// <summary>Projects authored script placements onto decoded sector coordinates.</summary>
internal sealed class WorldScriptObjectProjection(WorldObjectScriptIndex scripts)
{
    private const int SectorW = Sector.TileCount;
    private const int SectorH = Sector.TileCount;

    public void AddPlacements(WorldObjectLayer worldObjects, SectorCoord coord,
        IndoorAnchorLayer indoorAnchors)
    {
        foreach (var placement in scripts.GetPlacements(coord))
            worldObjects.Add(CreateScriptWorldObject(placement, coord, indoorAnchors, worldObjects.Count));
    }

    public IEnumerable<StaticWorldObject> GetSectorObjectPresentations(Sector sector) =>
        scripts.GetSectorPresentations(sector.Coord)
            .Select((placement, index) => CreateScriptWorldObject(placement, sector.Coord, sector.IndoorAnchors, index));

    public IEnumerable<StaticWorldObject> GetAuthoredObjectPresentations(Sector sector) =>
        sector.WorldObjects.Objects.Concat(GetSectorObjectPresentations(sector));

    public StaticWorldObject ProjectQuestPlacement(Sector sector, WorldObjectScriptPlacement placement, int? questNumber) =>
        CreateScriptWorldObject(placement, sector.Coord, sector.IndoorAnchors, 0) with { ScriptQuestNumber = questNumber };

    private static StaticWorldObject CreateScriptWorldObject(WorldObjectScriptPlacement placement, SectorCoord coord,
        IndoorAnchorLayer? indoorAnchors, int order) =>
        new StaticWorldObject(
                0x80000000u | placement.ScriptOffset, placement.TypeId, StaticObjectFlags.None, 0,
                0, 0, 0, 1, (byte)Math.Clamp(placement.WorldZ, 0, byte.MaxValue),
                0, 0, 0, 0, 0, 0, placement.WorldY, placement.WorldX, 0, order)
                {
                    PreciseWorldPosition = placement.PreciseWorldPosition,
                    UsesTileCellPosition = placement.UsesTileCellPosition,
                    ScriptFacingDegrees = placement.FacingDegrees,
                    ScriptEquipmentTypes = placement.EquipmentTypes,
                    ScriptCreatureLevel = placement.CreatureLevel,
                    ScriptCreatureAssignedLevel = placement.CreatureAssignedLevel,
                    ScriptCreatureAggression = placement.CreatureAggression,
                    ScriptCreatureBehavior = placement.CreatureBehavior,
                    ScriptNpcOverheads = placement.NpcOverheads,
                    ScriptName = placement.ScriptName,
                    ScriptDeathCallback = placement.DeathCallback,
                    ScriptUseCallback = placement.UseCallback,
                    DoorTriggerId = placement.Door?.Id,
                    IndoorAnchor = indoorAnchors?[placement.WorldX - coord.X * SectorW,
                        placement.WorldY - coord.Y * SectorH],
                    ScriptSurfaceLevel = (byte)Math.Clamp(placement.WorldZ, 0, byte.MaxValue)
                };
}
