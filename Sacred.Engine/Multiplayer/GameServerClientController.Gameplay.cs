using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Sacred.GameplayHost.Networking;
using Sacred.GameplayHost.World;
using Sacred.Network.Protocol;

namespace Sacred.Engine.Multiplayer;

/// <summary>Transport adapter. GameplayHost constructs and validates object interaction commands.</summary>
internal sealed partial class GameServerClientController : IGameplayNetworkTransport
{
    Task IGameplayNetworkTransport.SendGameplayAsync(GoldMessage message)
    {
        if (!IsParticipantWorldApproved || _connection is null || message.Sender != PlayerSlot || message.Origin != PlayerSlot)
            throw new InvalidOperationException("Gameplay send requires the active approved participant identity.");
        return _connection.SendAsync(message).AsTask();
    }

    public (IReadOnlyList<GoldMessage> Messages, Task<(int Sent, string? Error)> Completion) SendWeaponSet(int slot,
        (uint Offhand, uint MainHand)? storedHands)
    {
        if (!IsWorldApproved || _connection is null || WorldReplicas.LocalPlayerSlot != PlayerSlot)
            throw new InvalidOperationException("Weapon switching requires the current approved identity.");
        var messages = WorldNetworkWeaponSets.Prepare(WorldReplicas, slot, storedHands);
        var connection = _connection;
        return (messages, SendChangesAsync());

        async Task<(int Sent, string? Error)> SendChangesAsync()
        {
            var sent = 0;
            try
            {
                foreach (var message in messages)
                {
                    await connection.SendAsync(message).ConfigureAwait(false);
                    sent++;
                }
                return (sent, null);
            }
            catch (Exception error) { return (sent, error.Message); }
        }
    }
}
