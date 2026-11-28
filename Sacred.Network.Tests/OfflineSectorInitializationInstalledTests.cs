using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sacred.Assets.Executable;
using Sacred.Assets.Paks.Items;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost;
using Sacred.GameplayHost.Runtime;
using Sacred.GameplayHost.World;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World;
using Sacred.World.Geometry;
using Sacred.World.Networking;

namespace Sacred.Network.Tests;

[TestClass, TestCategory("Installed")]
public sealed class OfflineSectorInitializationInstalledTests
{
    [TestMethod]
    public async Task NativeDoorTriggerNameOpensTheAuthoredMultiplayerFootprint()
    {
        var installation = Environment.GetEnvironmentVariable("SACRED_GAME_DIRECTORY") ?? @"E:\SteamLibrary\steamapps\common\Sacred Gold";
        if (!File.Exists(Path.Combine(installation, "Sacred.exe"))) Assert.Inconclusive("Installed Gold data required.");
        using var archive = SacredGameplayWorldFactory.Load(installation);
        var coordinate = new SectorCoord(52, 39);
        var sector = await archive.TryLoadSector(coordinate);
        Assert.IsNotNull(sector);
        var approach = new Vector2(3380.6f, 2511.5f);
        var inside = new Vector2(3377.5f, 2511.5f);
        using var streamer = new WorldStreamer(archive, SectorLoadMode.Four, approach);
        var replica = new GoldWorldReplica();
        replica.Apply(GoldWorldTriggerCodec.Decode(GoldWorldTriggerCodec.Create(1, 0, 1, 0, "TrgUnused")));
        replica.Apply(GoldWorldTriggerCodec.Decode(GoldWorldTriggerCodec.Create(1, 1, 1, 0, "Trg756")));
        var doors = new SacredNetworkDoorStates(replica, archive.ObjectScript.InitialDoors);
        var world = new VisibleWorld(coordinate, [sector], 0);
        var collision = new WorldCollisionResolver(streamer, () => null, doors.States) { VisibleWorldProvider = () => world };
        Assert.IsFalse(collision.CanMoveDirectly(approach, inside));

        replica.Apply(GoldWorldTriggerCodec.Decode(new GoldMessage(GoldWorldTriggerCodec.SetOpcode, 1, 1, 0, [1, 0, 0, 0, 1, 0, 0, 0])));
        doors.Update();
        Assert.IsTrue(collision.CanMoveDirectly(approach, inside));
        Assert.IsTrue(collision.CanMoveDirectly(inside, approach));

        replica.Apply(GoldWorldTriggerCodec.Decode(new GoldMessage(GoldWorldTriggerCodec.ClearOpcode, 1, 1, 0, [1, 0, 0, 0, 1, 0, 0, 0])));
        doors.Update();
        Assert.IsFalse(collision.CanMoveDirectly(approach, inside));
    }

    [TestMethod]
    public async Task OpeningDoorSharedByStartupAndSectorScriptsClearsItsMovementBlocker()
    {
        var installation = Environment.GetEnvironmentVariable("SACRED_GAME_DIRECTORY") ?? @"E:\SteamLibrary\steamapps\common\Sacred Gold";
        if (!File.Exists(Path.Combine(installation, "Sacred.exe"))) Assert.Inconclusive("Installed Gold data required.");

        using var archive = SacredGameplayWorldFactory.Load(installation);
        var items = ItemsPakArchive.Load(Path.Combine(installation, "pak", "Items.pak"));
        using var world = SacredOfflineObjectWorld.Create(new ItemCatalog(items.ToDictionary(item => item.ItemIndex)), archive);
        var approach = new Vector2(2785.43f, 1742.5f);
        var destination = new Vector2(2785.43f, 1745.5f);
        var coordinate = new SectorCoord(43, 27);
        var sector = await archive.TryLoadSector(coordinate);
        Assert.IsNotNull(sector);
        var visible = new VisibleWorld(coordinate, [sector], 0);
        world.Update(visible, null);
        using var streamer = new WorldStreamer(archive, SectorLoadMode.Four, approach);
        var collision = new WorldCollisionResolver(streamer, () => null, world.DoorStates) { VisibleWorldProvider = () => visible };
        var door = world.Objects.Values.Single(obj => obj.Definition.ModelDesc.Category == SacredItemCategory.Door &&
            Vector2.Distance(new Vector2(obj.Position.X, obj.Position.Y), new Vector2(2785.43f, 1743.7f)) < .1f);
        Assert.IsFalse(door.IsActivated);
        Assert.IsFalse(collision.CanMoveDirectly(approach, destination));

        Assert.IsTrue(world.RequestInteraction(door.Reference, new(approach, 0, true, true, true)));
        Assert.IsTrue(world.Objects[door.Reference].IsActivated);
        Assert.IsTrue(collision.CanMoveDirectly(approach, destination), "Opening the visible gate must clear its shared trigger footprint.");
        var pathfinder = new WorldClickPathFinder(collision);
        Assert.IsTrue(pathfinder.TryFindRoute(approach, destination, 1, out var route));
        Assert.AreEqual(1, route.Count);

        Assert.IsTrue(world.RequestInteraction(door.Reference, new(destination, 0, true, true, true)));
        Assert.IsFalse(collision.CanMoveDirectly(approach, destination));
    }

    [TestMethod]
    public async Task AuthoredMerchantsAndQuestGiversUseOriginalOverheadArtwork()
    {
        var installation = Environment.GetEnvironmentVariable("SACRED_GAME_DIRECTORY") ?? @"E:\SteamLibrary\steamapps\common\Sacred Gold";
        if (!File.Exists(Path.Combine(installation, "Sacred.exe"))) Assert.Inconclusive("Installed Gold data required.");

        using var archive = SacredGameplayWorldFactory.Load(installation);
        var sector = await archive.TryLoadSector(new(52, 39));
        Assert.IsNotNull(sector);
        var placements = archive.GetAuthoredObjectPresentations(sector).ToArray();
        var artwork = SacredNpcIconDefinitions.Load(installation);

        var trader = placements.Single(placement => placement.TypeId == 692 && placement.TileWorldX == 3374 &&
            placement.TileWorldY == 2541).ScriptNpcOverheads!.Hosted;
        Assert.AreEqual(0x2000u, trader.State.ServiceFlags);
        AssertArtwork(trader, 0x21, "npc_dialog_trader.tga");

        var questGiver = placements.Single(placement => placement.StaticId == 0x800006BC).ScriptNpcOverheads!;
        Assert.AreEqual(964u, questGiver.Offline.State.DialogIndex);
        Assert.AreEqual(1u, questGiver.Hosted.State.DialogIndex);
        AssertArtwork(questGiver.Offline, 1, "NPC_DIALOG_02.TGA");
        AssertArtwork(questGiver.Hosted, 0, "NPC_DIALOG_01.TGA");

        var otherQuest = placements.Single(placement => placement.StaticId == 0x80076013).ScriptNpcOverheads!;
        AssertArtwork(otherQuest.Hosted, 10, "NPC_DIALOG_01.TGA", 0xFF3F3F3F);
        Assert.IsTrue(placements.Any(placement => placement.ScriptEquipmentTypes is not null && placement.ScriptNpcOverheads is null));

        void AssertArtwork(SacredAuthoredNpcOverhead overhead, uint selector, string texture, uint color = 0xFFFFFF00)
        {
            Assert.AreEqual(selector, overhead.State.Select(false, false, false, artwork.SimulationIcons, _ => overhead.DialogIcon));
            Assert.IsTrue(string.Equals(texture, artwork.Texture(selector), StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(color, artwork.ColorArgb(selector));
        }
    }

    [TestMethod]
    public async Task StreamedSectorsExposeAuthoredNpcEquipmentAndLocalDoorState()
    {
        var installation = Environment.GetEnvironmentVariable("SACRED_GAME_DIRECTORY") ?? @"E:\SteamLibrary\steamapps\common\Sacred Gold";
        if (!File.Exists(Path.Combine(installation, "Sacred.exe"))) Assert.Inconclusive("Installed Gold data required.");

        using var archive = SacredGameplayWorldFactory.Load(installation);
        var items = ItemsPakArchive.Load(Path.Combine(installation, "pak", "Items.pak"));
        using var world = SacredOfflineObjectWorld.Create(new ItemCatalog(items.ToDictionary(item => item.ItemIndex)), archive);
        var center = new SectorCoord(52, 39);
        var sectors = new List<Sector>();
        for (var y = center.Y - 1; y <= center.Y + 1; y++)
            for (var x = center.X - 1; x <= center.X + 1; x++)
                if (await archive.TryLoadSector(new(x, y)) is { } sector) sectors.Add(sector);

        var visible = new VisibleWorld(center, sectors, 0);
        world.Update(visible, null);
        var npc = world.Objects.Values.First(obj => obj.Definition.ModelDesc.IsCreature && obj.Placement.ScriptEquipmentTypes is { Count: > 0 });
        Assert.IsTrue(sectors.SelectMany(archive.GetAuthoredObjectPresentations).Contains(npc.Placement));
        Assert.IsTrue(npc.IsPresentationOnly);
        Assert.AreEqual(WorldElevationSampler.HeightAt(sectors, new(npc.Position.X, npc.Position.Y)), npc.Position.Z);
        var inReach = new GameplayInteractionContext(Vector2.Zero, 0, true, true, true);
        Assert.IsFalse(world.RequestInteraction(npc.Reference, inReach));

        // Separate CreateNPC instances of the same resource can share a tile.
        var owner = sectors.Single(sector => sector.Coord == new SectorCoord(npc.Placement.TileWorldX / Sector.TileCount,
            npc.Placement.TileWorldY / Sector.TileCount));
        var explicitFacing = npc.Placement with { StaticId = uint.MaxValue - 16, ScriptFacingDegrees = 35 };
        var defaultFacing = explicitFacing with { StaticId = explicitFacing.StaticId - 1, ScriptFacingDegrees = null };
        owner.WorldObjects.Add(explicitFacing);
        owner.WorldObjects.Add(defaultFacing);
        world.Update(VisibleWorld.Empty, null);
        world.Update(visible, null);
        Assert.IsTrue(world.Objects.ContainsKey(npc.Reference));
        Assert.AreEqual(npc.Placement.TypeId, world.Objects[explicitFacing.StaticId].Definition.ItemIndex);
        Assert.AreEqual(Rotation(35), world.Objects[explicitFacing.StaticId].RotationRadians, 0.000001f);
        var expectedDefault = Rotation(new SacredRandomSequence(defaultFacing.StaticId).Next() % 361);
        Assert.AreEqual(expectedDefault, world.Objects[defaultFacing.StaticId].RotationRadians, 0.000001f);

        var door = world.Objects.Values.First(obj => obj.CanInteract && obj.Placement.DoorTriggerId is { } trigger && !world.DoorStates.IsLocked(trigger));
        var triggerId = door.Placement.DoorTriggerId!.Value;
        var authoredDoor = archive.ObjectScript.InitialDoors.First(definition => definition.Id == triggerId);
        Assert.AreEqual(authoredDoor.InitiallyOpen, door.IsActivated);
        Assert.IsTrue(world.RequestInteraction(door.Reference, inReach));
        world.Update(VisibleWorld.Empty, null);
        world.Update(visible, null);
        Assert.AreEqual(!authoredDoor.InitiallyOpen, world.Objects[door.Reference].IsActivated);
        Assert.AreEqual(expectedDefault, world.Objects[defaultFacing.StaticId].RotationRadians, 0.000001f);

        static float Rotation(int facing)
        {
            var direction = SacredStartupHeading.ToDirection(facing);
            return CreatureModelPose.RotationRadians(new(direction.X, direction.Y));
        }
    }

    private sealed class ItemCatalog(IReadOnlyDictionary<ushort, ItemsPakEntry> items) : IGameplayResourceCatalog
    {
        public ItemsPakEntry? GetItem(uint typeId) =>
            typeId <= ushort.MaxValue && items.TryGetValue((ushort)typeId, out var item) ? item : null;
    }
}
