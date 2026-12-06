using System.Linq;
using System.Numerics;
using System.Collections.Generic;
using Sacred.GameplayHost.World;
using Sacred.Engine.Scene;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkActorDiagnostics(SacredNetworkWorldBinding world, IGameplayResourceCatalog catalog,
    IReadOnlyDictionary<uint, NetworkActorModelEntry> actors, NetworkCreatureDeathConsumer deaths, NetworkActorModelPublication publication)
{
    public string DescribeNearbyActors()
    {
        var count = 0;
        foreach (var pair in actors)
        {
            var model = pair.Value.Actor.Model;
            if (Vector2.Distance(new(model.Position.X, model.Position.Y), world.LocalPosition) > 25) continue;
            if (!world.Replicas.Objects.TryGetValue(pair.Key, out var replica)) continue;
            var item = catalog.GetItem(replica.BaseState.ObjectType);
            EngineLog.WriteLine($"Nearby actor: ref {pair.Key}, resource {replica.BaseState.ObjectType}, item {item?.ModelName}; position {model.Position}; published {publication.Contains(model)}; flags {replica.BaseState.Flags:X8}; dead {replica.IsDead}; death-hidden {deaths.IsHidden(replica)}; surface {replica.BaseState.Surface}; highlighted {model.IsFocused}; combat ready {pair.Value.Actor.CombatReady}; clip {model.Geometry.Animation?.Animation.Name}.");
            count++;
        }
        return $"listed {count} loaded actors within 25 tiles";
    }

    public string DescribeSectorActors(ushort sector)
    {
        var replicas = world.Replicas;
        var sectorActors = replicas.Objects.Values.Where(actor => actor.BaseState.Sector == sector && actor.Creature is not null)
            .OrderBy(actor => actor.BaseState.ObjectReference).ToArray();
        var activeCount = 0;
        foreach (var actor in sectorActors)
        {
            var state = actor.BaseState;
            var loaded = actors.TryGetValue(state.ObjectReference, out var view);
            var visible = loaded && publication.Contains(view!.Actor.Model);
            var sectorFill = (actor.Creature!.Word2B7 & GoldCreatureStateLayout.SectorFillFlag) != 0;
            var active = (state.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0;
            if (active) activeCount++;
            EngineLog.WriteLine($"Sector actor: sector {sector}, ref {state.ObjectReference}, type {state.ObjectType}, owner {state.Owner}, " +
                $"relation {actor.Creature!.RelationClass}, HP {actor.CurrentHitPoints}/{actor.Values?.MaximumHitPoints}, surface {state.Surface}, " +
                $"flags 0x{state.Flags:X8}, model {loaded}, visible {visible}, dead {actor.IsDead}, FillSector {sectorFill}, active {active}.");
        }
        return $"sector {sector}: {activeCount} active actors, {sectorActors.Length - activeCount} retired, confirmed {replicas.Sectors.ContainsKey(sector)}, " +
            $"work complete {replicas.SectorWork.IsSectorComplete(sector)}";
    }
}
