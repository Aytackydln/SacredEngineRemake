using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>The submitted world data retained together for replica binding after approval.</summary>
internal sealed class WorldHostInitialWorldSnapshot(GoldMessage[] startupObjects, GoldMessage[] containers,
    GoldWorldBankSnapshot[] banks, GoldMessage[] callbacks)
{
    public int SectorPublicationCount => containers.Length + callbacks.Length;

    public void Apply(GoldWorldReplica replicas, byte slot)
    {
        GoldGameDispatcher.Dispatch(startupObjects, replicas.Apply);
        GoldGameDispatcher.Dispatch(containers, replicas.Apply);
        WorldHostBankReplay.ApplyMissing(replicas, slot, banks);
        GoldGameDispatcher.Dispatch(callbacks, replicas.Apply);
    }
}
