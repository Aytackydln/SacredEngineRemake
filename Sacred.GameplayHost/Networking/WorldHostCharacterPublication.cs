using Sacred.Core.Pak.Items;
using Sacred.GameplayHost.Equipment;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Builds the host's ordered character payloads from the current actor, equipment and inventories.</summary>
internal static class WorldHostCharacterPublication
{
    public static GoldParticipantCharacterUpload Create(GoldSavedCharacterReferencePlan plan,
        WorldCreatureInitialActor actor, IReadOnlyDictionary<uint, WorldEquipmentInitialItem> items,
        WorldHostSavedInventoryBinding inventories, Func<uint, ItemsPakEntry> descriptor, byte heroMode)
    {
        var hero = WorldCreatureHostSerialization.Write(actor, items, descriptor, heroMode);
        var states = new List<byte[]>();
        foreach (var record in plan.Source.Objects.Records)
        {
            if (record.IsEmpty) continue;
            var reference = plan.References[record.BaseState.ObjectReference];
            states.Add(WorldEquipmentSavedSerialization.Write(items[reference], descriptor(record.BaseState.Resource)).ToPayload());
        }
        return GoldParticipantCharacterUpload.Create(plan, states, hero.ToPayload(), inventories.Primary.Inventory,
            inventories.Shared.Inventory);
    }
}
