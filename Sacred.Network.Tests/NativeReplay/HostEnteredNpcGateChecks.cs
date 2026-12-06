using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

internal static class HostEnteredNpcGateChecks
{
    public static int Run(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root,"native-host-entered-npc-gate");
        var creation = SacredScriptCreatureCreationReader.Read(new(0x2aa6be,HostSectorInitializationChecks.Bytes(proof.RootElement,"command_hex")),
            _ => throw new Exception("Reached command must have literal placement."));
        var checks = 0;
        Check(!SacredScriptCreatureEntryPolicy.SkipMultiplayerEntry(creation,true,uint.MaxValue,1) && creation.HasExplicitBehavior && creation.Behavior == 0x4000,
            "actual explicit behavior bypasses the native setting-1 early return");
        var descriptors = proof.RootElement.GetProperty("descriptors");
        var categories = creation.EquipmentTypes.Select(resource => MemoryMarshal.Read<ItemsPakEntryModelDescLayout>(
            Convert.FromHexString(descriptors.GetProperty(resource.ToString()).GetString()!)).Category).ToArray();
        Check(categories.SequenceEqual(new[] { SacredItemCategory.Shield,SacredItemCategory.Weapon }), "authored equipment requires Shield then Weapon, in source order");
        foreach (var row in proof.RootElement.GetProperty("cases").EnumerateArray())
        {
            var call = row.GetProperty("factory"); var position = HostSectorInitializationChecks.Bytes(call,"position_hex");
            Check(call.GetProperty("entry").GetString() == "0x5fba40" && call.GetProperty("args")[0].GetUInt32() == creation.TypeId &&
                (call.GetProperty("args")[4].GetUInt32() & 255) == 1, "actual loaded positioned factory and low-byte owned argument");
            Check(creation.WorldPosition!.Value.X == BinaryPrimitives.ReadInt32LittleEndian(position.AsSpan(4)) &&
                creation.WorldPosition.Value.Y == BinaryPrimitives.ReadInt32LittleEndian(position.AsSpan(8)) &&
                BinaryPrimitives.ReadUInt16LittleEndian(position) == 2503 && position[12] == 0,
                "actual world-position precedence and original grid select second requested sector");
            var random = new SacredRandomSequence(row.GetProperty("seed").GetUInt32()); random.Next();
            Check(row.GetProperty("draws").GetInt32() == 1 && random.State == row.GetProperty("rng_after").GetUInt32(),
                "one predecode facing draw precedes the first factory, without claiming completed construction");
        }
        using var equipment = HostSectorInitializationChecks.Read(root,"native-host-entered-npc-equipment-gate");
        foreach (var row in equipment.RootElement.GetProperty("cases").EnumerateArray())
        {
            var call = row.GetProperty("equipment_factory");
            var arguments = call.GetProperty("arguments");
            Check(call.GetProperty("entry").GetString() == "0x5fb530" && arguments[0].GetUInt32() == creation.EquipmentTypes[0] &&
                arguments.EnumerateArray().Skip(1).All(value => value.GetUInt32() == 0),
                "first authored Shield factory has zero placement/publication/owned arguments despite its owned parent NPC");
            Check(row.GetProperty("publications").GetArrayLength() == 0 && row.GetProperty("players").GetUInt32() == 1 &&
                row.GetProperty("hero_queries").GetInt32() == 4,
                "current level completes with actual supplied hero/player inputs before equipment construction or publication");
        }
        return checks;
        void Check(bool value,string reason) { if (!value) throw new Exception("Entered NPC gate: " + reason); checks++; }
    }

    public static int CheckOutdoorAnimals(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-host-entered-outdoor-animals");
        var sector = proof.RootElement.GetProperty("sector").GetUInt16();
        var resources = new GoldScriptResourceReplica();
        var checks = 0;
        foreach (var row in proof.RootElement.GetProperty("cases").EnumerateArray())
        {
            var creation = SacredScriptCreatureCreationReader.Read(new(row.GetProperty("source_offset").GetInt32(),
                HostSectorInitializationChecks.Bytes(row, "command_hex")),
                _ => throw new InvalidDataException("Outdoor animal placement must be literal."));
            var creatureClass = (SacredCreatureClass)row.GetProperty("creature_class").GetByte();
            var name = WorldScriptCreatureResourceNames.Resolve(creation.Name, resources, null);
            if (WorldScriptEnteredCreatureGate.RequireProfile(creation, creatureClass, creation.EquipmentTypes.Count, resources, null) !=
                WorldScriptEnteredCreatureProfile.OutdoorAmbient ||
                SacredScriptCreatureEntryPolicy.SkipMultiplayerEntry(creation, true, name, 2) ||
                !SacredScriptCreatureEntryPolicy.SkipMultiplayerEntry(creation, true, name, 1))
                throw new InvalidDataException("The outdoor animal must use the existing bandwidth-sensitive entry gate.");

            var publications = row.GetProperty("publications");
            var packet = publications[0];
            var actor = (GoldObjectEvent)GoldGameEventDecoder.Decode(new(packet.GetProperty("opcode").GetUInt16(), 1, 1, 0, Wire(packet)));
            var position = HostSectorInitializationChecks.Bytes(row, "position_hex");
            var target = new GoldObjectPosition(BinaryPrimitives.ReadInt32LittleEndian(position.AsSpan(4)),
                BinaryPrimitives.ReadInt32LittleEndian(position.AsSpan(8)), position[12], sector);
            if (publications.GetArrayLength() != 1 || actor.BaseState.Flags != row.GetProperty("base_flags").GetUInt32() ||
                actor.BaseState.ObjectType != creation.TypeId || actor.BaseState.Owner != 1 || actor.Position != target ||
                creation.WorldPosition is not { } authored || target.X != authored.X || target.Y != authored.Y ||
                actor.CreatureState is not { } creature || creature.Word1F0 != row.GetProperty("relation_class").GetUInt32() ||
                creature.Word1F4 != row.GetProperty("behavior_flags").GetUInt32() ||
                creature.Word200 != row.GetProperty("runtime_flags").GetUInt32() ||
                creature.EquipmentReferences.ToArray().Any(reference => reference != 0))
                throw new InvalidDataException("The animal publication differs from the original entered actor.");
            checks++;
        }
        return checks;
    }

    public static byte[] OutdoorAnimalWireExample(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-host-entered-outdoor-animals");
        return Wire(proof.RootElement.GetProperty("cases")[0].GetProperty("publications")[0]);
    }

    private static byte[] Wire(JsonElement packet) =>
        [.. HostSectorInitializationChecks.Bytes(packet, "prefix_hex"), .. HostSectorInitializationChecks.Bytes(packet, "payload_hex")];
}
