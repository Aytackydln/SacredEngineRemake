using Sacred.Core.Executable.Layouts;
using Sacred.GameplayHost.Runtime;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>Gold's initial publication of placed, closed script containers.</summary>
internal static class WorldHostSectorContainers
{
    internal static IEnumerable<(uint Reference, IEnumerable<GoldMessage> Messages)> PrepareStartup(WorldHostStartupState startup)
    {
        foreach (var container in startup.Objects.Objects)
        {
            var basis = container.BaseState;
            // Gold 0x428760 identifies this fixed storage family. The startup
            // capture publishes its direct-placement objects before sector interest.
            if (basis.ObjectType != (uint)SacredExecutableItemType.TYPE_OBJECT_CHEST_STATIC) continue;
            if ((basis.Flags & ~0x10000u) != 0x200 || basis.Surface != 0 || basis.Sector == 0 ||
                container.PendingAnimationEvent is not null || Math.Max(Math.Abs((long)basis.X), Math.Abs((long)basis.Y)) < 1000 ||
                !startup.Triggers.Records.TryGetValue(basis.TriggerReference, out var trigger) || trigger.Referent != basis.ObjectReference ||
                trigger.Flags != 0x81 || trigger.State != 0 || trigger.Parameter != 0)
                throw new NotSupportedException("Startup storage chest requires its compared closed ground state and generated trigger.");
            var snapshot = CreateSnapshot(basis, 0x200, container);
            yield return (basis.ObjectReference, [GoldObjectStateCodec.Create(0x16e, basis.Owner, snapshot.ToPayload())]);
        }
    }

    public static List<GoldMessage> Prepare(WorldHostStartupState startup, WorldScriptStartupTerrain terrain, uint sector) =>
        Prepare(startup, terrain, sector, null);

    internal static List<GoldMessage> Prepare(WorldHostStartupState startup, WorldScriptStartupTerrain terrain,
        uint sector, IReadOnlySet<uint>? alreadyPublished)
    {
        var containers = terrain.PlacedContainers(sector).ToArray();
        if (containers.Length == 0) return [];
        var messages = new List<GoldMessage>();
        var callbacks = startup.Execution.ObjectCallbacks.Records.ToLookup(row => row.ObjectReference);
        foreach (var container in containers)
        {
            var basis = container.BaseState;
            if (alreadyPublished?.Contains(basis.ObjectReference) == true) continue;
            var trigger = basis.TriggerReference;
            if ((basis.Flags & ~0x10000u) != 0x201 || container.PendingAnimationEvent is not null ||
                !startup.Triggers.Records.TryGetValue(trigger, out var link) || link.Referent != basis.ObjectReference ||
                link.Flags != 0x81 || link.State != 0 || link.Parameter != 0)
                continue;
            // The native unloaded bone query leaves scratch bytes. Reset3DPosition
            // rejects that cache for these placements and uses the logical position.
            if (Math.Max(Math.Abs((long)basis.X), Math.Abs((long)basis.Y)) < 1000 ||
                (basis.Surface != 0 && container.StaticSurfaceReference == 0))
                continue;
            var snapshot = CreateSnapshot(basis, 0x90000001, container);
            foreach (var callback in callbacks[basis.ObjectReference])
                messages.Add(GoldDeathScriptCodec.Create(basis.Owner, GoldDeathScriptRegistration.FromPayload(callback.ToPayload())));
            messages.Add(GoldObjectStateCodec.Create(0x16e, basis.Owner, snapshot.ToPayload()));
            messages.Add(GoldObjectTriggerCodec.Create(basis.Owner, basis.ObjectReference, trigger));
        }
        return messages;
    }

    private static GoldContainerState CreateSnapshot(GoldObjectBaseState basis, uint flags,
        WorldScriptCreatedObject container)
    {
        var direction = SacredStartupHeading.ToDirection(basis.FacingDegrees);
        var state = basis with { Flags = flags, Word28 = 0 };
        var physical = GoldPhysicalConstructionWriter.Write(state, new(direction.X, direction.Y, direction.Z));
        var item = GoldItemState.Create(physical, [], container.CurrentValues.Span, 0);
        var snapshot = GoldContainerState.Create(item, []);
        return snapshot;
    }
}
