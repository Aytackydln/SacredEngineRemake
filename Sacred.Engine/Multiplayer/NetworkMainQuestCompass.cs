using System;
using System.Buffers.Binary;
using System.Numerics;
using Sacred.Core.GameBin.Scripts;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

internal static class NetworkMainQuestCompass
{
    public static Vector2? Target(GoldWorldReplica world)
    {
        var data = MainJournal(world);
        if (data.IsEmpty || BinaryPrimitives.ReadUInt32LittleEndian(data[SacredScriptJournalLayout.StateOffset..]) is
            SacredScriptJournalLayout.SucceededState or SacredScriptJournalLayout.FailedState) return null;
        // Bank 1 and journal updates omit the four-byte runtime flags field.
        var compass = data[(SacredScriptJournalLayout.CompassBlockOffset - SacredScriptJournalLayout.RuntimeFlagsSize)..];
        var x = BinaryPrimitives.ReadUInt32LittleEndian(compass);
        var y = BinaryPrimitives.ReadUInt32LittleEndian(compass[4..]);
        if (x == SacredScriptJournalLayout.ObjectTargetMarker &&
            world.Objects.TryGetValue(y, out var target) &&
            (target.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0)
            return SacredNetworkPosition.ToTiles(target.BaseState);
        if (x is SacredScriptJournalLayout.ObjectTargetMarker or SacredScriptJournalLayout.ResourceTargetMarker)
        {
            x = BinaryPrimitives.ReadUInt32LittleEndian(compass[8..]);
            y = BinaryPrimitives.ReadUInt32LittleEndian(compass[12..]);
        }
        return (x != 0 || y != 0) && x <= int.MaxValue && y <= int.MaxValue ? new Vector2(x, y) : null;
    }

    public static uint? CreatureTarget(GoldWorldReplica world)
    {
        var journal = MainJournal(world);
        if (journal.IsEmpty ||
            BinaryPrimitives.ReadUInt32LittleEndian(journal[SacredScriptJournalLayout.StateOffset..]) != SacredScriptJournalLayout.InProgressState)
            return null;
        var target = journal[(SacredScriptJournalLayout.TargetXOffset - SacredScriptJournalLayout.RuntimeFlagsSize)..];
        var selector = BinaryPrimitives.ReadUInt32LittleEndian(target);
        var reference = BinaryPrimitives.ReadUInt32LittleEndian(target[4..]);
        if (selector == SacredScriptJournalLayout.ResourceTargetMarker)
            return world.FindScriptObject(reference);
        return selector == SacredScriptJournalLayout.ObjectTargetMarker ? reference : null;
    }

    private static ReadOnlySpan<byte> MainJournal(GoldWorldReplica world)
    {
        var slot = world.LocalPlayerSlot - 1;
        if ((uint)slot >= GoldActualQuestsLayout.SlotCount ||
            world.WorldBanks.ActualQuests.GetQuestWord(slot) is not { } index ||
            world.WorldBanks.Quests.Journal.Find(index) is not { } journal)
            return default;
        var data = journal.Data;
        return data.Length == GoldQuestLayout.JournalWireSize && BinaryPrimitives.ReadUInt32LittleEndian(data) == 3
            ? data : default;
    }
}
