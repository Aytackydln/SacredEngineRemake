using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Compared owned 5FBA40/5FCCB0 placement. The actor stays scheduled
/// and is linked to its resolved outdoor or indoor tile. Sector membership is a
/// separate runtime-interest gate applied by the caller.</summary>
internal static class WorldCreatureAmbientPlacement
{
    public static GoldPhysicalVector DrawEnteredDirection(SacredRandomSequence random)
    {
        var y = (float)((random.Next() % 101 - 50) * (double)0.02f);
        var x = (float)((random.Next() % 101 - 50) * (double)0.02f);
        return new(x, y, 0);
    }

    public static WorldCreatureInitialActor Place(WorldCreatureInitialActor actor, WorldCreatureLoadedPlacementPlan plan)
    {
        if (!actor.Node.Active || (actor.Base.Flags & 0x10000000) == 0 || actor.EquipmentReferences.Any(value => value != 0) ||
            (plan.Position.Surface == 0) != (plan.StaticSurfaceReference == 0) ||
            plan.Position.Surface == 0 && plan.TriggerReference != 0 ||
            !WorldCreatureLoadedPlacement.SupportsTile(plan.Tile, plan.Position, plan.StaticSurfaceReference))
            throw new NotSupportedException($"Owned placement requires the compared fresh actor and resolved tile: active {actor.Node.Active}, flags 0x{actor.Base.Flags:X8}, equipment {actor.EquipmentReferences.Count(value => value != 0)}, surface {plan.Position.Surface}, floor {plan.StaticSurfaceReference}, trigger {plan.TriggerReference}, behavior {plan.Tile.Properties.Behavior}.");
        var head = plan.Tile.WorldObjectChainHeadId;
        var placed = actor with
        {
            Base = actor.Base with { Sector = checked((ushort)plan.Position.Sector), X = plan.Position.X, Y = plan.Position.Y,
                Surface = checked((byte)plan.Position.Surface), Flags = actor.Base.Flags & ~0x102u, Word34 = plan.TriggerReference },
            StaticSurfaceReference = plan.StaticSurfaceReference,
            NextOnTile = head != 0 && head != actor.Base.ObjectReference ? head : actor.NextOnTile
        };
        plan.CommitHead(placed.Base.ObjectReference);
        return placed;
    }
}
