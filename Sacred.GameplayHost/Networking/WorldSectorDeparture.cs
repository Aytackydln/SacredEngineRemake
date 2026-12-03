using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

internal sealed record WorldSectorDeparture(IReadOnlyList<GoldMessage> Releases, GoldMessage[] LocalRemovals)
{
    // Gold 0x495687 excludes the retained objects with base flag 1.
    internal static bool IsTransient(GoldObjectBaseState state) => state.ObjectReference > 16 &&
        (state.Flags & 0x90000001u) == 0x90000000u;

    internal static WorldSectorDeparture Prepare(GoldWorldReplica replicas, ushort sector,
        IEnumerable<GoldObjectBaseState> localObjects)
    {
        // Effects and water creatures publish before Gold sets their local
        // transient bit. Include their actual local runtime records.
        var local = localObjects.Where(state => state.Sector == sector && IsTransient(state))
            .Select(state => state.ObjectReference).ToHashSet();
        var releases = new List<GoldMessage>();
        var removals = new List<GoldMessage>();
        var retired = new HashSet<uint>();
        foreach (var obj in replicas.Objects.Values)
        {
            var state = obj.BaseState;
            if (state.Sector != sector || (!IsTransient(state) && !local.Contains(state.ObjectReference)) ||
                (state.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0) continue;
            var reference = state.ObjectReference;
            releases.Add(GoldObjectLifecycleCodec.CreateRelease(replicas.LocalPlayerSlot, reference));
            if (obj.Creature is { } creature)
                foreach (var item in creature.EquipmentReferences[..18])
                    if (item != 0 && replicas.Objects.ContainsKey(item)) Retire(item);
            Retire(reference);
        }
        return new(releases, removals.ToArray());

        void Retire(uint reference)
        {
            if (retired.Add(reference))
                removals.Add(GoldObjectLifecycleCodec.CreateRelease(replicas.LocalPlayerSlot, reference) with
                    { Opcode = GoldObjectLifecycleLayout.ImmediateRemoveOpcode });
        }
    }
}
