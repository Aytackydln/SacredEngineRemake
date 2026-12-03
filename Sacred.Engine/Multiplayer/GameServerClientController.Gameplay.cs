using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Sacred.GameplayHost.Networking;
using Sacred.GameplayHost.World;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

/// <summary>Transport adapter. GameplayHost constructs and validates object interaction commands.</summary>
internal sealed partial class GameServerClientController : IGameplayNetworkTransport
{
    internal Task SendOwnedMeleeAsync(GoldMessage message, long heroInstance)
    {
        if (!IsWorldApproved || _connection is null || WorldReplicas.Session.IsPaused == true ||
            message.Sender != PlayerSlot || message.Origin != PlayerSlot || message.Opcode != GoldCombatLayout.BattleOpcode ||
            GoldCombatCodec.Decode(message).ObjectReference != PlayerSlot ||
            !WorldReplicas.Objects.TryGetValue(PlayerSlot, out var hero) || hero.InstanceVersion != heroInstance ||
            hero.BaseState.Owner != PlayerSlot || hero.IsDead || hero.Creature is not { IsSleeping: false } ||
            (hero.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0)
            throw new InvalidOperationException("Melee requires the current approved and active owned hero.");
        return _connection.SendAsync(message).AsTask();
    }

    internal Task SendMeleeContactAsync(GoldMessage message, long heroInstance, long targetInstance)
    {
        if (!IsWorldApproved || _connection is null || WorldReplicas.Session.IsPaused == true ||
            message.Sender != PlayerSlot || message.Origin != PlayerSlot || message.Opcode != GoldCombatLayout.DamageOpcode ||
            GoldCombatCodec.Decode(message) is not GoldCreatureDamageEvent hit || hit.AttackerReference != PlayerSlot ||
            !WorldReplicas.Objects.TryGetValue(PlayerSlot, out var hero) || hero.InstanceVersion != heroInstance ||
            hero.BaseState.Owner != PlayerSlot || hero.IsDead || hero.Creature is not { IsSleeping: false } ||
            (hero.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 ||
            !WorldReplicas.Objects.TryGetValue(hit.ObjectReference, out var victim) || victim.InstanceVersion != targetInstance ||
            victim.Creature is null || victim.IsDead || victim.BaseState.Surface != hero.BaseState.Surface ||
            (victim.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 ||
            !SacredNetworkCreatureRelations.AreEnemies(WorldReplicas, hero, victim))
            throw new InvalidOperationException("Melee contact requires the current owned hero and a living enemy on the same surface.");
        return _connection.SendAsync(message).AsTask();
    }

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
