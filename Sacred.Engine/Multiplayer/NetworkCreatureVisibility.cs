using System.Collections.Generic;
using System.Numerics;
using Sacred.Core.World;
using Sacred.Engine.Scene;
using Sacred.GameplayHost.World;
using Sacred.Network.Gameplay;
using Sacred.World;
using Sacred.World.Networking;
using Sacred.World.Particles;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkCreatureVisibility(SacredNetworkWorldBinding world, SceneState scene)
{
    private readonly List<GoldReplicatedObject> _creatures = [];
    private readonly HashSet<uint> _creatureReferences = [];

    /// <summary>Present outdoor creatures and creatures on the visible building floor.</summary>
    public List<GoldReplicatedObject> Gather(IGameplayObjectWorld gameplayObjects, WorldReceivedFxSystem? deathEffects)
    {
        var creatures = _creatures;
        var seen = _creatureReferences;
        creatures.Clear();
        seen.Clear();
        foreach (var pair in gameplayObjects.Objects)
            if (pair.Value.Replica is { } replica) AddCreature(creatures, seen, replica);
        if (deathEffects is { } effects)
        {
            var replicas = world.Replicas;
            foreach (var snapshot in effects.AwaitingActors)
            {
                if (!replicas.Objects.TryGetValue(snapshot.BaseState.ObjectReference, out var current) ||
                    current.InstanceVersion != snapshot.InstanceVersion) continue;
                AddCreature(creatures, seen, snapshot with { BaseState = snapshot.BaseState with
                    { Flags = snapshot.BaseState.Flags | GoldObjectLifecycleLayout.InactiveFlag } });
            }
        }
        var playerSlot = world.PlayerSlot;
        for (var index = 1; index < creatures.Count; index++)
        {
            if (creatures[index].BaseState.ObjectReference != playerSlot) continue;
            var player = creatures[index];
            creatures.RemoveAt(index);
            creatures.Insert(0, player);
            break;
        }
        return creatures;
    }

    private void AddCreature(List<GoldReplicatedObject> creatures, HashSet<uint> seen, GoldReplicatedObject candidate)
    {
        // The reference is claimed even when the candidate is filtered out, as DistinctBy before Where did.
        if (!seen.Add(candidate.BaseState.ObjectReference) || candidate.Creature is null) return;
        var state = candidate.BaseState;
        if (state.Surface == 0 || scene.Indoor.ActiveGroup is { } floor && floor.SurfaceLevel == state.Surface &&
            floor.TryGetAuthoredLocalTile(SacredWorldCoordinates.WorldToTile(state.X),
                SacredWorldCoordinates.WorldToTile(state.Y), out _, out _))
            creatures.Add(candidate);
    }

    public float HeightAt(uint reference, Vector2 point)
    {
        var floor = scene.Indoor.ActiveGroup;
        return floor is not null && world.Replicas.Objects.TryGetValue(reference, out var actor) &&
            actor.BaseState.Surface == floor.SurfaceLevel
            ? WorldElevationSampler.HeightAt(world.Sectors.Values, point, floor)
            : world.OutdoorHeightAt(point);
    }
}
