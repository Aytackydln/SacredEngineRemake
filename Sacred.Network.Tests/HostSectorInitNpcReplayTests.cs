using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sacred.Assets.GameBin;
using Sacred.Assets.Paks.Weapon;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.GameplayHost.Equipment;
using Sacred.GameplayHost.Runtime;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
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
            "native-host-entered-weapon-first", "native-host-entered-single-weapon", "native-bellevue-enter-passive",
            "native-sector53051-enter-npcs" })
        {
            using var document = HostSectorInitializationChecks.Read(RepositoryFiles.Root, evidence);
            var authoredEntry = document.RootElement.TryGetProperty("monster_parameters", out var parameters);
            var minimum = authoredEntry ? parameters[1].GetUInt16() : (ushort)1;
            var maximum = authoredEntry ? parameters[2].GetUInt16() : (ushort)4;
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
                if (authoredEntry)
                {
                    var command = new SacredScriptCommand(row.GetProperty("offset").GetInt32(),
                        HostSectorInitializationChecks.Bytes(row, "command_hex"));
                    var creation = SacredScriptCreatureCreationReader.Read(command,
                        _ => throw new InvalidDataException("Sector53051Enter requires literal placement."));
                    var profile = WorldScriptEnteredCreatureGate.RequireProfile(creation, template.Class, equipmentTypes.Length, new(), null);
                    Assert.AreEqual(creation.ConstructionFlags switch
                    {
                        16 => WorldScriptEnteredCreatureProfile.Smith,
                        8 => WorldScriptEnteredCreatureProfile.ComboMaster,
                        4 => WorldScriptEnteredCreatureProfile.Trader,
                        _ => WorldScriptEnteredCreatureProfile.UnarmedMercenary
                    }, profile);
                    actor = WorldCreatureScriptControl.Apply(actor, creation.Behavior, creation.Aggression, creation.Flag2B7Mask08Input);
                    actor = WorldCreatureScriptServices.ApplyInitial(actor, creation.ConstructionFlags, assets.Services);
                    Assert.AreEqual(row.GetProperty("relation").GetUInt32(), actor.RelationClass);
                    Assert.AreEqual(row.GetProperty("service_flags").GetUInt32(), actor.RuntimeFlags);
                }
                else actor = WorldCreatureScriptControl.Apply(actor, passive ? 0x400u : owned ? 0x4000u : 1u,
                    passive ? 0 : owned ? -1 : 1, -1);
                var level = WorldCreatureAutomaticLevel.Select(new(4, [], 0, 0, 0, true, true, minimum, maximum), 1, true, false,
                    assets.Levels, assets.Progression, assets.AutomaticLevelDefinitions!.Tuning, assets.Results.StartupPrecision, random.Next);
                actor = WorldCreatureScriptLevel.ApplyAutomaticRequested(actor, template, checked((ushort)level.RequestedLevel), assets.Results,
                    assets.Levels, assets.Progression, assets.LevelDefinitions, 1, 1, true, maximum, 1);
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

    [TestMethod]
    [DataRow("native-region24-init-mage")]
    [DataRow("native-region24-init-quest-giver")]
    [DataRow("native-region24-init-scouts")]
    [DataRow("native-region24-init-soldier")]
    public void NamedRegionActorMatchesNativeLevelEquipmentAndCallback(string evidence)
    {
        var installation = Environment.GetEnvironmentVariable("SACRED_GAME_DIRECTORY") ?? @"E:\SteamLibrary\steamapps\common\Sacred Gold";
        if (!File.Exists(Path.Combine(installation, "Sacred.exe"))) Assert.Inconclusive("Installed Gold data required.");
        var sectors = SacredSectorIndex.Read(Path.Combine(installation, "World", "sectors.keyx"));
        var assets = WorldScriptCreatureAssets.Load(installation, SacredObjectTemplateArchive.Load(installation), sectors);
        using var proof = HostSectorInitializationChecks.Read(RepositoryFiles.Root, evidence);
        using var entry = HostSectorInitializationChecks.Read(RepositoryFiles.Root, "native-host-region-entry");
        var hero = HostSectorInitializationChecks.Bytes(entry.RootElement, "hero_hex");
        var dialogs = SacredScriptDialogReader.Read(File.ReadAllBytes(Path.Combine(installation, "bin", "NetScriptCamp", "DefPos.bin")));
        foreach (var row in proof.RootElement.GetProperty("cases").EnumerateArray())
        {
            var native = row.GetProperty("publications");
            var actorPublication = native.EnumerateArray().Single(message => message.GetProperty("opcode").GetUInt16() == 0x16f);
            var position = GoldObjectBaseState.FromPayload(HostSectorInitializationChecks.Bytes(actorPublication, "payload_hex"));
            var command = new SacredScriptCommand(row.GetProperty("offset").GetInt32(),
                HostSectorInitializationChecks.Bytes(row, "command_hex"));
            var context = new WorldScriptExecutionContext(new(), [], ReadOnlyMemory<byte>.Empty, true);
            var definition = row.TryGetProperty("definition_command_hex", out _) ? row : proof.RootElement;
            Assert.IsTrue(WorldScriptPositionCommands.TryPreviewRegion(
                new(0, HostSectorInitializationChecks.Bytes(definition, "definition_command_hex")), context.Definitions));
            var blueprint = WorldScriptCreatureBlueprint.Read(context, command, assets.Objects, assets.Creatures);
            Assert.AreEqual(row.TryGetProperty("attribute", out var attribute),
                WorldScriptLiveRegionCreatureProfile.Require(blueprint, assets.Services is not null));
            var creation = blueprint.Creation;
            var references = new GoldObjectReferencePool();
            var grants = new byte[4 * (blueprint.Equipment.Count + 1)];
            for (var index = 0; index <= blueprint.Equipment.Count; index++) grants[index * 4] = checked((byte)(86 + index));
            references.Apply(GoldReferenceBatch.FromPayload(grants));
            var counter = new WorldObjectAllocationCounter(69);
            var random = new SacredRandomSequence(row.GetProperty("seed").GetUInt32());
            var facing = SacredStartupHeading.SampleDegrees(random);
            var factory = new WorldCreatureInitialFactory(assets.Results, assets.Construction, references, counter, random, 1, 1);
            var actor = factory.Create(blueprint.Template, blueprint.Visuals, 1000, 1, true, false);
            var target = new GoldObjectPosition(position.X, position.Y, position.Surface, position.Sector);
            Assert.IsTrue(sectors.TryGetSector(target.Sector, out var sector));
            var loaded = row.GetProperty("tiles_loaded").GetBoolean();
            if (loaded)
            {
                var tiles = assets.ReadOutdoorTiles!(target.Sector, sector);
                var tile = row.GetProperty("changed_tiles")[0].GetInt32();
                actor = WorldCreatureLoadedPlacement.PlaceActive(actor, new(target, 0, 0,
                    WldxTileRecord.FromBytes(tiles.AsSpan(tile * 32)), _ => { }));
            }
            else actor = WorldCreatureScriptPlacement.PlaceDormant(actor, target, factory.Activation);
            actor = WorldCreatureScriptPose.Apply(actor, creation.FacingDegrees ?? facing);
            actor = WorldCreatureScriptControl.Apply(actor, creation.Behavior, creation.Aggression, creation.Flag2B7Mask08Input);
            var resource = WorldScriptCreatureResourceNames.Resolve(creation.Name, new(), assets.Equipment!.Naming!.Resources);
            actor = actor with { Base = WorldScriptCreatureResourceNames.Bind(actor.Base, resource, new(), _ => null) };
            var equipment = new WorldEquipmentInitialFactory(references, counter, factory.Activation, 1);
            var messages = new List<GoldMessage>();
            if (row.TryGetProperty("dialog_slot", out var dialog))
            {
                context.Registrations.Import(dialogs);
                var slot = WorldCreatureScriptDialog.Resolve(context.Registrations, creation.DialogSelection);
                Assert.AreEqual(dialog.GetInt32(), slot);
                actor = WorldCreatureScriptDialog.BindInitial(actor, context.Registrations, slot);
                var snapshot = WorldCreatureInitialSerialization.Write(actor, blueprint.Visuals, equipment.Items, assets.Objects.GetItem);
                messages.Add(GoldCreatureUpdateCodec.CreateState(1, actor.Base.ObjectReference, actor.Base.ObjectType,
                    GoldCreatureUpdateState.FromCreature(snapshot)));
            }
            if (creation.LevelInput == 0)
            {
                var inputs = new WorldCreatureAutomaticLevelInputs(BinaryPrimitives.ReadUInt16LittleEndian(hero.AsSpan(0x3fe)), [],
                    row.GetProperty("elapsed_ms").GetUInt32(), 0, 0, true, true,
                    sector.Environment.MonsterMinLevel, sector.Environment.MonsterMaxLevel);
                var selection = WorldCreatureAutomaticLevel.Select(inputs, 1, true, false, assets.Levels, assets.Progression,
                    assets.AutomaticLevelDefinitions!.Tuning, assets.Results.StartupPrecision, random.Next);
                actor = WorldCreatureScriptLevel.ApplyAutomaticRequested(actor, blueprint.Template, checked((ushort)selection.RequestedLevel),
                    assets.Results, assets.Levels, assets.Progression, assets.LevelDefinitions, 1, 1, true, sector.Environment.MonsterMaxLevel, 1);
            }
            else actor = WorldCreatureScriptLevel.ApplyRequested(actor, blueprint.Template, creation.LevelInput, assets.Results, assets.Levels,
                assets.Progression, assets.LevelDefinitions, 1, 1, true, sector.Environment.MonsterMaxLevel, 1);
            Assert.AreEqual(row.GetProperty("actor_level").GetUInt16(), BinaryPrimitives.ReadUInt16LittleEndian(actor.Component.Values.AsSpan(78)));
            var prepared = new WorldScriptCreaturePreparation(blueprint, facing);
            var runtime = new WorldScriptCreatureRuntime(1, 1, false, 1, () => 1000);
            actor = new WorldScriptCreatureAuthoredEquipment(assets, runtime, factory, equipment, random, _ => { })
                .Install(prepared, actor, true, false);
            actor = WorldCreatureEquippedResults.Apply(actor, blueprint.Template, assets.Results, assets.Equipment, equipment.Items, 1, 1, true, 1);
            var state = WorldCreatureInitialSerialization.Write(actor, blueprint.Visuals, equipment.Items, assets.Objects.GetItem);
            messages.AddRange(WorldCreatureInitialPublication.Prepare(actor, state, equipment.Items, assets.Objects.GetItem));
            context.ObjectCallbacks.RegisterCreature(actor.Base.ObjectReference, creation.CallbackName);
            if (context.ObjectCallbacks.Records.SingleOrDefault() is { } callback)
                messages.Add(GoldDeathScriptCodec.Create(1, GoldDeathScriptRegistration.FromPayload(callback.ToPayload())));
            Assert.AreEqual(0, references.Available);
            Assert.AreEqual(row.GetProperty("rng_after").GetUInt32(), random.State);
            CollectionAssert.AreEqual(native.EnumerateArray().Select(message => message.GetProperty("opcode").GetUInt16()).ToArray(),
                messages.Select(message => message.Opcode).ToArray());
            for (var index = 0; index < messages.Count; index++)
            {
                var bytes = HostSectorInitializationChecks.Bytes(native[index], "payload_hex");
                if (messages[index].Opcode is 0x16f or 0x16e)
                {
                    bytes.AsSpan(GoldPhysicalStateLayout.SelectedVectorOffset, 12).Clear();
                    bytes = GoldObjectStateCodec.Create(messages[index].Opcode, 1, bytes).Payload;
                }
                else if (messages[index].Opcode == 0x11a)
                    bytes = RegionDialogPayload(native[index], bytes);
                CollectionAssert.AreEqual(bytes, messages[index].Payload,
                    $"Region24Init seed {row.GetProperty("seed")}, opcode {messages[index].Opcode:X}");
            }

            if (attribute.ValueKind == JsonValueKind.Undefined) continue;
            var edit = new SacredScriptCommand(0, HostSectorInitializationChecks.Bytes(attribute, "command_hex"));
            Assert.AreEqual(creation.Name, WorldScriptCreatureAttributeCommand.ReadRegionTarget(edit));
            var arguments = SacredScriptOperandReader.Read(edit);
            var updated = WorldCreatureScriptBaseAttribute.Apply(actor, arguments[1].Integer!.Value, arguments[2].Integer!.Value,
                blueprint.Template, assets.Results, assets.Levels, assets.Progression, assets.LevelDefinitions,
                assets.Equipment, 1, 1, true, 1, equipment.Items);
            var expected = HostSectorInitializationChecks.Bytes(attribute, "after_hex");
            CollectionAssert.AreEqual(expected.AsSpan(0x3b0, 238).ToArray(), updated.Component.Values);
            CollectionAssert.AreEqual(expected.AsSpan(0x4d0, 24).ToArray(), updated.Component.Health);
            CollectionAssert.AreEqual(actor.EquipmentReferences, updated.EquipmentReferences);
            Assert.AreEqual(expected[0x4cf], updated.Component.ResultValid);
            Assert.AreEqual(0, attribute.GetProperty("publications").GetArrayLength());
        }
    }

    internal static byte[] Region24MageWireExample(string root, int publication) =>
        Region24WireExample(root, "mage", publication);

    internal static byte[] Region24QuestGiverWireExample(string root, int publication) =>
        Region24WireExample(root, "quest-giver", publication);

    internal static byte[] Region24WireExample(string root, string profile, int publication)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-region24-init-" + profile);
        var entry = proof.RootElement.GetProperty("cases")[0].GetProperty("publications")[publication];
        var opcode = entry.GetProperty("opcode").GetUInt16();
        var bytes = HostSectorInitializationChecks.Bytes(entry, "payload_hex");
        return opcode switch
        {
            0x11a => RegionDialogPayload(entry, bytes),
            GoldDeathScriptLayout.Opcode => bytes,
            _ => GoldObjectStateCodec.Create(opcode, 1, bytes).Payload
        };
    }

    private static byte[] RegionDialogPayload(JsonElement publication, byte[] bytes)
    {
        var payload = new byte[8 + bytes.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, publication.GetProperty("reference").GetUInt32());
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), publication.GetProperty("type").GetUInt32());
        bytes.CopyTo(payload, 8);
        return payload;
    }

    internal static byte[] UnarmedWireExample(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-host-sector-init-unarmed");
        var row = proof.RootElement.GetProperty("cases").EnumerateArray()
            .First(value => value.GetProperty("weapon").ValueKind == JsonValueKind.Null);
        return GoldObjectStateCodec.Create(0x16f, 1,
            HostSectorInitializationChecks.Bytes(row.GetProperty("publications")[0], "payload_hex")).Payload;
    }

    internal static byte[] Sector53051WireExample(string root, int serviceMode)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-sector53051-enter-npcs");
        var row = proof.RootElement.GetProperty("cases").EnumerateArray()
            .First(value => (value.GetProperty("service_flags").GetUInt32() & 0x7000) == serviceMode);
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
