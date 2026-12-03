using System.Buffers.Binary;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sacred.GameplayHost.Scripting;
using Sacred.Assets.GameBin;
using Sacred.Assets.Paks.Weapon;
using Sacred.Assets.World;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.Core.World.Stairs;
using Sacred.Network.Gameplay;
using Sacred.Network.Tests.Infrastructure;

namespace Sacred.Network.Tests;

[TestClass]
public sealed class RegionInitializationTests
{
    [TestMethod]
    public void RegionVariablePublishesNativeAppendAndReplacement()
    {
        using var proof = HostSectorInitializationChecks.Read(RepositoryFiles.Root, "native-region-variable");
        var report = proof.RootElement;
        var code = HostSectorInitializationChecks.Bytes(report, "command_hex");
        foreach (var sample in report.GetProperty("cases").EnumerateArray())
        {
            var context = new WorldScriptExecutionContext(new(),
                [new("", 0, 0, -1, 0, 0), new("Region2Init", 0, code.Length, -1, 0, 0)], code, true)
            { HasActiveHero = true, LocalPlayerSlot = 1 };
            if (sample.GetProperty("existing").GetBoolean()) context.Variables.Set("atmos_rg2", -1);
            new WorldScriptExecutor(context).ExecuteStartup(ReadOnlyMemory<byte>.Empty);
            Assert.IsTrue(WorldScriptRegionCallbackProfile.TryInvoke(context, 1, default, out var blocker, () => { }), blocker);
            var update = context.RegionScriptPublications.Single();
            var packet = sample.GetProperty("packets")[0];
            Assert.AreEqual(packet.GetProperty("opcode").GetUInt16(), update.Opcode);
            CollectionAssert.AreEqual(HostSectorInitializationChecks.Bytes(packet, "payload_hex"), update.Payload);
            Assert.AreEqual(0, context.Variables.Find("atmos_rg2"));
        }
    }

    [TestMethod]
    public void RegionMovementTriggerPublicationMatchesTheNativeProducer()
    {
        using var proof = HostSectorInitializationChecks.Read(RepositoryFiles.Root, "native-region-base-trigger");
        var report = proof.RootElement;
        var code = HostSectorInitializationChecks.Bytes(report, "command_hex");
        var operands = SacredScriptOperandReader.Read(new SacredScriptCommand(0, code));
        var definition = new SacredBaseTriggerDefinition(System.Text.Encoding.Latin1.GetBytes(operands[0].Text!),
            operands[1].Position!.Value, operands[2].Position!.Value);
        var message = GoldMovementTriggerInsertionCodec.Create(1, report.GetProperty("sector").GetUInt32(), definition);
        Assert.AreEqual(GoldMovementTriggerInsertionCodec.Opcode, message.Opcode);
        CollectionAssert.AreEqual(HostSectorInitializationChecks.Bytes(report, "payload_hex"), message.Payload);
    }

    [TestMethod]
    public void RegionPositionPublishesTheNativeDefinitionIndexAndBytes()
    {
        using var proof = HostSectorInitializationChecks.Read(RepositoryFiles.Root, "native-region-init-dialog");
        var report = proof.RootElement;
        var code = HostSectorInitializationChecks.Bytes(report, "definition_command_hex");
        foreach (var sample in report.GetProperty("cases").EnumerateArray().DistinctBy(row => row.TryGetProperty("authored_position_hex", out _)))
        {
            var definitions = new WorldScriptDefinitions();
            var row = sample.GetProperty("definition_publication");
            var expected = HostSectorInitializationChecks.Bytes(row, "payload_hex");
            var index = BinaryPrimitives.ReadUInt32LittleEndian(expected);
            if (sample.TryGetProperty("authored_position_hex", out _))
            {
                var authored = WorldScriptDefinition.FromPayload(HostSectorInitializationChecks.Bytes(sample, "authored_position_hex"));
                var filler = WorldScriptDefinition.Create(WorldDefinitionKind.PoolPosition, "unrelated", []);
                definitions.Import(Enumerable.Repeat(filler, checked((int)index)).Append(authored));
            }
            var context = new WorldScriptExecutionContext(definitions,
                [new("", 0, 0, -1, 0, 0), new("Region16Init", 0, code.Length, -1, 0, 0)], code, true)
            { HasActiveHero = true, LocalPlayerSlot = 1 };
            new WorldScriptExecutor(context).ExecuteStartup(ReadOnlyMemory<byte>.Empty);
            Assert.IsTrue(WorldScriptRegionCallbackProfile.TryInvoke(context, 1, default, out var blocker, () => { }), blocker);
            var update = context.RegionScriptPublications.Single();
            Assert.AreEqual(GoldScriptDefinitionCodec.UpdateOpcode, update.Opcode);
            CollectionAssert.AreEqual(expected, update.Payload);
            var position = definitions.ResolvePosition(sample.GetProperty("definition").GetString()!);
            Assert.AreEqual((3125, 2252, 0), (position.X, position.Y, position.Z));
        }
    }

    [TestMethod, TestCategory("Installed")]
    public void RegionTriggerCommandsUseGrantedReferencesAndPatchTheirAuthoredSector()
    {
        var install = Environment.GetEnvironmentVariable("SACRED_GAME_DIRECTORY") ?? @"E:\SteamLibrary\steamapps\common\Sacred Gold";
        if (!File.Exists(Path.Combine(install, "Sacred.exe"))) Assert.Inconclusive("Installed Gold data required.");
        using var proof = HostSectorInitializationChecks.Read(RepositoryFiles.Root, "native-region-init-triggers");
        var report = proof.RootElement;
        var code = HostSectorInitializationChecks.Bytes(report, "code_hex");
        var sectors = SacredSectorIndex.Read(Path.Combine(install, "World", "sectors.keyx"));
        var assets = WorldScriptCreatureAssets.Load(install, SacredObjectTemplateArchive.Load(install), sectors);
        var world = new WorldScriptCreatureWorld(assets, new(), new(0), new(1, 1, false, 0, () => 1000), new SacredRandomSequence(0), _ => { });
        var replicas = new GoldWorldReplica();
        var grant = new byte[] { 0x76, 0x10, 0, 0, 55, 0, 0, 0 };
        replicas.Apply(GoldGameEventDecoder.Decode(new(0x154, 0, 1, 0, grant)));
        var registry = new WorldScriptTriggerRegistry(SacredWorldTriggerArchive.Load(Path.Combine(install, "World", "Triggers.PAK")),
            replicas.TriggerReferences, sectors.CreateGrid());
        var context = new WorldScriptExecutionContext(new(), [new("", 0, 0, -1, 0, 0), new("Region16Init", 0, code.Length, -1, 0, 0)], code, true)
        { WorldTriggers = registry, CreatureWorld = world, LocalPlayerSlot = 1, HasActiveHero = true };
        new WorldScriptExecutor(context).ExecuteStartup(ReadOnlyMemory<byte>.Empty);
        var sector = report.GetProperty("sector").GetUInt32();
        Assert.IsFalse(world.Terrain!.Tiles.IsLoaded(sector));
        var publicationCounts = new List<int>();
        Assert.IsTrue(WorldScriptRegionCallbackProfile.TryInvoke(context, 1, default, out var blocker,
            () => publicationCounts.Add(registry.Publications.Count)), blocker);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, publicationCounts);
        for (var index = 0; index < registry.Publications.Count; index++)
        {
            var expected = HostSectorInitializationChecks.RegionTriggerWireExample(RepositoryFiles.Root, index);
            var size = index == 0 ? expected.Length : 20;
            Assert.IsTrue(registry.Publications[index].Payload.AsSpan(0, size).SequenceEqual(expected.AsSpan(0, size)));
        }
        Assert.IsTrue(world.Terrain.Tiles.IsLoaded(sector));
        foreach (var cell in report.GetProperty("cells").EnumerateArray())
        {
            var tile = world.Terrain.Tiles.GetCell(cell[0].GetInt32(), cell[1].GetInt32())!.Value;
            Assert.AreNotEqual(0, tile.Bytes[tile.Offset + 0x1e] & 4);
        }
    }

    [TestMethod]
    public void UnsupportedEffectAfterSafeCommandsIsRejectedBeforeAnyMutation()
    {
        byte[] code = [62, 0, 4, 0, 21, 0, 4, 0];
        var context = new WorldScriptExecutionContext(new(), [new("", 0, 0, -1, 0, 0), new("region", 0, code.Length, -1, 0, 0)], code, true);
        Assert.IsFalse(WorldScriptRegionCallbackProfile.TryInvoke(context, 1, default, out var blocker));
        StringAssert.Contains(blocker!, "opcode 21");
        Assert.AreEqual(0, context.ExecutedCommands);
        Assert.IsFalse(context.IsInvalidated);
    }

    [TestMethod]
    public void DeferredPackedCallbacksCannotBeSkippedByTheAlreadySetRegionFlag()
    {
        var state = new WorldScriptRegionInitialization();
        uint flags = 0; var writes = 0; var allowSecond = false; var calls = new List<ushort>();
        var services = new WorldScriptRegionInitializationServices(_ => 3, _ => 20, _ => flags,
            (_, mask) => { flags |= mask; writes++; }, _ => 0x00010002, _ => throw new Exception("Packed lookup exists"),
            index => { calls.Add(index); if (index == 1) state.CurrentRegion = 997; return index == 1 || allowSecond; });
        Assert.IsNull(state.TryInitialize(77, true, true, services));
        Assert.AreEqual(1u, flags); Assert.AreEqual(0, state.Records.Count);
        CollectionAssert.AreEqual(new ushort[] { 1, 2 }, calls);
        CollectionAssert.AreEqual(new ushort[] { 2 }, state.PendingFunctions.ToArray());
        Assert.ThrowsException<InvalidOperationException>(() => state.TryInitialize(77, true, true, services));
        Assert.ThrowsException<InvalidOperationException>(() => state.TryInitialize(88, true, true, services));
        allowSecond = true;
        Assert.AreEqual(true, state.Continue(services));
        CollectionAssert.AreEqual(new ushort[] { 1, 2, 2 }, calls);
        Assert.AreEqual(1, writes); Assert.AreEqual((997u, 1u), state.Records[997]);
        Assert.AreEqual(uint.MaxValue, state.CurrentRegion);
        Assert.ThrowsException<InvalidOperationException>(() => state.Continue(services));
    }
}
