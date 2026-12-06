using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sacred.Assets.Executable;
using Sacred.Assets.GameBin;
using Sacred.Assets.Paks.Items;
using Sacred.Assets.World;
using Sacred.Assets.World.Static;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.GameplayHost;
using Sacred.GameplayHost.Networking;
using Sacred.GameplayHost.Scripting;
using Sacred.GameplayHost.World;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.Network.Tests.Infrastructure;
using Sacred.World.Networking;

namespace Sacred.Network.Tests;

/// <summary>Installed sources, actual shared host factories and a controlled
/// neighbor-first TCP instruction. Original-server acceptance is separate.</summary>
[TestClass, TestCategory("Installed")]
public sealed class HostSectorEntryInstalledTests
{
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task PlayableHostUploadsGeneratedSectorActorsAndDoorsBeforeApproval(int connectionSetting)
    {
        var installation = Environment.GetEnvironmentVariable("SACRED_GAME_DIRECTORY") ?? @"E:\SteamLibrary\steamapps\common\Sacred Gold";
        if (!File.Exists(Path.Combine(installation, "Sacred.exe"))) Assert.Inconclusive("Installed Gold data required.");
        var source = WorldHostSavedCharacterSource.ReadSelected(installation, 6);
        await using var peer = await GoldLoopbackPeer.StartHostAsync(source, (byte)connectionSetting, default, null);
        peer.AllowLongPreparation();
        await peer.SendAsync(new(0x11, 0, 0, 1, [1, 1, 0, 0, 0, 0]), Words(0x1e, [0x110]),
            new(0x1b, 0, 0, 1, HostPlayerCountChecks.WireExample(RepositoryFiles.Root)),
            Words(0x153, Enumerable.Range(17, 4000).Select(value => (uint)value).ToArray()), Words(0x154, [2269, 2000]));
        var session = peer.HostSession!;
        var join = session.JoinInitialWorldAsync(peer.Token);
        var messages = new List<GoldMessage>();
        GoldMessage? sectorReply = null;
        var preparedCreatureCount = 0;
        WorldScriptCreatedItem[] preparedItems = [];
        WorldScriptCreatedEffect[] preparedEffects = [];
        while (!messages.Any(message => message.Opcode == GoldWorldEntryCodec.HostStartOpcode))
        {
            var read = peer.ReadClientBatchAsync();
            if (await Task.WhenAny(read, join) == join) await join;
            IReadOnlyList<GoldMessage> batch;
            try { batch = await read; }
            catch (IOException) { await join; throw; }
            foreach (var message in batch)
            {
                messages.Add(message);
                if (message.Opcode != GoldSectorInterestLayout.Opcode) continue;
                var creatures = session.Startup!.Objects.Creatures!;
                preparedCreatureCount = creatures.Prepared.Count;
                preparedItems = creatures.Items.Created.ToArray();
                preparedEffects = creatures.Effects!.Created.ToArray();
                var request = GoldSectorInterestRequest.FromPayload(message.Payload);
                var reply = new byte[62];
                var ordered = new ushort[] { 2502 }.Concat(Enumerable.Range(0, 9).Select(request.GetEnteredSector).Where(id => id != 2502)).ToArray();
                for (var index = 0; index < ordered.Length; index++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(4 + index * 2), ordered[index]);
                    reply[40 + index] = 1;
                    reply[49 + index] = 1;
                }
                sectorReply = new GoldMessage(0x148, 0, 0, 1, reply);
                await peer.SendAsync(sectorReply);
            }
        }
        Assert.AreEqual(1, messages.Count(message => message.Opcode == GoldWorldEntryCodec.HostUploadOpcode));
        Assert.AreEqual(1, messages.Count(message => message.Opcode == 0x169));
        Assert.AreEqual(1, messages.Count(message => message.Opcode == GoldSectorInterestLayout.Opcode));
        var interestIndex = messages.FindIndex(message => message.Opcode == GoldSectorInterestLayout.Opcode);
        var firstBank = messages.FindIndex(message => message.Opcode == GoldWorldBankLayout.Bank2Opcode);
        Assert.IsTrue(firstBank > interestIndex);
        var startupObjects = messages.Take(interestIndex).Select(GoldGameEventDecoder.Decode).OfType<GoldObjectEvent>().ToArray();
        Assert.AreEqual(preparedCreatureCount, startupObjects.Count(value => value.Message.Opcode == 0x16f && value.CreatureState is not null));
        Assert.IsTrue(preparedItems.Length > 0);
        Assert.IsTrue(preparedEffects.Length > 0);
        var startupObjectsByReference = startupObjects.ToDictionary(value => value.ObjectReference);
        foreach (var item in preparedItems)
        {
            var state = startupObjectsByReference[item.BaseState.ObjectReference];
            Assert.AreEqual((ushort)0x16e, state.Message.Opcode);
            CollectionAssert.AreEqual(item.Publication.Payload, state.Message.Payload);
        }
        foreach (var effect in preparedEffects)
        {
            var state = startupObjectsByReference[effect.BaseState.ObjectReference];
            Assert.IsNotNull(state.FxState);
            CollectionAssert.AreEqual(effect.Publication.Payload, state.Message.Payload);
        }
        var callbackItem = preparedItems.First(item => item.Callbacks.Any(row => row.Name.StartsWith("Take:", StringComparison.Ordinal)));
        var startupNpc = session.Startup!.Objects.Creatures!.Prepared.First(value =>
            value.Actor!.EquipmentReferences.Any(reference => reference != 0));
        var startupReference = startupNpc.Actor!.Base.ObjectReference;
        Assert.AreEqual(1, startupObjects.Count(value => value.Message.Opcode == 0x16f && value.ObjectReference == startupReference));
        foreach (var equipment in startupNpc.Actor.EquipmentReferences.Where(reference => reference != 0))
            Assert.IsTrue(startupObjects.Any(value => value.Message.Opcode == 0x16e && value.ObjectReference == equipment));
        CollectionAssert.AreEqual(new ushort[] { 0x1b2, 0x1b4, 0x1b3, 0x1b1 },
            messages.Skip(firstBank).Take(4).Select(message => message.Opcode).ToArray());
        var bank2 = GoldWorldBankSnapshot.FromPayload(0x1b2, messages[firstBank].Payload);
        var scriptNames = bank2.Sections[GoldScriptResourceLayout.NameBankSection].Records
            .Select(row => GoldScriptNameRecord.FromPayload(row.Data)).ToArray();
        var nativeStorage = (GoldObjectEvent)GoldGameEventDecoder.Decode(new(0x16e, 1, 1, 0, HostLoadedContainerChecks.StartupStorageChestWireExample()));
        var storage = startupObjects.Where(obj => obj.ObjectType == nativeStorage.ObjectType).ToArray();
        Assert.AreEqual(43, storage.Length);
        var storageName = scriptNames.Single(row => row.Name == "Trgchest_Schönblick");
        var initialStorage = storage.Single(obj => obj.ObjectReference == storageName.ResourceId);
        Assert.AreEqual(nativeStorage.BaseState with { ObjectReference = initialStorage.ObjectReference, Word34 = storageName.TriggerReference,
            Byte38 = initialStorage.BaseState.Byte38 }, initialStorage.BaseState);
        Assert.AreEqual(nativeStorage.PhysicalState!.Vector70.X, initialStorage.PhysicalState!.Vector70.X, 0.000001f);
        Assert.AreEqual(nativeStorage.PhysicalState.Vector70.Y, initialStorage.PhysicalState.Vector70.Y, 0.000001f);
        Assert.IsTrue(nativeStorage.ItemState!.ItemData.SequenceEqual(initialStorage.ItemState!.ItemData));
        Assert.IsTrue(storage.All(obj => GoldContainerState.FromPayload(obj.ObjectState).Count == 0 &&
            scriptNames.Any(row => row.TriggerReference == obj.BaseState.TriggerReference && row.ResourceId == obj.ObjectReference)));
        var itemCallbacks = GoldObjectScriptCallbackCodec.Read(bank2);
        CollectionAssert.AreEqual(callbackItem.Callbacks.Select(row => row.Name).ToArray(),
            itemCallbacks.Where(row => row.ObjectReference == callbackItem.BaseState.ObjectReference).Select(row => row.Name).ToArray());
        Assert.AreEqual(session.Startup.Execution.Definitions.Records.Count, bank2.Sections[5].Count);
        CollectionAssert.AreEqual(session.Startup.Execution.Triggers.Select(trigger => trigger.Name).ToArray(),
            bank2.Sections[1].Records.Select(row => GoldMovementTriggerNameRecord.FromPayload(row.Data).Name).ToArray());
        var movementSectors = bank2.Sections[GoldMovementTriggerLayout.BankSection].Records;
        var grid = SacredSectorIndex.Read(Path.Combine(installation, "World", "sectors.keyx")).CreateGrid();
        var routed = session.Startup.Execution.Triggers.SelectMany(trigger => GoldMovementTriggerPlanner.Create(trigger, grid)).ToArray();
        Assert.AreEqual(routed.Select(piece => piece.Sector).Distinct().Count(), movementSectors.Count);
        Assert.AreEqual(routed.Length, movementSectors.Sum(sector => sector.Count));
        Assert.IsTrue(movementSectors.Count > 0);
        var bank3 = GoldWorldBankSnapshot.FromPayload(0x1b3, messages[firstBank + 2].Payload);
        var deferred = bank3.Sections[GoldSectorObjectRestoreLayout.BankSection].Records;
        Assert.AreEqual(1881, deferred.Count);
        CollectionAssert.AreEqual(HostRestoreSourceChecks.NativeDeferredContainerRow(), deferred[0].Data.ToArray());
        CollectionAssert.AreEqual(session.Startup.SectorRestoreSource!.Records.ToArray(),
            deferred.Select(row => SacredScriptSectorRestoreRecord.FromPayload(row.Data)).ToArray());
        var cellMap = bank3.Sections[GoldWorldBankLayout.TriggerPatchMapBankSection].Records.Select(row =>
            (Key: BinaryPrimitives.ReadUInt32LittleEndian(row.Data), Trigger: BinaryPrimitives.ReadUInt32LittleEndian(row.Data[sizeof(uint)..]))).ToArray();
        Assert.IsTrue(cellMap.Length > 0);
        CollectionAssert.AreEqual(session.Startup.Triggers.Patches.OrderBy(pair => pair.Key)
            .Select(pair => (pair.Key, pair.Value)).ToArray(), cellMap);
        var chestTrigger = scriptNames.Single(row => row.Name == "TrgchestTrigger").TriggerReference;
        Assert.AreEqual(chestTrigger, cellMap.Single(row => row.Key == new GoldTriggerPatchCell(4685, 6316, 0).Key).Trigger);
        var bindings = bank3.Sections[GoldScriptResourceLayout.BindingBankSection].Records.Select(row =>
            (Resource: BinaryPrimitives.ReadUInt32LittleEndian(row.Data),
             Object: BinaryPrimitives.ReadUInt32LittleEndian(row.Data[sizeof(uint)..]))).ToArray();
        CollectionAssert.AreEqual(bindings.Select(value => value.Resource).Order().ToArray(),
            bindings.Select(value => value.Resource).ToArray());
        Assert.IsTrue(bindings.All(value => startupObjectsByReference.ContainsKey(value.Object)));
        using var nativeBindings = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryFiles.Root,
            "docs/game-server/evidence/native-first-host-resource-targets.json")));
        var nativeTargets = nativeBindings.RootElement.GetProperty("bindings").EnumerateArray()
            .Select(row => (Resource: row[0].GetUInt32(), Type: row[1].GetUInt32())).ToArray();
        CollectionAssert.AreEqual(nativeTargets, bindings.Select(row =>
            (row.Resource, Type: startupObjectsByReference[row.Object].BaseState.ObjectType)).ToArray(),
            "Gold first-host resource order and target types must survive remapping to the session's actual grants.");
        var boundItem = preparedItems.First(item => bindings.Contains((item.BaseState.ScriptResourceId, item.BaseState.ObjectReference)));
        var resourceKeys = bindings.Select(value => value.Resource).ToHashSet();
        CollectionAssert.AreEqual(session.Startup.Objects.Creatures!.Resources.Names.Where(row =>
                row.TriggerReference is not (0 or uint.MaxValue) || (row.TriggerReference == 0 && resourceKeys.Contains(row.ResourceId)))
            .Select(row => (row.Name, row.TriggerReference)).ToArray(), scriptNames.Select(row => (row.Name, row.TriggerReference)).ToArray());
        var alias = scriptNames.Single(row => row.Name == "LRes:obj_UW12_Door");
        Assert.AreEqual(0u, alias.TriggerReference);
        var aliasBinding = bindings.Single(value => value.Resource == alias.ResourceId);
        Assert.AreEqual(alias.ResourceId, startupObjectsByReference[aliasBinding.Object].BaseState.ScriptResourceId);
        Assert.AreEqual(session.Startup.Execution.Quests!.Count, bank3.Sections[1].Count);
        Assert.AreEqual(session.Startup.Execution.Mouseovers!.Pending.Count, bank3.Sections[GoldSectorScriptPatch.BankSection].Count);
        var bank4 = GoldWorldBankSnapshot.FromPayload(0x1b4, messages[firstBank + 1].Payload);
        var dialogs = bank4.Sections[SacredScriptDialogLayout.BankSection].Records;
        var campaign = SacredCampaignFiles.Resolve(installation);
        var authoredDialogs = SacredScriptDialogReader.Read(File.ReadAllBytes(campaign.DefPosPath));
        var registrationCount = SacredCompiledScriptReader.Read(File.ReadAllBytes(campaign.StartCodePath))
            .Count(command => command.Opcode == SacredScriptRegistrationLayout.Opcode);
        Assert.AreEqual(authoredDialogs.Count + registrationCount, dialogs.Count);
        for (var index = 0; index < authoredDialogs.Count; index++)
        {
            var actual = SacredScriptDialog.FromPayload(dialogs[index].Data);
            Assert.AreEqual(authoredDialogs[index].Name, actual.Name, $"Dialog slot {index}");
            Assert.AreEqual(authoredDialogs[index].Icon, actual.Icon, $"Dialog selector at slot {index}");
        }
        var bank = GoldWorldBankSnapshot.FromPayload(0x1b1, messages[firstBank + 3].Payload);
        var patchPositions = bank.Sections[GoldSectorTriggerPosition.BankSection].Records
            .Select(row => GoldSectorTriggerPosition.FromPayload(row.Data)).ToArray();
        CollectionAssert.AreEqual(session.Startup.Triggers.PendingPositions.Select(value =>
            (value.Sector, value.Position.X, value.Position.Y, (byte)value.Position.Z)).ToArray(),
            patchPositions.Select(position => (position.Sector, position.X, position.Y, position.Surface)).ToArray());
        Assert.IsTrue(patchPositions.Any(position => position.Surface > 1));
        Assert.IsFalse(messages.Any(message => message.Opcode == GoldTriggerPatchCodec.Opcode));
        Assert.AreEqual(session.Startup!.Execution.Variables.Records.Count, bank.Sections[3].Count);
        Assert.AreEqual(session.Startup.Execution.Quests.Journal.Count, bank.Sections[0].Count);
        Assert.AreEqual(117, bank.Sections[GoldWorldBankLayout.MercenaryPlacementBankSection].Count);
        var authoredTriggers = SacredWorldTriggerArchive.Load(Path.Combine(installation, "World", "Triggers.PAK")).Records;
        var uploadedTriggers = bank.Sections[GoldWorldBankLayout.RuntimeTriggerBankSection].Records;
        Assert.AreEqual((int)session.Startup.Triggers.Count, uploadedTriggers.Count);
        Assert.IsTrue(cellMap.All(pair => GoldWorldTriggerState.FromPayload(uploadedTriggers[(int)pair.Trigger].Data).Reference == pair.Trigger));
        using var scenery = StaticPakArchive.Load(Path.Combine(installation, "World", "Static.pak"));
        var buildingCount = 0;
        for (var index = 0; index < authoredTriggers.Count; index++)
        {
            var authored = authoredTriggers[index];
            var actual = GoldWorldTriggerState.FromPayload(uploadedTriggers[index].Data);
            Assert.AreEqual(new GoldWorldTriggerState(authored.Reference, authored.Flags, authored.State,
                authored.Referent, authored.Parameter), actual, $"Authored trigger slot {index}");
            if (authored.Referent == 0 || scenery.Get(authored.Referent) is not { } building ||
                !building.Flags.HasFlag(StaticObjectFlags.IndoorSurfaceParent)) continue;
            Assert.AreEqual((uint)index, building.TriggerId);
            Assert.AreEqual((ushort)1, actual.State, $"Exterior state of building {authored.Referent}");
            buildingCount++;
        }
        Assert.IsTrue(buildingCount > 0, "The upload must include building visibility state.");
        foreach (var row in scriptNames.Where(row => row.TriggerReference != 0))
        {
            var trigger = GoldWorldTriggerState.FromPayload(uploadedTriggers[(int)row.TriggerReference].Data);
            Assert.AreEqual(row.TriggerReference, trigger.Reference, row.Name);
            Assert.AreEqual(trigger.Referent, row.ResourceId, row.Name);
        }
        var sectors = messages.Skip(firstBank + 4).TakeWhile(message => message.Opcode != GoldWorldEntryCodec.HostStartOpcode)
            .Select(GoldGameEventDecoder.Decode).ToArray();
        var fillActors = sectors.OfType<GoldObjectEvent>().Where(value => value.CreatureState is { } creature &&
            (creature.Word2B7 & GoldCreatureStateLayout.SectorFillFlag) != 0).ToArray();
        Assert.IsTrue(fillActors.All(actor => actor.BaseState.Owner == 1 &&
            session.References.IsAllocated(actor.ObjectReference) && session.Replicas.SectorWork.IsSectorComplete(actor.BaseState.Sector)));
        var scriptedAmbient = sectors.OfType<GoldObjectEvent>().Where(value => value.CreatureState is { } creature &&
            (creature.Word2B7 & GoldCreatureStateLayout.SectorFillFlag) == 0 &&
            (creature.Word200 & GoldCreatureStateLayout.AmbientOwnershipFlag) != 0).ToArray();
        Assert.AreEqual(connectionSetting == 2 ? 67 : 0, scriptedAmbient.Length);
        if (connectionSetting == 2)
        {
            Assert.IsTrue(scriptedAmbient.All(value => session.References.IsAllocated(value.ObjectReference) &&
                value.BaseState.Owner == 1 && value.CreatureState!.RelationClass is (uint)SacredCreatureClass.Npc or (uint)SacredCreatureClass.Animal));
            using var proof = HostSectorInitializationChecks.Read(RepositoryFiles.Root, "native-host-high-bandwidth-entry-actors");
            var capturedStates = proof.RootElement.GetProperty("actors").EnumerateArray()
                .Select(fields => string.Join(',', fields.EnumerateArray().Select(field => field.GetInt64()))).ToArray();
            var uploadedStates = scriptedAmbient.Select(value =>
            {
                var state = value.BaseState;
                var creature = value.CreatureState!;
                return FormattableString.Invariant($"{state.ObjectType},{state.X},{state.Y},{state.Sector},{state.Surface},{state.Flags},{state.TriggerReference},{creature.RelationClass},{creature.BehaviorFlags},{creature.Word200}");
            }).ToArray();
            CollectionAssert.AreEquivalent(capturedStates, uploadedStates);
        }
        var trader = sectors.OfType<GoldObjectEvent>().First(value => value.CreatureState?.ServiceFlags == 0x2000);
        var doorGroup = sectors.OfType<GoldScriptGroupEvent>().First(value => value.Member is { } member &&
            scriptNames.Any(row => row.TriggerReference != 0 && row.ResourceId == member));
        var door = sectors.OfType<GoldObjectEvent>().Single(value => value.ObjectReference == doorGroup.Member);
        var doorName = scriptNames.Single(row => row.TriggerReference == door.BaseState.TriggerReference);
        Assert.AreEqual(door.ObjectReference, doorName.ResourceId);
        Assert.IsFalse(sectors.OfType<GoldWorldTriggerEvent>().Any(value => value.Reference == doorName.TriggerReference));
        Assert.IsFalse(sectors.OfType<GoldScriptResourceEvent>().Any(value => value.Name == doorName.Name));
        var containerPackets = messages.Skip(interestIndex + 1).Take(firstBank - interestIndex - 1)
            .Select(GoldGameEventDecoder.Decode).ToArray();
        var containers = session.Startup.Objects.Objects.ToDictionary(value => value.BaseState.ObjectReference);
        var chestCallbacks = itemCallbacks.Where(row => containers.ContainsKey(row.ObjectReference) &&
            row.Name.StartsWith("Take:", StringComparison.Ordinal)).ToArray();
        Assert.IsTrue(chestCallbacks.Length > 0);
        foreach (var row in chestCallbacks)
        {
            var position = Array.FindIndex(containerPackets, value => value is GoldObjectEvent obj && obj.ObjectReference == row.ObjectReference);
            Assert.IsTrue(position > 0, $"Missing startup chest for {row.Name}");
            var obj = (GoldObjectEvent)containerPackets[position];
            var container = GoldContainerState.FromPayload(obj.ObjectState);
            Assert.AreEqual(0u, container.Count);
            Assert.IsTrue(container.RemainingData.IsEmpty);
            Assert.IsTrue(container.Item.ItemData.SequenceEqual(containers[row.ObjectReference].CurrentValues.Span));
            var callbackPacket = (GoldDeathScriptEvent)containerPackets[position - 1];
            Assert.AreEqual(row.ObjectReference, callbackPacket.Registration.ObjectReference);
            Assert.AreEqual(row.Name, callbackPacket.Registration.ScriptText);
            var link = (GoldObjectTriggerEvent)containerPackets[position + 1];
            Assert.AreEqual(row.ObjectReference, link.ObjectReference);
            Assert.AreEqual(obj.BaseState.TriggerReference, link.TriggerReference);
            var trigger = GoldWorldTriggerState.FromPayload(uploadedTriggers[(int)link.TriggerReference].Data);
            Assert.AreEqual(row.ObjectReference, trigger.Referent);
            Assert.AreEqual((ushort)0, trigger.State);
        }
        var pendingRef = containers.Keys.First(reference => !chestCallbacks.Any(row => row.ObjectReference == reference) &&
            session.Startup.Triggers.Records.TryGetValue(containers[reference].BaseState.TriggerReference, out var trigger) &&
            trigger.Referent == reference);
        var pendingTrigger = GoldWorldTriggerState.FromPayload(uploadedTriggers[(int)containers[pendingRef].BaseState.TriggerReference].Data);
        Assert.AreEqual(0u, pendingTrigger.Referent);
        var compared = chestCallbacks.Single(row => row.Name == "Take:fillchest_chestR1_05");
        var producedChest = containerPackets.OfType<GoldObjectEvent>().Single(obj => obj.ObjectReference == compared.ObjectReference);
        var nativeChest = (GoldObjectEvent)GoldGameEventDecoder.Decode(new(0x16e, 1, 1, 0, HostLoadedContainerChecks.StartingChestWireExample()));
        Assert.AreEqual((nativeChest.BaseState.ObjectType, nativeChest.BaseState.Flags, nativeChest.BaseState.Sector,
            nativeChest.BaseState.X, nativeChest.BaseState.Y, nativeChest.BaseState.Surface, nativeChest.BaseState.Word28),
            (producedChest.BaseState.ObjectType, producedChest.BaseState.Flags, producedChest.BaseState.Sector,
                producedChest.BaseState.X, producedChest.BaseState.Y, producedChest.BaseState.Surface, producedChest.BaseState.Word28));
        Assert.AreEqual(nativeChest.PhysicalState!.Vector70.X, producedChest.PhysicalState!.Vector70.X, 0.000001f);
        Assert.AreEqual(nativeChest.PhysicalState.Vector70.Y, producedChest.PhysicalState.Vector70.Y, 0.000001f);
        Assert.IsTrue(nativeChest.ItemState!.ItemData.SequenceEqual(producedChest.ItemState!.ItemData));
        Assert.IsFalse(join.IsCompleted);
        Assert.AreEqual((byte)0, session.Replicas.LocalPlayerSlot);
        Assert.ThrowsException<InvalidOperationException>(() => session.GetApprovedPeerReadinessFlags(session.Replicas));
        await peer.SendAsync(new GoldMessage(0x18, 0, 1, 0, []));
        await join;
        Assert.AreEqual(WorldHostInitializationPhase.InitialWorldUploadApproved, session.Phase);
        Assert.AreEqual((byte)1, session.Replicas.LocalPlayerSlot);
        var graphicalReplica = new GoldWorldReplica();
        graphicalReplica.BeginSectorInterest(session.InitialWorldInterest!);
        Assert.ThrowsException<InvalidOperationException>(() => session.GetApprovedPeerReadinessFlags(graphicalReplica));
        graphicalReplica.SeedCharacter(session.Character!.HeroConstruction.RuntimePublication!);
        Assert.IsTrue(session.TrySeedApprovedInitialWorld(graphicalReplica));
        Assert.ThrowsException<InvalidOperationException>(() => session.GetApprovedPeerReadinessFlags(graphicalReplica));
        graphicalReplica.Apply(GoldGameEventDecoder.Decode(sectorReply!));
        Assert.AreEqual(0x110u, session.GetApprovedPeerReadinessFlags(graphicalReplica));
        Assert.IsTrue(session.Replicas.Objects.ContainsKey(startupReference));
        Assert.IsNotNull(session.Replicas.Objects[callbackItem.BaseState.ObjectReference].Item);
        Assert.IsNotNull(session.Replicas.Objects[preparedEffects[0].BaseState.ObjectReference].Fx);
        Assert.AreEqual(boundItem.BaseState.ObjectReference,
            session.Replicas.ScriptResources.ObjectBindings[boundItem.BaseState.ScriptResourceId]);
        Assert.IsTrue(session.Replicas.Objects.ContainsKey(trader.ObjectReference));
        using var archive = SacredGameplayWorldFactory.Load(installation);
        var retiredLoad = SacredNetworkWorldBinding.LoadAsync(archive, graphicalReplica, peer.Token);
        graphicalReplica.Clear();
        using (var retired = await retiredLoad)
        {
            Assert.IsFalse(retired.IsCurrentSession);
            Assert.ThrowsException<InvalidOperationException>(() => _ = retired.LocalHero);
            retired.Update();
        }
        using var binding = await SacredNetworkWorldBinding.LoadAsync(archive, session.Replicas, peer.Token);
        binding.IsMinimalHostApproved = () => true;
        var catalog = new ItemCatalog(ItemsPakArchive.Load(Path.Combine(installation, "pak", "Items.pak"))
            .ToDictionary(item => (uint)item.ItemIndex));
        using var projection = new SacredNetworkObjectWorld(binding, catalog, null, _ => { });
        projection.Update(binding.VisibleWorld, null);
        Assert.IsNotNull(projection.Objects[trader.ObjectReference].Replica?.Creature);
        Assert.IsFalse(projection.Objects.Values.Any(obj => obj.IsPresentationOnly && obj.Definition.ModelDesc.IsCreature),
            "Script-only creatures must never appear in multiplayer before their session actor is registered.");
        Assert.IsTrue(session.Replicas.Objects.ContainsKey(door.ObjectReference));
        Assert.AreEqual(door.ObjectReference, session.Replicas.WorldTriggers.Records[doorName.TriggerReference].Referent);
        Assert.IsTrue(session.Replicas.Objects.ContainsKey(compared.ObjectReference));
        Assert.AreEqual(1, session.Replicas.DeathScripts.Registrations.Count(row => row.ObjectReference == compared.ObjectReference));
        Assert.AreEqual(compared.ObjectReference,
            session.Replicas.WorldTriggers.Records[producedChest.BaseState.TriggerReference].Referent);
        var chestName = session.Replicas.ScriptResources.FindName("trgchestr1_05");
        Assert.IsNotNull(chestName);
        Assert.AreEqual(producedChest.BaseState.TriggerReference, chestName.TriggerReference);
        Assert.AreEqual(compared.ObjectReference, chestName.ResourceId);
        Assert.AreEqual(aliasBinding.Object, session.Replicas.FindScriptObject(alias.ResourceId));
        Assert.AreEqual((uint)dialogs.Count, session.Replicas.ScriptDialogs.BaselineCount);
        var worldBanks = session.Replicas.WorldBanks;
        var triggerPatches = worldBanks.TriggerPatches;
        Assert.AreEqual(patchPositions.Length, triggerPatches.Positions.Count);
        Assert.AreEqual(cellMap.Length, triggerPatches.Mappings.Count);
        Assert.AreEqual(0, triggerPatches.IncrementalPositions.Count);
        Assert.AreEqual(movementSectors.Count, session.Replicas.MovementTriggers.Sectors.Count);
        var callback = worldBanks.MovementCallbacks.Groups.Single(group => group.Name == "activate_tp21");
        Assert.AreEqual(new GoldMovementCallbackReference(9528855, true), callback.Functions.Single());
        Assert.IsTrue(worldBanks.ActualQuests.TryGetPayload(out var questIndices));
        CollectionAssert.AreEqual(session.Startup.Execution.Quests.Journal.GetIndices(), questIndices);
        Assert.AreEqual((uint)bank.Sections[0].Count, worldBanks.Quests.Journal.Count);
        var artwork = SacredNpcIconDefinitions.Load(installation);
        var firstQuest = session.Replicas.ScriptDialogs.Records.Single(pair =>
            pair.Value is { Name: "MP_Romata_99", AttachedObjectReference: > 16 });
        var firstQuestNpc = session.Replicas.Objects[firstQuest.Value.AttachedObjectReference];
        Assert.AreEqual(firstQuest.Key, firstQuestNpc.Creature!.DialogIndex);
        Assert.AreNotEqual(0u, firstQuestNpc.BaseState.Flags & SacredNpcOverheadState.DialogObjectFlag);
        Assert.AreEqual(0u, session.Replicas.ScriptDialogs.GetIcon(firstQuestNpc.Creature.DialogIndex));
        var selectors = session.Replicas.Objects.Values
            .Where(actor => actor.BaseState.ObjectReference > 16 && actor.Creature is { DialogIndex: > 0 and < 160000, ServiceFlags: 0 })
            .Select(actor =>
            {
                var creature = actor.Creature!;
                Assert.IsNotNull(session.Replicas.ScriptDialogs.GetIcon(creature.DialogIndex));
                return new SacredNpcOverheadState(actor.BaseState.Flags, creature.BehaviorFlags, creature.ServiceFlags,
                    creature.DialogIndex, creature.SimulationState).Select(false, false, false,
                        artwork.SimulationIcons, session.Replicas.ScriptDialogs.GetIcon);
            }).OfType<uint>().ToArray();
        Assert.IsTrue(selectors.Any(icon => artwork.Texture(icon) is null), "A hidden dialog icon must not fall back to a main quest.");
        Assert.IsTrue(selectors.Any(icon => artwork.Texture(icon) is not null && artwork.ColorArgb(icon) == 0xFF3F3F3F),
            "Completed dialogs must retain their gray icon.");
        Assert.IsTrue(selectors.Contains(0u), "The authored main-quest icon must remain available.");
        Assert.AreEqual(0u, session.Replicas.ScriptVariables.UnknownSlotCount);
        Assert.IsTrue(session.Replicas.SectorWork.IsComplete);
        binding.Dispose();
        Assert.IsFalse(binding.IsCurrentSession);
        Assert.AreEqual((byte)1, session.Replicas.LocalPlayerSlot);
        await CheckApprovedHostMovementAndInterestAsync(peer, session);
    }

    private static async Task CheckApprovedHostMovementAndInterestAsync(GoldLoopbackPeer peer, WorldHostInitializationSession session)
    {
        var replicas = session.Replicas;
        var slot = replicas.LocalPlayerSlot;
        var previous = replicas.SectorInterest.Center;
        var hero = replicas.Objects[slot];
        const ushort destinationSector = 2727;
        // The original-server scene reached this outdoor destination after graphical readiness.
        var destination = new GoldObjectPosition(
            (int)MathF.Round(3410.5068f * SacredNetworkPosition.NativeUnitsPerTile),
            (int)MathF.Round(2657.4924f * SacredNetworkPosition.NativeUnitsPerTile), 0, destinationSector);
        var move = GoldObjectPositionCodec.Create(slot, slot, destination, hero.BaseState.Word28);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            session.SendApprovedOwnedMovementAsync(move with { Origin = 2 }));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            session.SendApprovedOwnedMovementAsync(GoldWorldEnvironmentCodec.CreateRequest(slot)));
        Assert.AreEqual(hero.InstanceVersion, replicas.Objects[slot].InstanceVersion);
        Assert.AreEqual(hero.BaseState.Sector, replicas.Objects[slot].BaseState.Sector);

        await session.SendApprovedOwnedMovementAsync(move);
        var current = replicas.Objects[slot];
        Assert.AreEqual(hero.InstanceVersion, current.InstanceVersion);
        Assert.AreEqual(destination, new GoldObjectPosition(current.BaseState.X, current.BaseState.Y,
            current.BaseState.Surface, current.BaseState.Sector));

        var request = GoldSectorInterestPlanner.Create(session.Startup!.SectorIndex, destinationSector, previous,
            checked((uint)session.References.Available));
        await session.SendMinimalSectorInterestAsync(request);
        Assert.IsTrue(peer.Connection.Diagnostics.Recent.Any(entry => entry.Outgoing && entry.Opcode == GoldObjectLifecycleLayout.ReleaseOpcode),
            "The departed neighborhood has generated objects to release.");
        var wire = new List<GoldMessage>();
        while (!wire.Any(message => message.Opcode == GoldObjectLifecycleLayout.ReleaseOpcode))
            wire.AddRange((await peer.ReadClientBatchAsync()).Where(message => message.Opcode is
                GoldObjectPositionCodec.Opcode or GoldSectorInterestLayout.Opcode or GoldObjectLifecycleLayout.ReleaseOpcode));
        CollectionAssert.AreEqual(new ushort[] { GoldObjectPositionCodec.Opcode, GoldSectorInterestLayout.Opcode },
            wire.Take(2).Select(message => message.Opcode).ToArray());
        CollectionAssert.AreEqual(move.Payload, wire[0].Payload);
        CollectionAssert.AreEqual(request.ToPayload(), wire[1].Payload);
        Assert.AreEqual(destinationSector, replicas.SectorInterest.Center);
        Assert.IsFalse(replicas.SectorInterest.IsConfirmed);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => session.SendMinimalSectorInterestAsync(request));

        var reply = new byte[GoldSectorEntryLayout.Size];
        var entered = replicas.SectorInterest.Requested.OrderBy(sector => sector == destinationSector ? 0 : 1).ToArray();
        for (var index = 0; index < entered.Length; index++)
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(GoldSectorEntryLayout.SectorsOffset + index * sizeof(ushort)), entered[index]);
        await peer.SendAsync(new GoldMessage(GoldSectorEntryLayout.Opcode, 0, 0, 0, reply));
        GoldSectorWork? next;
        while ((next = (await session.ReadNextSectorWorkAsync(peer.Token)).Work) is null)
            await Task.Delay(5, peer.Token);
        Assert.AreEqual(destinationSector, next.Entry.Sector);
        Assert.IsTrue(replicas.SectorInterest.IsConfirmed);
        Assert.IsTrue(session.IsCurrent);
        Assert.AreEqual(hero.InstanceVersion, replicas.Objects[slot].InstanceVersion);
    }

    [TestMethod]
    public async Task EnterCallbackRetainsInstructionGrantsAndActorWithActualLowBandwidthSetting()
    {
        var installation = Environment.GetEnvironmentVariable("SACRED_GAME_DIRECTORY") ?? @"E:\SteamLibrary\steamapps\common\Sacred Gold";
        if (!File.Exists(Path.Combine(installation, "Sacred.exe"))) Assert.Inconclusive("Installed Gold data required.");
        var source = WorldHostSavedCharacterSource.ReadSelected(installation, 1);
        await using var peer = await GoldLoopbackPeer.StartHostAsync(source, 1, default, null);
        peer.AllowLongPreparation();
        await peer.SendAsync(new(0x11, 0, 0, 1, [1, 1, 0, 0, 0, 0]), Words(0x1e, [0x110]),
            new(0x1b, 0, 0, 1, HostPlayerCountChecks.WireExample(RepositoryFiles.Root)),
            Words(0x153, Enumerable.Range(17, 4000).Select(value => (uint)value).ToArray()), Words(0x154, [2269, 2000]));
        var session = peer.HostSession!;
        await session.WaitForReservationsAsync(peer.Token);
        await session.PublishCharacterAsync(peer.Token);
        var startup = await session.InitializeAsync(installation, SacredCampaignFiles.Resolve(installation), peer.Token);
        Assert.IsTrue(startup.Execution.StartupCompleted);
        Assert.IsTrue(await session.ContinueCampaignAsync(peer.Token));
        var interest = session.RequestInitialInterestAsync(installation, peer.Token);
        GoldSectorInterestRequest? request = null;
        while (request is null)
            foreach (var message in await peer.ReadClientBatchAsync())
                if (message.Opcode == 0x148) request = GoldSectorInterestRequest.FromPayload(message.Payload);
        // Confirm the first neighbor separately so both waiters see a partial neighborhood.
        var reply = new byte[62];
        var ordered = new ushort[] { 2502 }.Concat(Enumerable.Range(0, 9).Select(request.GetEnteredSector).Where(id => id != 2502)).ToArray();
        for (var index = 0; index < ordered.Length; index++)
        { BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(4 + index * 2), ordered[index]); reply[40 + index] = 1; reply[49 + index] = 1; }
        var partial = new byte[GoldSectorEntryLayout.Size];
        BinaryPrimitives.WriteUInt16LittleEndian(partial.AsSpan(GoldSectorEntryLayout.SectorsOffset), ordered[0]);
        partial[GoldSectorEntryLayout.ScriptModesOffset] = 1;
        partial[GoldSectorEntryLayout.InitializeFlagsOffset] = 1;
        await peer.SendAsync(new GoldMessage(GoldSectorEntryLayout.Opcode, 0, 0, 1, partial));
        while ((await session.ReadNextSectorWorkAsync(peer.Token)).Work is null)
            await Task.Delay(5, peer.Token);
        Assert.IsFalse(interest.IsCompleted, "One actual instruction does not confirm the whole neighborhood.");

        using var cancelWaiter = CancellationTokenSource.CreateLinkedTokenSource(peer.Token);
        var canceledInterest = session.RequestInitialInterestAsync(installation, cancelWaiter.Token);
        cancelWaiter.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => canceledInterest);
        Assert.IsFalse(interest.IsCompleted);

        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(GoldSectorEntryLayout.SectorsOffset), 0);
        reply[GoldSectorEntryLayout.ScriptModesOffset] = 0;
        reply[GoldSectorEntryLayout.InitializeFlagsOffset] = 0;
        await peer.SendAsync(new GoldMessage(GoldSectorEntryLayout.Opcode, 0, 0, 1, reply));
        await interest;
        await session.RequestInitialInterestAsync(installation, peer.Token);
        Assert.AreEqual(1, peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode == GoldSectorEntryLayout.Opcode));
        Assert.AreEqual(true, await session.InitializeSectorAsync(installation, 2502, peer.Token));
        var init = session.RegionInitialization!.InitialSector!;
        Assert.AreEqual(1881, startup.SectorRestoreSource!.Count);
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => init.ContinueFinalPatchesAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => init.ContinueCompletionAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => init.ContinueRestorationAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => init.ContinueSectorEntryAsync(peer.Token));
        Assert.AreEqual(true, await init.ContinueRegionEntryAsync(peer.Token));
        var actor = session.ActiveHero!.Actor;
        var references = session.References.Available;
        var triggers = session.Replicas.TriggerReferences.Available;
        var nodes = startup.Objects.Creatures!.Factory.Activation.Nodes.Count;
        var seed = session.ActiveHero.RandomState;
        var before = startup.Execution.ExecutedCommands;
        Assert.IsTrue(await init.ContinueSectorEntryAsync(peer.Token));
        Assert.IsTrue(init.SectorEntry!.IsCompleted); Assert.IsNull(init.SectorEntry.Blocker);
        Assert.AreEqual((ushort)17004, init.SectorEntry.FunctionIndex);
        Assert.AreEqual((byte)1, session.NetworkSpeedSettings);
        Assert.AreEqual(3, startup.Objects.Creatures.SkippedEntryCreatures);
        Assert.AreEqual(2, init.SectorEntry.PopulationCommands);
        Assert.AreEqual(1, startup.Execution.SpawnEquipment.Count);
        var expected = new Sacred.Core.Runtime.SacredRandomSequence(seed);
        for (var index = 0; index < 3; index++) _ = expected.Next();
        Assert.AreEqual(expected.State, session.ActiveHero.RandomState);
        Assert.AreEqual(before + 7, startup.Execution.ExecutedCommands);
        var environment = init.Environment.ToPayload();
        Assert.IsTrue(await init.ContinueSectorEntryAsync(peer.Token));
        CollectionAssert.AreEqual(environment, init.Environment.ToPayload());
        Assert.AreEqual(expected.State, session.ActiveHero.RandomState);
        Assert.AreEqual(before + 7, startup.Execution.ExecutedCommands);
        Assert.AreEqual(references, session.References.Available); Assert.AreEqual(triggers, session.Replicas.TriggerReferences.Available);
        Assert.AreEqual(nodes, startup.Objects.Creatures.Factory.Activation.Nodes.Count);
        Assert.AreSame(actor, session.ActiveHero.Actor);
        Assert.AreEqual(GoldSectorWorkState.Executing, init.Instruction!.State);
        Assert.IsFalse(session.Replicas.SectorWork.IsComplete); Assert.IsFalse(session.AdmissionReceipt!.DeliveryComplete);
        Assert.IsFalse(startup.Execution.IsEnteringSector); Assert.IsNull(startup.Execution.CurrentSector);
        Assert.IsNull(startup.Execution.LocalNetworkSpeedSettings); Assert.IsFalse(startup.Execution.IsInvalidated);
        // Controlled module input for the permanent installed fixture; the live
        // driver leaves the actual shared sequence untouched.
        startup.Objects.Creatures.Random.Reset(0);
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => init.ContinueRestorationAsync(peer.Token));
        Assert.IsTrue(await init.ContinueAmbientAsync(peer.Token));
        var ambient = init.AmbientPopulation!;
        Assert.IsTrue(ambient.IsCompleted); Assert.AreEqual(2, ambient.Created);
        Assert.AreEqual(ambient.Created, ambient.Publications.Count);
        Assert.AreEqual(references - ambient.Created, session.References.Available);
        Assert.AreEqual(nodes + ambient.Created, startup.Objects.Creatures.Factory.Activation.Nodes.Count);
        Assert.IsTrue(ambient.References.All(reference => startup.Objects.Creatures.Factory.Actors[reference].Node.Active));
        Assert.IsTrue(ambient.References.All(reference => startup.Objects.Creatures.Terrain!.Membership.Get(2502).Contains(reference)));
        var published = new List<GoldMessage>();
        while (published.Count < ambient.Created)
            published.AddRange((await peer.ReadClientBatchAsync()).Where(message => message.Opcode == 0x16f));
        Assert.AreEqual(ambient.Created, published.Count);
        for (var index = 0; index < published.Count; index++) CollectionAssert.AreEqual(ambient.Publications[index].Payload, published[index].Payload);
        var sends = peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode == 0x16f);
        var afterAmbient = startup.Objects.Creatures.Random.State;
        Assert.IsTrue(await init.ContinueAmbientAsync(peer.Token));
        Assert.AreEqual(afterAmbient, startup.Objects.Creatures.Random.State);
        Assert.AreEqual(2, ambient.Created);
        Assert.AreEqual(sends, peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode == 0x16f));
        Assert.AreEqual(before + 7, startup.Execution.ExecutedCommands);
        Assert.IsFalse(session.Replicas.SectorWork.IsComplete); Assert.IsFalse(session.AdmissionReceipt.DeliveryComplete);
        var availableAfterAmbient = session.References.Available;
        Assert.IsTrue(await init.ContinueRestorationAsync(peer.Token));
        var restoration = init.Restoration!;
        Assert.IsTrue(restoration.IsCompleted); Assert.AreEqual(1881, restoration.SourceCount); Assert.AreEqual(0, restoration.RestoredCount);
        Assert.IsTrue(await init.ContinueRestorationAsync(peer.Token)); Assert.AreSame(restoration, init.Restoration);
        Assert.AreEqual(afterAmbient, startup.Objects.Creatures.Random.State);
        Assert.AreEqual(availableAfterAmbient, session.References.Available);
        Assert.AreEqual(sends, peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode == 0x16f));
        Assert.AreEqual(GoldSectorWorkState.Executing, init.Instruction.State);
        Assert.IsFalse(session.Replicas.SectorWork.IsComplete); Assert.IsFalse(session.AdmissionReceipt.DeliveryComplete);
        var pendingMouseovers = startup.Execution.Mouseovers!.Pending.Where(value => value.X / 64 == init.Environment.Coordinate.X && value.Y / 64 == init.Environment.Coordinate.Y).ToArray();
        var pendingTriggers = startup.Triggers.PendingPositions.Where(value => value.Position.X / 64 == init.Environment.Coordinate.X && value.Position.Y / 64 == init.Environment.Coordinate.Y).ToArray();
        Assert.IsTrue(await init.ContinueFinalPatchesAsync(peer.Token));
        var patches = init.FinalPatches!;
        Assert.IsTrue(patches.IsCompleted);
        Assert.AreEqual(pendingMouseovers.Length, patches.MouseoverCount); Assert.AreEqual(pendingTriggers.Length, patches.TriggerPositionCount);
        foreach (var position in pendingTriggers.Where(value => value.Position.Z == 0))
            Assert.AreEqual(4, (int)startup.Objects.Creatures.Terrain!.Tiles.GetTile(position.Position.X, position.Position.Y)!.Value.PathFlags & 4);
        foreach (var patch in pendingMouseovers.Where(value => value.Surface == 0))
            Assert.AreEqual(128, (int)startup.Objects.Creatures.Terrain!.Tiles.GetTile(patch.X, patch.Y)!.Value.PathFlags & 128);
        Assert.IsTrue(await init.ContinueFinalPatchesAsync(peer.Token)); Assert.AreSame(patches, init.FinalPatches);
        Assert.AreEqual(afterAmbient, startup.Objects.Creatures.Random.State);
        Assert.AreEqual(availableAfterAmbient, session.References.Available);
        Assert.AreEqual(sends, peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode == 0x16f));
        Assert.AreEqual(GoldSectorWorkState.Executing, init.Instruction.State);
        Assert.IsFalse(session.Replicas.SectorWork.IsComplete); Assert.IsFalse(session.AdmissionReceipt.DeliveryComplete);
        var activationCount = startup.Objects.Creatures.Factory.Activation.ActivationCount;
        var activationRecords = startup.Objects.Creatures.Factory.Activation.Records.Count;
        var dormant = startup.Objects.Creatures.Terrain!.Membership.Get(2502)
            .Select(reference => startup.Objects.Creatures.Factory.Actors[reference]).Where(value => !value.Node.Active).ToArray();
        var retiringItems = dormant.SelectMany(value => value.EquipmentReferences).Where(value => value != 0).ToArray();
        var activeNodes = startup.Objects.Creatures.Factory.Activation.Nodes.Count;
        foreach (var reference in startup.Objects.Creatures.Terrain!.Membership.Get(2502))
        {
            var member = startup.Objects.Creatures.Factory.Actors[reference];
            if (member.Node.Active) continue;
            Console.WriteLine($"Activation member {reference}, type {member.Base.ObjectType}, position {member.Base.X}/{member.Base.Y}/{member.Base.Surface}, node {member.Node.Flags}, flags {member.Base.Flags:X8}.");
            foreach (var itemRef in member.EquipmentReferences.Where(value => value != 0))
            {
                var item = startup.Objects.Creatures.EquipmentFactory.Items[itemRef];
                Console.WriteLine($"Activation item {itemRef}, type {item.Physical.Base.ObjectType}, node {item.Node.Flags}, flags {item.Physical.Base.Flags:X8}, parent {item.Physical.AttachmentParent}, position {item.Physical.Base.X}/{item.Physical.Base.Y}/{item.Physical.Base.Surface}, sector {item.Physical.Base.Sector}.");
            }
        }
        Assert.IsTrue(await init.ContinueCompletionAsync(peer.Token));
        var completion = init.Completion!;
        Assert.IsTrue(completion.IsCompleted); Assert.AreEqual((ushort)2502, completion.Sector);
        Assert.AreEqual(GoldWeatherEventKind.EnterSector, completion.NotificationKind);
        Assert.AreEqual(ambient.Created + dormant.Length, completion.CheckedMembers);
        Assert.AreEqual(dormant.Length, completion.ActivatedActors);
        Assert.IsTrue(dormant.All(value => value.Node.Active));
        Assert.IsTrue(retiringItems.All(reference => !startup.Objects.Creatures.EquipmentFactory.Items[reference].Node.Active));
        Assert.AreEqual(GoldSectorWorkState.Completed, session.Replicas.SectorWork.Work[init.Instruction.Id].State);
        Assert.AreEqual(8, session.Replicas.SectorWork.PendingCount);
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2502));
        Assert.IsTrue(await init.ContinueCompletionAsync(peer.Token)); Assert.AreSame(completion, init.Completion);
        Assert.AreEqual(activationCount + (uint)dormant.Length, startup.Objects.Creatures.Factory.Activation.ActivationCount);
        Assert.AreEqual(activationRecords + dormant.Length, startup.Objects.Creatures.Factory.Activation.Records.Count);
        Assert.AreEqual(activeNodes + dormant.Length - retiringItems.Length, startup.Objects.Creatures.Factory.Activation.Nodes.Count);
        Assert.AreEqual(afterAmbient, startup.Objects.Creatures.Random.State);
        Assert.AreEqual(availableAfterAmbient, session.References.Available);
        Assert.AreEqual(sends, peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode == 0x16f));
        Assert.IsFalse(peer.Connection.Diagnostics.Recent.Any(row => row.Outgoing && row.Opcode == 0x14c));
        Assert.IsFalse(session.Replicas.SectorWork.IsComplete); Assert.IsFalse(session.AdmissionReceipt.DeliveryComplete);
        Assert.AreEqual(true, await session.InitializeSectorAsync(installation, ordered[1], peer.Token));
        var next = session.RegionInitialization.InitialSector!;
        Assert.AreNotSame(init, next); Assert.AreEqual(ordered[1], next.Environment.Sector);
        Assert.AreEqual(GoldSectorWorkState.Executing, next.Instruction!.State);
        var nextRandom = startup.Objects.Creatures.Random.State;
        var nextReferences = session.References.Available;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => init.ContinueAmbientAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => init.ContinueRegionEntryAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => init.ContinueSectorEntryAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => init.ContinueRestorationAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => init.ContinueFinalPatchesAsync(peer.Token));
        Assert.IsTrue(await init.ContinueCompletionAsync(peer.Token));
        Assert.AreEqual(nextRandom, startup.Objects.Creatures.Random.State);
        Assert.AreEqual(nextReferences, session.References.Available);
        Assert.AreEqual(8, session.Replicas.SectorWork.PendingCount);
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2502));
        Assert.AreEqual((ushort)2503, next.Environment.Sector);
        _ = await next.ContinueRegionEntryAsync(peer.Token);
        var effects = startup.Objects.Creatures.Effects!;
        var priorEffects = effects.Created.Count;
        var beforeEnteredReferences = session.References.Available;
        var beforeEnteredNodes = startup.Objects.Creatures.Factory.Activation.Nodes.Count;
        var creatures = startup.Objects.Creatures;
        var preparedCount = creatures.Prepared.Count;
        Assert.IsTrue(await next.ContinueSectorEntryAsync(peer.Token));
        var entry = next.SectorEntry!;
        Assert.IsTrue(entry.IsCompleted);
        Assert.IsNull(entry.Blocker);
        Assert.AreEqual(priorEffects + 1, effects.Created.Count);
        var effect = effects.Created.Last();
        Assert.AreEqual((ushort)2503, effect.BaseState.Sector);
        Assert.AreEqual(180289, effect.BaseState.X); Assert.AreEqual(133385, effect.BaseState.Y);
        Assert.AreEqual(0x90000000u, effect.BaseState.Flags); Assert.AreEqual(0x10000000u, effect.State.BaseState.Flags);
        Assert.IsTrue(effect.Node.Active);
        Assert.IsTrue(startup.Objects.Creatures.Terrain.Membership.Get(2503).Contains(effect.BaseState.ObjectReference));
        Assert.AreEqual(effect.BaseState.ObjectReference, startup.Objects.Creatures.Terrain.Tiles.GetTile(3359,2485)!.Value.WorldObjectChainHeadId);
        Assert.AreEqual(preparedCount + 1, creatures.Prepared.Count);
        var npc = creatures.Prepared.Last();
        Assert.IsTrue(npc.PacketReady);
        Assert.AreEqual(0x90400000u, npc.Actor!.Base.Flags);
        Assert.IsTrue(npc.Actor.Node.Active);
        Assert.AreSame(npc.Actor, creatures.Factory.Actors[npc.Actor.Base.ObjectReference]);
        Assert.IsTrue(creatures.Terrain.Membership.Get(2503).Contains(npc.Actor.Base.ObjectReference));
        Assert.AreEqual(npc.Actor.Base.ObjectReference, creatures.Terrain.Tiles.GetTile(
            SacredWorldCoordinates.WorldToTile(npc.Actor.Base.X), SacredWorldCoordinates.WorldToTile(npc.Actor.Base.Y))!.Value.WorldObjectChainHeadId);
        Assert.AreEqual(beforeEnteredReferences - 4, session.References.Available);
        Assert.AreEqual(beforeEnteredNodes + 4, creatures.Factory.Activation.Nodes.Count);
        Assert.AreEqual(npc.RandomStateAfter, creatures.Random.State);
        Assert.IsFalse(npc.Equipment[0].Generated);
        Assert.IsTrue(npc.Equipment[1].Generated);
        CollectionAssert.AreEqual(new ushort[] { 0x16f, 0x16e, 0x16e }, npc.Publications.Select(message => message.Opcode).ToArray());
        CollectionAssert.AreEqual(new[] { npc.Actor.Base.ObjectReference, npc.Equipment[0].Physical.Base.ObjectReference,
            npc.Equipment[1].Physical.Base.ObjectReference },
            npc.Publications.Select(message => ((GoldObjectEvent)GoldGameEventDecoder.Decode(message)).BaseState.ObjectReference).ToArray());
        var expectedPublications = npc.Publications.Prepend(effect.Publication).ToArray();
        var receivedPublications = new List<GoldMessage>();
        while (receivedPublications.Count < expectedPublications.Length)
            receivedPublications.AddRange((await peer.ReadClientBatchAsync()).Where(message => message.Opcode is 0x16f or 0x16e));
        Assert.AreEqual(expectedPublications.Length, receivedPublications.Count);
        for (var index = 0; index < expectedPublications.Length; index++)
        {
            Assert.AreEqual(expectedPublications[index].Opcode, receivedPublications[index].Opcode);
            CollectionAssert.AreEqual(expectedPublications[index].Payload, receivedPublications[index].Payload);
        }
        var randomAfterEntry = creatures.Random.State;
        var sendsAfterEntry = peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode is 0x16f or 0x16e);
        Assert.IsTrue(await next.ContinueSectorEntryAsync(peer.Token));
        Assert.AreEqual(expectedPublications.Length, entry.SentPublications);
        Assert.AreEqual(sendsAfterEntry, peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode is 0x16f or 0x16e));
        Assert.AreEqual(randomAfterEntry, creatures.Random.State);
        Assert.AreEqual(beforeEnteredReferences - 4, session.References.Available);
        Assert.AreEqual(preparedCount + 1, creatures.Prepared.Count);
        Assert.AreEqual(priorEffects + 1, effects.Created.Count);
        Assert.IsNull(startup.Execution.CurrentSectorRuntimeFlags);
        Assert.IsFalse(session.AdmissionReceipt.DeliveryComplete);

        Assert.IsTrue(await next.ContinueAmbientAsync(peer.Token));
        Assert.IsTrue(await next.ContinueRestorationAsync(peer.Token));
        Assert.IsTrue(await next.ContinueFinalPatchesAsync(peer.Token));
        Assert.IsTrue(await next.ContinueCompletionAsync(peer.Token));
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2503));
        Assert.AreEqual(7, session.Replicas.SectorWork.PendingCount);
        var beforeInit = creatures.Prepared.Count;
        var available = session.References.Available;
        Assert.AreEqual(true, await session.InitializeSectorAsync(installation, 2504, peer.Token));
        var initActors = creatures.Prepared.Skip(beforeInit).ToArray();
        Assert.AreEqual(8, initActors.Length);
        Assert.AreEqual(available - 16, session.References.Available);
        foreach (var prepared in initActors)
        {
            Assert.IsTrue(prepared.Actor!.Node.Active);
            Assert.AreEqual(0u, prepared.Actor.Base.Flags & 0x90000000u);
            Assert.IsTrue(creatures.Terrain!.Membership.Get(2504).Contains(prepared.Actor.Base.ObjectReference));
        }
        var expectedInit = initActors.SelectMany(value => value.Publications).ToArray();
        Assert.AreEqual(16, expectedInit.Length);
        var initMessages = new List<GoldMessage>();
        while (initMessages.Count < expectedInit.Length)
            foreach (var message in await peer.ReadClientBatchAsync())
                if (message.Opcode is 0x16f or 0x16e && (initMessages.Count != 0 || message.Payload.SequenceEqual(expectedInit[0].Payload)))
                    initMessages.Add(message);
        Assert.AreEqual(expectedInit.Length, initMessages.Count);
        for (var i = 0; i < expectedInit.Length; i++)
        {
            Assert.AreEqual(expectedInit[i].Opcode, initMessages[i].Opcode);
            CollectionAssert.AreEqual(expectedInit[i].Payload, initMessages[i].Payload);
        }
        var initSends = peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode is 0x16f or 0x16e);
        var initRng = creatures.Random.State;
        Assert.AreEqual(true, await session.InitializeSectorAsync(installation, 2504, peer.Token));
        Assert.AreEqual(initRng, creatures.Random.State);
        Assert.AreEqual(initSends, peer.Connection.Diagnostics.Recent.Count(row => row.Outgoing && row.Opcode is 0x16f or 0x16e));
        var beforeMixedActors = creatures.Prepared.Count;
        var beforeMixedPublications = startup.Triggers.Publications.Count;
        var diagnostics = new List<string>();
        var beforeMixedObjects = 0;
        var beforeMixedTriggers = 0u;
        WorldHostSectorInitialization? fourth = null;
        using var stopAfterFourth = CancellationTokenSource.CreateLinkedTokenSource(peer.Token);
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => WorldHostSectorSequence.RunAsync(session, installation, message =>
        {
            diagnostics.Add(message);
            var current = session.RegionInitialization?.InitialSector;
            if (current is { Environment.Sector: 2504, Completion.IsCompleted: true })
            {
                beforeMixedObjects = session.References.Available;
                beforeMixedTriggers = session.Replicas.TriggerReferences.Available;
            }
            if (current is { Environment.Sector: 2582, Completion.IsCompleted: true })
            {
                fourth = current;
                stopAfterFourth.Cancel();
            }
        }, stopAfterFourth.Token));
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2504));
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2582));
        Assert.IsNotNull(fourth);
        Assert.AreEqual(GoldSectorWorkState.Completed, session.Replicas.SectorWork.Work[fourth.Instruction!.Id].State);
        Console.WriteLine(diagnostics.Last());
        Assert.IsTrue(fourth.IsCompleted, diagnostics.Last());
        Assert.IsTrue(fourth.SectorEntry!.IsCompleted);
        Assert.IsNull(fourth.SectorEntry.Blocker);
        Assert.AreEqual(fourth.SectorEntry.Publications.Count, fourth.SectorEntry.SentPublications);
        Assert.AreEqual(beforeMixedObjects - 11, session.References.Available);
        Assert.AreEqual(beforeMixedTriggers - 2, session.Replicas.TriggerReferences.Available);
        await CheckMixedInitPublicationsAsync(peer, beforeMixedActors, beforeMixedPublications, fourth.SectorEntry.Publications);
        Assert.AreEqual(5, session.Replicas.SectorWork.PendingCount);
        Assert.IsFalse(session.AdmissionReceipt.DeliveryComplete);
        CheckRaisedSmokePlacement(session);
        CheckEnteredDoorPlacement(session);
        Assert.AreEqual(true, await session.InitializeSectorAsync(installation, 2656, peer.Token));
        var fifth = session.RegionInitialization!.InitialSector!;
        CheckReloadedChests(startup);
        Assert.IsNotNull(await fifth.ContinueRegionEntryAsync(peer.Token));
        var beforeFireReferences = session.References.Available;
        var beforeFireRandom = creatures.Random.State;
        var beforeFireSkipped = creatures.SkippedEntryCreatures;
        Assert.IsTrue(await fifth.ContinueSectorEntryAsync(peer.Token));
        Assert.AreEqual(beforeFireReferences - 6, session.References.Available);
        var expectedFireRandom = new Sacred.Core.Runtime.SacredRandomSequence(beforeFireRandom);
        for (var index = beforeFireSkipped; index < creatures.SkippedEntryCreatures; index++) expectedFireRandom.Next();
        Assert.AreEqual(expectedFireRandom.State, creatures.Random.State);
        await CheckSmallFirePlacementAsync(peer, fifth);
        Assert.IsTrue(await fifth.ContinueAmbientAsync(peer.Token));
        Assert.IsTrue(await fifth.ContinueRestorationAsync(peer.Token));
        Assert.IsTrue(await fifth.ContinueFinalPatchesAsync(peer.Token));
        Assert.IsTrue(await fifth.ContinueCompletionAsync(peer.Token));
        var beforeUnarmedActors = creatures.Prepared.Count;
        var beforeUnarmedObjects = session.References.Available;
        var beforeUnarmedTriggers = session.Replicas.TriggerReferences.Available;
        var beforeUnarmedTriggerPublications = startup.Triggers.Publications.Count;
        Assert.AreEqual(true, await session.InitializeSectorAsync(installation, 2655, peer.Token));
        var doorwaySector = session.RegionInitialization.InitialSector!;
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2656));
        Assert.AreEqual(4, session.Replicas.SectorWork.PendingCount);
        Assert.AreEqual(beforeUnarmedObjects - 9, session.References.Available);
        Assert.AreEqual(beforeUnarmedTriggers - 2, session.Replicas.TriggerReferences.Available);
        await CheckUnarmedInitPublicationsAsync(peer, beforeUnarmedActors, beforeUnarmedTriggerPublications);
        Assert.IsNotNull(await doorwaySector.ContinueRegionEntryAsync(peer.Token));
        await CheckWeaponFirstEntryAsync(peer, doorwaySector);
        CheckEnteredDoorPlacement(session, "native-host-entered-doorways");
        Assert.IsNotNull((await session.PrepareBankSourcesAsync(peer.Token)).Single(source => source.Name == "region singleton final flags").Blocker);
        var sectorLog = new List<string>();
        Assert.IsTrue(await WorldHostSectorSequence.RunAsync(session, installation, sectorLog.Add, peer.Token), sectorLog.LastOrDefault());
        foreach (var line in sectorLog) Console.WriteLine(line);
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2655));
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2654));
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2580));
        Assert.IsTrue(session.Replicas.SectorWork.IsSectorComplete(2581));
        Assert.AreEqual(0, session.Replicas.SectorWork.PendingCount);
        Assert.IsFalse(session.AdmissionReceipt.DeliveryComplete);
        CheckEnteredDoorPlacement(session, "native-host-entered-hero-sector-doors");
        CheckEnteredTraderPlacement(session);
        var finalSector = session.RegionInitialization.InitialSector!;
        Assert.AreEqual(32, finalSector.SectorEntry!.SentPublications);
        Assert.AreEqual(32, finalSector.SectorEntry.Publications.Count);
        var outdoorActors = creatures.Prepared.Where(value => value.Blueprint.SourceOffset is 0x2B4C65 or 0x2B4D42).ToArray();
        Assert.AreEqual(2, outdoorActors.Length);
        foreach (var prepared in outdoorActors)
        {
            Assert.IsTrue(prepared.Actor!.Node.Active);
            Assert.IsTrue(prepared.Equipment.Single().Generated);
            CollectionAssert.AreEqual(new ushort[] { 0x16f, 0x16e }, prepared.Publications.Select(message => message.Opcode).ToArray());
        }
        var banks = await session.PrepareBankSourcesAsync(peer.Token);
        using var bank1 = HostSectorInitializationChecks.Read(RepositoryFiles.Root, "native-host-bank1-sources");
        foreach (var captured in bank1.RootElement.GetProperty("captures").EnumerateArray())
        {
            var regions = banks.Single(source => source.Name == "region singleton final flags");
            Assert.IsNull(regions.Blocker);
            Assert.AreEqual(GoldWorldRegionTableLayout.Size, regions.Bytes.Length);
            Assert.AreEqual(captured.GetProperty("region_sha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(regions.Bytes.Span)));
            var triggerSource = banks.Single(source => source.Name == "runtime triggers");
            Assert.IsNull(triggerSource.Blocker);
            Assert.AreEqual(captured.GetProperty("trigger_count").GetUInt32(), triggerSource.Count);
            var gap = checked((int)captured.GetProperty("authored_count").GetUInt32());
            Assert.IsFalse(startup.Triggers.Records.ContainsKey((uint)gap));
            Assert.AreEqual(1u, startup.Triggers.UnknownSlotCount);
            const int stride = SacredWorldTriggerLayout.SerializedSize;
            CollectionAssert.AreEqual(HostSectorInitializationChecks.Bytes(captured, "gap_hex"), triggerSource.Bytes.Slice(gap * stride, stride).ToArray());
            var neighbors = captured.GetProperty("neighbor_hex");
            CollectionAssert.AreEqual(Convert.FromHexString(neighbors[0].GetString()!), triggerSource.Bytes.Slice((gap - 1) * stride, stride).ToArray());
            var capturedGrant = GoldWorldTriggerState.FromPayload(Convert.FromHexString(neighbors[1].GetString()!));
            var generatedGrant = GoldWorldTriggerState.FromPayload(triggerSource.Bytes.Slice((gap + 1) * stride, stride).Span);
            Assert.AreEqual(capturedGrant with { Referent = generatedGrant.Referent }, generatedGrant);
            Assert.AreEqual(startup.Triggers.Records[generatedGrant.Reference], generatedGrant);
            var journal = banks.Single(source => source.Name == "quest journal");
            Assert.AreEqual(captured.GetProperty("journal_count").GetUInt32(), journal.Count);
            Assert.AreEqual(captured.GetProperty("journal_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(journal.Bytes.Span)));
            var indices = banks.Single(source => source.Name == "actual quest indices");
            CollectionAssert.AreEqual(HostSectorInitializationChecks.Bytes(captured, "quest_indices_hex"), indices.Bytes.ToArray());
            var variables = banks.Single(source => source.Name == "script variables");
            Assert.AreEqual(captured.GetProperty("variables_count").GetUInt32(), variables.Count);
            var orderedNames = System.Text.Encoding.Latin1.GetBytes(string.Join('\0', variables.Bytes.ToArray()
                .Chunk(GoldScriptVariableLayout.RecordSize).Select(bytes => GoldScriptVariableRecord.FromPayload(bytes).Name)));
            Assert.AreEqual(captured.GetProperty("variable_names_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(orderedNames)));
            var positions = banks.Single(source => source.Name == "trigger patch positions");
            Assert.AreEqual(captured.GetProperty("positions_count").GetUInt32(), positions.Count);
            Assert.AreEqual(captured.GetProperty("positions_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(positions.Bytes.Span)));
            var mercenaries = banks.Single(source => source.Name == "mercenary placements");
            Assert.AreEqual(captured.GetProperty("mercenary_count").GetUInt32(), mercenaries.Count);
            Assert.AreEqual(captured.GetProperty("mercenary_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(mercenaries.Bytes.Span)));
            var map = banks.Single(source => source.Name == "map markers");
            Assert.AreEqual(captured.GetProperty("map_count").GetUInt32(), map.Count);
            Assert.AreEqual(captured.GetProperty("map_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(map.Bytes.Span)));
            var associations = banks.Single(source => source.Name == "normalized dialog associations");
            Assert.AreEqual(GoldWorldBankLayout.DialogAssociationBankSection, associations.Section);
            Assert.AreEqual(captured.GetProperty("association_count").GetUInt32(), associations.Count);
            var keys = associations.Bytes.ToArray().Chunk(SacredScriptDialogAssociationLayout.SerializedSize)
                .SelectMany(row => row.AsSpan(SacredScriptDialogAssociationLayout.TypeReferenceOffset, sizeof(uint) + sizeof(ushort)).ToArray()).ToArray();
            Assert.AreEqual(captured.GetProperty("association_keys_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(keys)));
            var mouseovers = banks.Single(source => source.Name == "pending mouseovers");
            Assert.AreEqual(GoldSectorScriptPatch.BankSection, mouseovers.Section);
            Assert.AreEqual(captured.GetProperty("mouseover_count").GetUInt32(), mouseovers.Count);
            var mouseoverFields = new List<byte>(mouseovers.Bytes.Length);
            foreach (var row in mouseovers.Bytes.ToArray().Chunk(GoldSectorScriptPatch.Size))
            {
                var patch = GoldSectorScriptPatch.FromPayload(row);
                // Original runs choose different pool coordinates from their live RNG state.
                if (patch.Callback == "VERSTECK") row.AsSpan(0, 2 * sizeof(ushort)).Clear();
                var callback = row.AsSpan(24);
                var terminator = callback.IndexOf((byte)0);
                if (terminator >= 0) callback[terminator..].Clear();
                mouseoverFields.AddRange(row);
            }
            Assert.AreEqual(captured.GetProperty("mouseover_fields_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(mouseoverFields.ToArray())));
        }
        foreach (var bankSource in banks)
            Console.WriteLine($"Bank {bankSource.Bank:X3}/{bankSource.Section} {bankSource.Name}, {bankSource.Count} records, {bankSource.Bytes.Length} bytes, pending {bankSource.Blocker}");
        await session.DisposeAsync();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => init.ContinueSectorEntryAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => init.ContinueRestorationAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => init.ContinueFinalPatchesAsync(peer.Token));
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => init.ContinueCompletionAsync(peer.Token));
    }

    private static async Task CheckWeaponFirstEntryAsync(GoldLoopbackPeer peer, WorldHostSectorInitialization sector)
    {
        var session = peer.HostSession!;
        var creatures = session.Startup!.Objects.Creatures!;
        var firstActor = creatures.Prepared.Count;
        var available = session.References.Available;
        Assert.IsTrue(await sector.ContinueSectorEntryAsync(peer.Token), sector.SectorEntry?.Blocker);
        Assert.AreEqual(available - 8, session.References.Available);
        var mercenaries = creatures.Prepared.Skip(firstActor).ToArray();
        Assert.AreEqual(2, mercenaries.Length);
        foreach (var mercenary in mercenaries)
        {
            var actor = mercenary.Actor!;
            Assert.AreEqual(286u, actor.Base.ObjectType);
            Assert.IsTrue(actor.Node.Active);
            Assert.IsTrue(creatures.Terrain!.Membership.Get(2655).Contains(actor.Base.ObjectReference));
            var equipment = mercenary.Equipment.OrderBy(item => item.Physical.Base.ObjectReference).ToArray();
            CollectionAssert.AreEqual(new uint[] { 1729, 1211 }, equipment.Select(item => item.Physical.Base.ObjectType).ToArray());
            CollectionAssert.AreEqual(new uint[] { actor.Base.ObjectReference, equipment[1].Physical.Base.ObjectReference,
                equipment[0].Physical.Base.ObjectReference }, mercenary.Publications.Select(message =>
                    BinaryPrimitives.ReadUInt32LittleEndian(message.Payload)).ToArray());
        }
        var entry = sector.SectorEntry!;
        ushort[] opcodes = [0x18f, 0x16e, 0x1b7, 0x16f, 0x16e, 0x16e, 0x16f, 0x16e, 0x16e, 0x18f, 0x16e, 0x1b7];
        CollectionAssert.AreEqual(opcodes, entry.Publications.Select(message => message.Opcode).ToArray());
        var index = 0;
        while (index < opcodes.Length)
            foreach (var message in await peer.ReadClientBatchAsync())
            {
                if (index == opcodes.Length || !opcodes.Contains(message.Opcode) ||
                    (index == 0 && !message.Payload.SequenceEqual(entry.Publications[0].Payload))) continue;
                Assert.AreEqual(opcodes[index], message.Opcode);
                CollectionAssert.AreEqual(entry.Publications[index++].Payload, message.Payload);
            }
        Assert.IsTrue(entry.IsCompleted);
        Assert.AreEqual(opcodes.Length, entry.SentPublications);
    }

    private static async Task CheckUnarmedInitPublicationsAsync(GoldLoopbackPeer peer, int firstActor, int firstTrigger)
    {
        var startup = peer.HostSession!.Startup!;
        var creatures = startup.Objects.Creatures!;
        var actors = creatures.Prepared.Skip(firstActor).ToArray();
        Assert.AreEqual(5, actors.Length);
        var unarmed = actors[0];
        Assert.AreEqual(76u, unarmed.Actor!.Base.ObjectType);
        Assert.AreEqual(2655u, unarmed.Actor.Base.Sector);
        Assert.AreEqual(0, unarmed.Equipment.Count);
        Assert.AreEqual((ushort)0x16f, unarmed.Publications.Single().Opcode);
        Assert.IsTrue(creatures.Terrain!.Membership.Get(2655).Contains(unarmed.Actor.Base.ObjectReference));
        Assert.IsTrue(actors.Skip(1).All(actor => actor.Equipment.Single().Generated));

        var triggers = startup.Triggers.Publications.Skip(firstTrigger).ToArray();
        Assert.AreEqual(4, triggers.Length);
        var expected = unarmed.Publications.Concat(triggers.Take(2))
            .Concat(actors.Skip(1).Take(3).SelectMany(actor => actor.Publications))
            .Concat(triggers.Skip(2)).Concat(actors[4].Publications).ToArray();
        var received = new List<GoldMessage>();
        while (received.Count < expected.Length)
            foreach (var message in await peer.ReadClientBatchAsync())
                if (received.Count < expected.Length && message.Opcode is 0x1ae or 0x1ce or 0x16f or 0x16e &&
                    (received.Count != 0 || message.Opcode == 0x16f && message.Payload.SequenceEqual(expected[0].Payload)))
                    received.Add(message);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.AreEqual(expected[index].Opcode, received[index].Opcode);
            CollectionAssert.AreEqual(expected[index].Payload, received[index].Payload);
        }
    }

    private static async Task CheckSmallFirePlacementAsync(GoldLoopbackPeer peer, WorldHostSectorInitialization sector)
    {
        var session = peer.HostSession!;
        var creatures = session.Startup!.Objects.Creatures!;
        var fire = creatures.Effects!.Created.Single(effect => effect.SourceOffset == 0x2C0CE3);
        Assert.AreEqual(886u, fire.BaseState.ObjectType);
        Assert.AreEqual(0x90000004u, fire.BaseState.Flags);
        Assert.AreEqual(7u, fire.State.FxType);
        Assert.IsTrue(fire.Node.Active);
        Assert.AreEqual(25u, fire.Node.PeriodMilliseconds);
        var terrain = creatures.Terrain!;
        Assert.IsTrue(terrain.Membership.Get(fire.BaseState.Sector).Contains(fire.BaseState.ObjectReference));
        var tile = terrain.Tiles.GetTile(SacredWorldCoordinates.WorldToTile(fire.BaseState.X),
            SacredWorldCoordinates.WorldToTile(fire.BaseState.Y))!.Value;
        Assert.AreEqual(WldxTileBehavior.MovementBlockerB, tile.Properties.Behavior);
        Assert.AreEqual(fire.BaseState.ObjectReference, tile.WorldObjectChainHeadId);
        Assert.AreEqual(9f, GoldParticleSnapshot.FromPayload(fire.State.ParticleState.Span).Position.Z);
        Assert.AreEqual((ushort)0x16F, fire.Publication.Opcode);
        Assert.AreEqual(3903, fire.Publication.Payload.Length);
        Assert.AreEqual(16, sector.SectorEntry!.SentPublications);
        Assert.AreEqual(fire.Publication, sector.SectorEntry.Publications.Last());
        GoldMessage? received = null;
        while (received is null)
            received = (await peer.ReadClientBatchAsync()).FirstOrDefault(message => message.Opcode == 0x16F &&
                BinaryPrimitives.ReadUInt32LittleEndian(message.Payload) == fire.BaseState.ObjectReference);
        CollectionAssert.AreEqual(fire.Publication.Payload, received.Payload);
    }

    private static void CheckReloadedChests(WorldHostStartupState startup)
    {
        var terrain = startup.Objects.Creatures!.Terrain!;
        var ground = startup.Objects.Objects.Single(value => value.SourceOffset == 0x5DDE5);
        var elevated = startup.Objects.Objects.Single(value => value.BaseState is
            { ObjectType: 5202, Sector: 2656, X: 182436, Y: 138162, Surface: 1 });
        Assert.AreEqual(0x10200u, ground.BaseState.Flags);
        Assert.AreEqual(0x10201u, elevated.BaseState.Flags);
        Assert.AreEqual(812879u, elevated.StaticSurfaceReference);
        foreach (var chest in new[] { ground, elevated })
        {
            Assert.IsFalse(chest.Node.Active);
            Assert.IsFalse(terrain.Membership.Get(chest.BaseState.Sector).Contains(chest.BaseState.ObjectReference));
            var x = SacredWorldCoordinates.WorldToTile(chest.BaseState.X);
            var y = SacredWorldCoordinates.WorldToTile(chest.BaseState.Y);
            Assert.AreEqual(chest.BaseState.ObjectReference,
                terrain.Surfaces!.GetTile(x, y, chest.StaticSurfaceReference)!.Value.WorldObjectChainHeadId);
        }
    }

    private static void CheckEnteredDoorPlacement(WorldHostInitializationSession session,
        string evidenceName = "native-host-entered-doors")
    {
        using var evidence = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryFiles.Root,
            $"docs/game-server/evidence/{evidenceName}.json")));
        var startup = session.Startup!;
        var world = startup.Objects.Creatures!;
        var terrain = world.Terrain!;
        foreach (var row in evidence.RootElement.GetProperty("cases").EnumerateArray().DistinctBy(row => row.GetProperty("offset").GetInt32()))
        {
            var offset = row.GetProperty("offset").GetInt32();
            var door = startup.Objects.Objects.Single(value => value.SourceOffset == offset);
            var reference = door.BaseState.ObjectReference;
            var trigger = door.BaseState.TriggerReference;
            Assert.AreEqual(reference, startup.Triggers.Records[trigger].Referent);
            Assert.AreEqual(trigger, world.Resources.FindName("Trg" + door.Creation.TriggerReference)!.TriggerReference);
            Assert.AreEqual(reference, world.Resources.FindName("Trg" + door.Creation.TriggerReference)!.ResourceId);
            Assert.IsTrue(door.Node.Active);
            Assert.AreEqual(10_000u, door.Node.PeriodMilliseconds);
            Assert.IsFalse(terrain.Membership.Get(door.BaseState.Sector).Contains(reference));
            Assert.AreEqual(reference, terrain.Tiles.GetTile(SacredWorldCoordinates.WorldToTile(door.BaseState.X),
                SacredWorldCoordinates.WorldToTile(door.BaseState.Y))!.Value.WorldObjectChainHeadId);
            var publications = row.GetProperty("publications").EnumerateArray().ToArray();
            Assert.AreEqual(publications.Length, door.EnteredPublications.Count);
            for (var index = 0; index < publications.Length; index++)
            {
                var expected = Convert.FromHexString(publications[index].GetProperty("payload_hex").GetString()!);
                var message = door.EnteredPublications[index];
                Assert.AreEqual(publications[index].GetProperty("opcode").GetUInt16(), message.Opcode);
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(index == 0 ? 16 : 0), reference);
                if (message.Opcode == 0x16e)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(8 + GoldObjectStateLayout.ReferenceOffset), reference);
                    BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(8 + GoldObjectStateLayout.TriggerReferenceOffset), trigger);
                    expected[8 + GoldObjectStateLayout.Byte38Offset] = door.BaseState.Byte38;
                }
                CollectionAssert.AreEqual(expected, message.Payload, $"Door script offset 0x{offset:X}, packet 0x{message.Opcode:X}");
            }
        }
    }

    private static void CheckRaisedSmokePlacement(WorldHostInitializationSession session)
    {
        var startup = session.Startup!;
        var creatures = startup.Objects.Creatures!;
        var effects = creatures.Effects!;
        var smoke = effects.Created.Single(value => value.BaseState.Sector == 2582);
        var identity = smoke.BaseState;
        Assert.AreEqual((ushort)2582, identity.Sector);
        Assert.AreEqual(0x90000004u, identity.Flags);
        Assert.AreEqual(0x10000004u, smoke.State.BaseState.Flags);
        Assert.IsTrue(smoke.Node.Active);
        Assert.IsTrue(creatures.Terrain!.Membership.Get(2582).Contains(identity.ObjectReference));
        var tile = creatures.Terrain.Tiles.GetTile(SacredWorldCoordinates.WorldToTile(identity.X),
            SacredWorldCoordinates.WorldToTile(identity.Y))!.Value;
        Assert.AreEqual(WldxTileBehavior.MovementBlockerA, tile.Properties.Behavior);
        Assert.AreEqual(identity.ObjectReference, tile.WorldObjectChainHeadId);
        Assert.AreEqual(282f, GoldParticleSnapshot.FromPayload(smoke.State.ParticleState.Span).Position.Z);
        Assert.AreEqual((ushort)0x16f, smoke.Publication.Opcode);
        Assert.AreEqual(3903, smoke.Publication.Payload.Length);
    }

    private static void CheckEnteredTraderPlacement(WorldHostInitializationSession session)
    {
        var world = session.Startup!.Objects.Creatures!;
        foreach (var (offset, evidence, wire) in new[]
        {
            (0x2B5139, "native-host-entered-trader", HostEnteredTraderChecks.WireExample(RepositoryFiles.Root)),
            (0x2B4DAB, "native-host-entered-outdoor-trader", HostEnteredTraderChecks.OutdoorWireExample(RepositoryFiles.Root))
        })
        {
            using var proof = HostSectorInitializationChecks.Read(RepositoryFiles.Root, evidence);
            var native = proof.RootElement.GetProperty("cases")[0];
            var prepared = world.Prepared.Single(value => value.Blueprint.SourceOffset == offset);
            var actor = prepared.Actor!;
            var reference = actor.Base.ObjectReference;
            Assert.AreSame(actor, world.Factory.Actors[reference]);
            var nativeActor = HostSectorInitializationChecks.Bytes(native, "actor_hex");
            Assert.AreEqual(BinaryPrimitives.ReadUInt32LittleEndian(nativeActor.AsSpan(44)), actor.StaticSurfaceReference);
            Assert.AreEqual(nativeActor[8], actor.Node.Flags);
            Assert.IsTrue(actor.Node.Active);
            Assert.IsTrue(world.Terrain!.Membership.Get(actor.Base.Sector).Contains(reference));
            var x = SacredWorldCoordinates.WorldToTile(actor.Base.X);
            var y = SacredWorldCoordinates.WorldToTile(actor.Base.Y);
            Assert.AreEqual(reference, world.Terrain.Surfaces!.GetTile(x, y, actor.StaticSurfaceReference)!.Value.WorldObjectChainHeadId);
            Assert.AreEqual(actor.StaticSurfaceReference == 0, world.Terrain.Tiles.GetTile(x, y)!.Value.WorldObjectChainHeadId == reference);
            var expected = (GoldObjectEvent)GoldGameEventDecoder.Decode(new GoldMessage(0x16f, 1, 1, 0, wire));
            var actual = (GoldObjectEvent)GoldGameEventDecoder.Decode(prepared.Publications.Single());
            var expectedState = expected.CreatureState!;
            var actualState = actual.CreatureState!;
            Assert.AreEqual(expected.BaseState.ObjectType, actual.BaseState.ObjectType);
            Assert.AreEqual(expected.BaseState.Flags, actual.BaseState.Flags);
            Assert.AreEqual(expected.BaseState.TriggerReference, actual.BaseState.TriggerReference);
            Assert.AreEqual(expected.Position, actual.Position);
            Assert.AreEqual(expectedState.RelationClass, actualState.RelationClass);
            Assert.AreEqual(expectedState.BehaviorFlags, actualState.BehaviorFlags);
            Assert.AreEqual(expectedState.ServiceFlags, actualState.ServiceFlags);
            Assert.AreEqual(expectedState.DialogIndex, actualState.DialogIndex);
            Assert.AreEqual(expectedState.AnimationSpeedMultiplier, actualState.AnimationSpeedMultiplier);
            Assert.IsTrue(expectedState.Block2B9.SequenceEqual(actualState.Block2B9));
            Assert.IsTrue(expectedState.EquipmentReferences.SequenceEqual(actualState.EquipmentReferences));
            Assert.AreEqual(actor.Direction, actualState.PhysicalState.Vector70);
        }
    }

    private static async Task CheckMixedInitPublicationsAsync(GoldLoopbackPeer peer, int firstActor,
        int firstTriggerPublication, IReadOnlyList<GoldMessage> entered)
    {
        var session = peer.HostSession!;
        var startup = session.Startup!;
        var creatures = startup.Objects.Creatures!;
        var actors = creatures.Prepared.Skip(firstActor)
            .Where(value => value.Actor is { Base.Sector: 2582 } actor && (actor.Base.Flags & 0x90000000u) == 0).ToArray();
        CollectionAssert.AreEqual(new uint[] { 260, 259, 273 }, actors.Select(actor => actor.Actor!.Base.ObjectType).ToArray());
        foreach (var prepared in actors)
        {
            var actor = prepared.Actor!;
            Assert.IsTrue(actor.Node.Active);
            Assert.AreEqual(0u, actor.Base.Flags & 0x90000000u);
            Assert.IsTrue(creatures.Terrain!.Membership.Get(2582).Contains(actor.Base.ObjectReference));
            var tile = creatures.Terrain.Tiles.GetTile(SacredWorldCoordinates.WorldToTile(actor.Base.X),
                SacredWorldCoordinates.WorldToTile(actor.Base.Y));
            Assert.AreEqual(actor.Base.ObjectReference, tile!.Value.WorldObjectChainHeadId);
            Assert.IsTrue(prepared.Equipment.Single().Generated);
        }

        var triggers = startup.Triggers.Publications.Skip(firstTriggerPublication).ToArray();
        Assert.AreEqual(4, triggers.Length);
        var expected = triggers.Take(2).Concat(actors.SelectMany(actor => actor.Publications))
            .Concat(triggers.Skip(2)).Concat(entered).ToArray();
        var received = new List<GoldMessage>();
        while (received.Count < expected.Length)
            foreach (var message in await peer.ReadClientBatchAsync())
                if (received.Count < expected.Length && message.Opcode is 0x1ae or 0x1ce or 0x16f or 0x16e or 0x18f or 0x1b7 &&
                    (received.Count != 0 || message.Opcode == 0x1ae && message.Payload.SequenceEqual(expected[0].Payload)))
                    received.Add(message);
        CollectionAssert.AreEqual(new ushort[] { 0x1ae, 0x1ce, 0x16f, 0x16e, 0x16f, 0x16e, 0x16f, 0x16e, 0x1ae, 0x1ce,
                0x16f, 0x18f, 0x16e, 0x1b7, 0x16f, 0x18f, 0x16e, 0x1b7 },
            received.Select(message => message.Opcode).ToArray());
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.AreEqual((byte)1, received[index].Sender);
            Assert.AreEqual((byte)1, received[index].Origin);
            CollectionAssert.AreEqual(expected[index].Payload, received[index].Payload);
        }
        CheckTrigger(0, "770", new(3431, 2518, 0));
        CheckTrigger(8, "771", new(3426, 2554, 0));

        void CheckTrigger(int index, string suffix, GoldTriggerPatchCell cell)
        {
            var creation = GoldWorldTriggerCodec.Decode(received[index]);
            var patch = GoldTriggerPatchCodec.Decode(received[index + 1]);
            var name = SacredScriptTriggerOpcodes.NamePrefix + suffix;
            Assert.AreEqual(name, creation.Name);
            Assert.AreEqual(startup.Triggers.Find(name), creation.Reference);
            Assert.AreEqual(creation.Reference, patch.TriggerReference);
            Assert.AreEqual(1, patch.ActiveCount);
            Assert.AreEqual(cell, patch.Cells[0]);
            Assert.AreEqual(creation.Reference, startup.Triggers.Patches[cell.Key]);
            Assert.AreEqual(4, (int)creatures.Terrain!.Tiles.GetTile(cell.X, cell.Y)!.Value.PathFlags & 4);
        }

    }

    private sealed class ItemCatalog(IReadOnlyDictionary<uint, ItemsPakEntry> items) : IGameplayResourceCatalog
    {
        public ItemsPakEntry? GetItem(uint typeId) => items.GetValueOrDefault(typeId);
    }

    private static GoldMessage Words(ushort opcode, uint[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var index = 0; index < values.Length; index++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * 4), values[index]);
        return new(opcode, 0, 0, 1, bytes);
    }
}
