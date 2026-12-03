using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sacred.Assets.Paks.Weapon;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.GameplayHost.Equipment;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Network.Tests.Infrastructure;

namespace Sacred.Network.Tests;

[TestClass, TestCategory("Installed")]
public sealed class HostSectorInitNpcReplayTests
{
    [TestMethod]
    public void ScriptedSectorActorsAndEquipmentMatchNativePublication()
    {
        var installation = Environment.GetEnvironmentVariable("SACRED_GAME_DIRECTORY") ?? @"E:\SteamLibrary\steamapps\common\Sacred Gold";
        if (!File.Exists(Path.Combine(installation, "Sacred.exe"))) Assert.Inconclusive("Installed Gold data required.");
        var sectors = SacredSectorIndex.Read(Path.Combine(installation, "World", "sectors.keyx"));
        var assets = WorldScriptCreatureAssets.Load(installation, SacredObjectTemplateArchive.Load(installation), sectors);
        foreach (var evidence in new[] { "native-host-sector-init-npcs", "native-host-sector-init-unarmed",
            "native-host-entered-weapon-first", "native-host-entered-single-weapon", "native-bellevue-enter-passive" })
        {
            using var document = HostSectorInitializationChecks.Read(RepositoryFiles.Root, evidence);
            foreach (var row in document.RootElement.GetProperty("cases").EnumerateArray())
            {
                var descriptor = assets.Objects.GetItem(row.GetProperty("type").GetUInt32());
                var template = assets.Creatures.ResolveTemplate(descriptor)!;
                var references = new GoldObjectReferencePool();
                var weaponType = row.GetProperty("weapon");
                var owned = (row.GetProperty("flags").GetUInt32() & 0x10000000u) != 0;
                uint[] equipmentTypes = row.TryGetProperty("shield", out var shieldType) ? [weaponType.GetUInt32(), shieldType.GetUInt32()]
                    : weaponType.ValueKind == JsonValueKind.Number ? [weaponType.GetUInt32()] : [];
                var grants = new byte[4 * (equipmentTypes.Length + 1)];
                for (var i = 0; i <= equipmentTypes.Length; i++) grants[i * 4] = checked((byte)(86 + i));
                references.Apply(GoldReferenceBatch.FromPayload(grants));
                var counter = new WorldObjectAllocationCounter(69);
                var random = new SacredRandomSequence(row.GetProperty("seed").GetUInt32());
                var facing = random.Next() % 361;
                var factory = new WorldCreatureInitialFactory(assets.Results, assets.Construction, references, counter, random, 1, 1);
                var actor = factory.Create(template, descriptor, 1000, 1, true, owned);
                var native = row.GetProperty("publications");
                var body = HostSectorInitializationChecks.Bytes(native[0], "payload_hex");
                var position = GoldObjectBaseState.FromPayload(body);
                var passive = evidence == "native-bellevue-enter-passive";
                Assert.IsTrue(sectors.TryGetSector(position.Sector, out var sector));
                var tiles = assets.ReadOutdoorTiles!(position.Sector, sector);
                var tileIndex = row.GetProperty("changed_tiles")[0].GetInt32();
                uint tileHead = 0;
                var placement = new WorldCreatureLoadedPlacementPlan(new(position.X, position.Y, position.Surface, position.Sector),
                    0, 0, WldxTileRecord.FromBytes(tiles.AsSpan(tileIndex * 32)), value => tileHead = value);
                actor = owned ? WorldCreatureAmbientPlacement.Place(actor, placement) : WorldCreatureLoadedPlacement.PlaceActive(actor, placement);
                Assert.AreEqual(actor.Base.ObjectReference, tileHead);
                actor = WorldCreatureScriptPose.Apply(actor, facing);
                actor = WorldCreatureScriptControl.Apply(actor, passive ? 0x400u : owned ? 0x4000u : 1u,
                    passive ? 0 : owned ? -1 : 1, -1);
                var level = WorldCreatureAutomaticLevel.Select(new(4, [], 0, 0, 0, true, true, 1, 4), 1, true, false,
                    assets.Levels, assets.Progression, assets.AutomaticLevelDefinitions!.Tuning, assets.Results.StartupPrecision, random.Next);
                actor = WorldCreatureScriptLevel.ApplyAutomaticRequested(actor, template, checked((ushort)level.RequestedLevel), assets.Results,
                    assets.Levels, assets.Progression, assets.LevelDefinitions, 1, 1, true, 4, 1);
                var equipment = new WorldEquipmentInitialFactory(references, counter, factory.Activation, 1);
                foreach (var type in equipmentTypes)
                {
                    var item = equipment.Create(assets.Objects.GetItem(type), assets.Objects.GetInstance(type), 1, true);
                    WorldScriptCreatureEquipmentValues.Apply(item, BinaryPrimitives.ReadUInt16LittleEndian(actor.Component.Values.AsSpan(78)),
                        1, assets.Equipment!, random, assets.Results.StartupPrecision);
                    actor = WorldCreatureInitialEquipmentInstallation.Apply(actor, item, type, assets.Equipment!, assets.EquipmentSlots!, equipment.Items, true);
                }
                if (owned) actor = actor with { Base = actor.Base with { Flags = actor.Base.Flags | 0x80000000u } };
                if (passive) actor = actor with { RuntimeFlags = actor.RuntimeFlags | GoldCreatureStateLayout.AmbientOwnershipFlag };
                actor = WorldCreatureEquippedResults.Apply(actor, template, assets.Results, assets.Equipment!, equipment.Items, 1, 1, true, 1);
                var state = WorldCreatureInitialSerialization.Write(actor, descriptor, equipment.Items, assets.Objects.GetItem);
                var messages = WorldCreatureInitialPublication.Prepare(actor, state, equipment.Items, assets.Objects.GetItem);
                Assert.AreEqual(row.GetProperty("rng_after").GetUInt32(), random.State);
                Assert.AreEqual(0, references.Available);
                Assert.AreEqual(native.GetArrayLength(), messages.Count);
                for (var i = 0; i < messages.Count; i++)
                {
                    var expected = HostSectorInitializationChecks.Bytes(native[i], "payload_hex");
                    expected.AsSpan(GoldPhysicalStateLayout.SelectedVectorOffset, 12).Clear();
                    var opcode = native[i].GetProperty("opcode").GetUInt16();
                    Assert.AreEqual(opcode, messages[i].Opcode);
                    CollectionAssert.AreEqual(GoldObjectStateCodec.Create(opcode, 1, expected).Payload, messages[i].Payload,
                        $"{evidence}, NPC {descriptor.ItemIndex}, seed {row.GetProperty("seed")}, opcode {opcode:X}");
                }
            }
        }
    }

    internal static byte[] UnarmedWireExample(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-host-sector-init-unarmed");
        var row = proof.RootElement.GetProperty("cases").EnumerateArray()
            .First(value => value.GetProperty("weapon").ValueKind == JsonValueKind.Null);
        return GoldObjectStateCodec.Create(0x16f, 1,
            HostSectorInitializationChecks.Bytes(row.GetProperty("publications")[0], "payload_hex")).Payload;
    }

    internal static byte[] WeaponFirstWireExample(string root, int publication)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-host-entered-weapon-first");
        var state = proof.RootElement.GetProperty("cases")[0].GetProperty("publications")[publication];
        return GoldObjectStateCodec.Create(state.GetProperty("opcode").GetUInt16(), 1,
            HostSectorInitializationChecks.Bytes(state, "payload_hex")).Payload;
    }

    internal static byte[] EnteredGroundExitWireExample(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-bellevue-enter-passive");
        var state = proof.RootElement.GetProperty("cases").EnumerateArray()
            .First(row => row.GetProperty("type").GetUInt32() == 691).GetProperty("publications")[0];
        return GoldObjectStateCodec.Create(0x16f, 1, HostSectorInitializationChecks.Bytes(state, "payload_hex")).Payload;
    }
}
