using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

internal static class WorldHostBankReplay
{
    public static void ApplyMissing(GoldWorldReplica replicas, byte slot, IReadOnlyList<GoldWorldBankSnapshot> banks)
    {
        foreach (var bank in banks)
        {
            if (replicas.WorldBanks.Current.ContainsKey(bank.Opcode)) continue;
            var message = GoldWorldBankCodec.Create(slot, slot, bank);
            replicas.Apply(new GoldWorldBankEvent(message, bank));
        }
    }
}
