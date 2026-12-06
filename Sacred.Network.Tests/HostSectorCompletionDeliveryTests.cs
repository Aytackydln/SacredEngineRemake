using System.Buffers.Binary;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sacred.GameplayHost.Networking;
using Sacred.Network.Gameplay;

namespace Sacred.Network.Tests;

[TestClass]
public sealed class HostSectorCompletionDeliveryTests
{
    [TestMethod]
    public void RetainsCompletionUntilTheGraphicalReplyAndTilePassArrive()
    {
        var host = CreateWorld();
        var scene = CreateWorld();
        var reply = CreateReply(12);
        host.Apply(reply);
        var tiles = CompleteNext(host);
        var scripts = CompleteNext(host);
        var delivery = new WorldHostSectorCompletionDelivery();
        delivery.Enqueue(tiles);
        delivery.Enqueue(scripts);

        delivery.Apply(scene, _ => throw new AssertFailedException("Patches require the graphical reply."));
        Assert.AreEqual(0, scene.SectorWork.Work.Count);

        scene.Apply(reply);
        GoldSectorWork? waiting = null;
        delivery.Apply(scene, executing =>
        {
            waiting = executing;
            return false;
        });
        Assert.IsNotNull(waiting);
        Assert.AreEqual(tiles.Id, waiting.Id);
        Assert.AreSame(waiting, scene.SectorWork.Work[tiles.Id]);
        Assert.AreEqual(GoldSectorWorkState.Queued, scene.SectorWork.Work[scripts.Id].State);

        var patchCalls = 0;
        delivery.Apply(scene, executing =>
        {
            Assert.AreSame(waiting, executing);
            patchCalls++;
            return true;
        });
        Assert.AreEqual(1, patchCalls, "The Enter callback already applied its patches on the host.");
        Assert.IsTrue(scene.SectorWork.IsComplete);
        Assert.IsTrue(scene.SectorWork.IsSectorComplete(11));
        Assert.IsTrue(scene.SectorWork.IsSectorComplete(12));
        delivery.Apply(scene, _ => throw new AssertFailedException("Completed work must not be delivered again."));
    }

    [TestMethod]
    public void RejectsADifferentReplyWithTheSameLocalInstructionId()
    {
        var host = CreateWorld();
        host.Apply(CreateReply(12));
        var completed = CompleteNext(host);
        var scene = CreateWorld();
        scene.Apply(CreateReply(12, firstSector: 12));
        var delivery = new WorldHostSectorCompletionDelivery();
        delivery.Enqueue(completed);

        Assert.ThrowsException<InvalidOperationException>(() => delivery.Apply(scene, _ => true));
        Assert.AreEqual(GoldSectorWorkState.Queued, scene.SectorWork.Work[completed.Id].State);
    }

    [TestMethod]
    public void RejectsLaterCompletionWithoutStartingEarlierGraphicalWork()
    {
        var host = CreateWorld();
        var scene = CreateWorld();
        var reply = CreateReply(12);
        host.Apply(reply);
        scene.Apply(reply);
        var earlier = CompleteNext(host);
        var later = CompleteNext(host);
        var queue = scene.SectorWork;
        var first = queue.Work[earlier.Id];
        var second = queue.Work[later.Id];
        var delivery = new WorldHostSectorCompletionDelivery();
        delivery.Enqueue(later);

        Assert.ThrowsException<InvalidOperationException>(() =>
            delivery.Apply(scene, _ => throw new AssertFailedException("Out-of-order completion cannot apply tiles.")));
        Assert.AreSame(first, queue.Work[first.Id]);
        Assert.AreSame(second, queue.Work[second.Id]);

        delivery.Clear();
        delivery.Enqueue(earlier);
        delivery.Enqueue(later);
        delivery.Apply(scene, _ => true);
        Assert.IsTrue(queue.IsComplete);
    }

    private static GoldWorldReplica CreateWorld()
    {
        var world = new GoldWorldReplica();
        world.BeginSectorInterest(GoldSectorInterestRequest.Create(12, 0, [11, 12, 0, 0, 0, 0, 0, 0, 0], new ushort[9], 0));
        return world;
    }

    private static GoldGameEvent CreateReply(ushort secondSector, ushort firstSector = 11)
    {
        var bytes = new byte[GoldSectorEntryLayout.Size];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(GoldSectorEntryLayout.SectorsOffset), firstSector);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(GoldSectorEntryLayout.SectorsOffset + sizeof(ushort)), secondSector);
        bytes[GoldSectorEntryLayout.ScriptModesOffset + 1] = 1;
        bytes[GoldSectorEntryLayout.InitializeFlagsOffset + 1] = 1;
        return GoldGameEventDecoder.Decode(new(GoldSectorEntryLayout.Opcode, 0, 0, 1, bytes));
    }

    private static GoldSectorWork CompleteNext(GoldWorldReplica world)
    {
        var queue = world.SectorWork;
        var executing = queue.BeginNext();
        Assert.IsNotNull(executing);
        Assert.IsTrue(queue.Complete(executing));
        return queue.Work[executing.Id];
    }
}
