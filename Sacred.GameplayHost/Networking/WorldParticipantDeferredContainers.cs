using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Runtime;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.GameplayHost.Networking;

/// <summary>Closed-container path of Gold's 0x4946D0 restore loop.</summary>
internal sealed class WorldParticipantDeferredContainers(WorldCreatureConstructionAssets assets, GoldObjectReferencePool references,
    GoldWorldReplica replicas, SacredNetworkWorldBinding world, WorldParticipantPublications publications, WorldAmbientCreatureFactory factory)
{
    internal sealed record Placement(SacredScriptSectorRestoreRecord Row, uint Trigger, int X, int Y, byte Surface,
        GoldPhysicalVector Direction, byte[] Values);

    internal IReadOnlyList<Placement>? Prepare(WorldParticipantSectorPopulation request)
    {
        if (request.RestoredObjects.Count == 0) return [];
        if (!world.Sectors.TryGetValue(request.Sector, out var sector)) return null;
        var occupied = replicas.Objects.Values.Where(value => value.BaseState.Sector == request.Sector &&
                (value.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0)
            .Select(value => (value.BaseState.ObjectType, SacredWorldCoordinates.WorldToTile(value.BaseState.X),
                SacredWorldCoordinates.WorldToTile(value.BaseState.Y), (int)value.BaseState.Surface)).ToHashSet();
        var templates = assets.ObjectTemplates.Value;
        var result = new List<Placement>();
        foreach (var bytes in request.RestoredObjects)
        {
            var row = SacredScriptSectorRestoreRecord.FromPayload(bytes);
            if (row.Sector != request.Sector || row.X < 0 || row.Y < 0 || row.Surface is < 0 or > byte.MaxValue ||
                row.X / Sector.TileCount != sector.Coord.X || row.Y / Sector.TileCount != sector.Coord.Y)
                throw new InvalidDataException("Deferred container position is outside its confirmed sector.");
            // 0x45FD70 checks the outdoor chain, then the applicable indoor floor.
            var floor = Math.Max(row.Surface, 1);
            if (occupied.Contains((row.ObjectType, row.X, row.Y, 0))) continue;
            if (!world.TryInspectIndoorTile(row.X, row.Y, (ushort)floor, out var indoor, out var hasIndoorParent)) return null;
            if (indoor.HasValue && occupied.Contains((row.ObjectType, row.X, row.Y, floor))) continue;
            var surface = checked((byte)row.Surface);
            var ground = sector.Pathing[row.X % Sector.TileCount, row.Y % Sector.TileCount].Properties.Behavior;
            if (surface == 0 && WorldScriptElevatedObjectSectorReload.PromotesToFirstFloor(ground, indoor.HasValue))
                surface = 1;
            var behavior = surface == 0 ? ground : indoor;
            var supported = surface > 0 ? WorldScriptElevatedObjectSectorReload.SupportsFloor(behavior) :
                behavior is WldxTileBehavior.None or WldxTileBehavior.MovementBlockerB ||
                behavior == WldxTileBehavior.MovementBlockerA && !hasIndoorParent;
            if (!supported)
                throw new NotSupportedException($"Deferred container {row.TriggerName} at {row.X},{row.Y},{row.Surface} has tile behavior {behavior?.ToString() ?? "unresolved"}.");
            var item = templates.GetItem(row.ObjectType);
            var name = replicas.ScriptResources.FindName(row.TriggerName);
            if (item.ModelDesc.Category != SacredItemCategory.Container ||
                !row.Callback.StartsWith(SacredScriptObjectCallbackLayout.TakePrefix, StringComparison.Ordinal) ||
                name is not { TriggerReference: > 0 and < uint.MaxValue } ||
                !replicas.WorldTriggers.Records.TryGetValue(name.TriggerReference, out var trigger) ||
                trigger.Flags != 0x81 || trigger.State != 0 || trigger.Parameter != 0)
                throw new NotSupportedException("Deferred container requires its authored Take callback and closed trigger.");
            _ = GoldObjectScriptCallback.Create(GoldReferenceCodec.FirstObjectReference, row.Callback);
            var x = SacredWorldCoordinates.TileCenterToWorldStartup(row.X);
            var y = SacredWorldCoordinates.TileCenterToWorldStartup(row.Y);
            if (Math.Max(Math.Abs((long)x), Math.Abs((long)y)) < 1000)
                throw new NotSupportedException("Deferred container needs the original near-origin model cache.");
            var heading = SacredStartupHeading.ToDirection(row.Facing > 0 ? row.Facing : item.ModelDesc.Angle3D);
            result.Add(new(row, name.TriggerReference, x, y, surface, new(heading.X, heading.Y, heading.Z), templates.GetInstance(row.ObjectType)));
            occupied.Add((row.ObjectType, row.X, row.Y, surface));
        }
        return result;
    }

    internal void Publish(IReadOnlyList<Placement> placements)
    {
        var owner = replicas.LocalPlayerSlot;
        foreach (var placement in placements)
        {
            if (!references.TryAllocate(out var reference)) throw new InvalidDataException("Deferred container needs its granted object ID.");
            var row = placement.Row;
            var basis = new GoldObjectBaseState(reference, row.ObjectType, 0x90000001, (ushort)row.Sector,
                placement.X, placement.Y, placement.Surface, 0, placement.Trigger, factory.NextAllocationCounter(), owner, 0);
            var physical = GoldPhysicalConstructionWriter.Write(basis, placement.Direction);
            var item = GoldItemState.Create(physical, [], placement.Values, 0);
            var snapshot = GoldContainerState.Create(item, []);
            var callback = GoldObjectScriptCallback.Create(reference, row.Callback);
            publications.Send(GoldScriptResourceCodec.Create(owner, owner, row.TriggerName, reference), applyLocally: true);
            publications.Send(GoldDeathScriptCodec.Create(owner, GoldDeathScriptRegistration.FromPayload(callback.ToPayload())), applyLocally: true);
            publications.Send(GoldObjectStateCodec.Create(0x16e, owner, snapshot.ToPayload()), applyLocally: true);
            publications.Send(GoldObjectTriggerCodec.Create(owner, reference, placement.Trigger));
        }
    }
}
