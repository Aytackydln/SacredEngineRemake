using System.Buffers.Binary;
using System.Numerics;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.GameplayHost.Runtime;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

public sealed partial class WorldScriptObjectWorld
{
    internal void RetireEnteredDoors(ushort sector)
    {
        var world = Creatures!;
        for (var index = _objects.Count - 1; index >= 0; index--)
        {
            var door = _objects[index];
            if (door.BaseState.Sector != sector || !Sacred.GameplayHost.Networking.WorldSectorDeparture.IsTransient(door.BaseState)) continue;
            world.Terrain!.UnlinkEnteredObject(door.BaseState, door.StaticSurfaceReference, door.NextOnTile);
            world.Terrain.RemoveEnteredDoor(door);
            world.Factory.Activation.DeactivateInitial(door.Node);
            if (_triggers is WorldScriptTriggerRegistry registry)
                registry.DetachObject(door.BaseState.TriggerReference, door.BaseState.ObjectReference);
            _objects.RemoveAt(index);
        }
    }
    internal bool TryCreateParticipantDoor(WorldScriptExecutionContext context, SacredScriptCommand command, Action publishPrefix)
    {
        if (!TryGetEnteredDoor(command, out var door, out var descriptor)) return false;
        var sector = context.CurrentSector ?? throw new InvalidOperationException("Entered Door requires its executing sector.");
        _ = PrepareEnteredDoor(context, sector, door, descriptor);
        publishPrefix();
        CreateEnteredDoor(context, command, sector, door, descriptor);
        return true;
    }

    private bool TryGetEnteredDoor(SacredScriptCommand command,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SacredScriptCreateObject? door, out ItemsPakEntry descriptor)
    {
        descriptor = default;
        if (!SacredScriptCreateObjectReader.TryReadLiteralPlacement(command, out door) || door.TypeId == 0) return false;
        descriptor = _templates.GetItem(door.TypeId);
        if (descriptor.ModelDesc.Category != SacredItemCategory.Door) return false;
        var operands = SacredScriptOperandReader.Read(command);
        if (operands.Count != 5 || !WorldScriptNameComparer.Instance.Equals(door.Name, "NON_UNIQUE") ||
            door.TriggerReference is not { Length: > 0 } || door.TilePosition is not { X: >= 0, Y: >= 0, Z: 0 } ||
            door.WorldPosition is not { X: >= 0, Y: >= 0, Z: 0 } || descriptor.ModelDesc.RequiresGraphicObjectRegistration)
            throw new NotSupportedException("Entered Door requires its compared unnamed linked ground placement.");
        return true;
    }

    private (GoldObjectPosition Position, uint Trigger, Vector3 Direction) PrepareEnteredDoor(WorldScriptExecutionContext context,
        WorldScriptSectorEnvironment sector, SacredScriptCreateObject door, ItemsPakEntry descriptor)
    {
        var tilePosition = door.TilePosition!.Value;
        var position = new GoldObjectPosition(SacredWorldCoordinates.TileCenterToWorldStartup(tilePosition.X),
            SacredWorldCoordinates.TileCenterToWorldStartup(tilePosition.Y), 0, sector.Sector);
        if (!context.Multiplayer || context.HasActiveHero != true || context.ObjectActionFlags != 0 ||
            context.CurrentSectorRuntimeFlags is not { } flags || (flags & GoldSectorEntryRuntime.EnteredFlag) == 0 ||
            Creatures?.Terrain is not { } terrain ||
            (_triggers is WorldScriptTriggerRegistry && !terrain.Tiles.IsLoaded(sector.Sector)) ||
            _sectors.GetSector(tilePosition.X, tilePosition.Y) != sector.Sector)
            throw new NotSupportedException("Entered Door requires its active multiplayer callback on the loaded sector.");
        // Gold's CreateObj door supplies surface zero directly to 0x5FBA40.
        if (terrain.GetEnteredDoorTile(context, tilePosition.X, tilePosition.Y) is not { } tile)
            throw new NotSupportedException("Entered Door requires its actual loaded tile.");
        if (tile.WorldObjectChainHeadId != 0 ||
            (tile.Properties.Behavior != WldxTileBehavior.IndoorExit && !WorldCreatureLoadedPlacement.SupportsTile(tile, position, 0)))
            throw new NotSupportedException($"Entered Door requires its compared unoccupied ground tile. Behavior {tile.Properties.Behavior}, head {tile.WorldObjectChainHeadId}.");

        var name = SacredScriptTriggerOpcodes.NamePrefix + door.TriggerReference;
        if (_triggers.Find(name) is not { } trigger || !_triggers.Records.TryGetValue(trigger, out var state) ||
            state.Flags != 0x81 || state.State != 0)
            throw new NotSupportedException($"Entered Door requires its closed trigger '{name}'.");
        _ = GoldScriptResourceCodec.Create(_owner, _owner, name, trigger);
        _ = _references.PeekAvailable(1);
        return (position, trigger, SacredStartupHeading.ToDirection(descriptor.ModelDesc.Angle3D));
    }

    private void CreateEnteredDoor(WorldScriptExecutionContext context, SacredScriptCommand command,
        WorldScriptSectorEnvironment sector, SacredScriptCreateObject door, ItemsPakEntry descriptor)
    {
        var (position, trigger, direction) = PrepareEnteredDoor(context, sector, door, descriptor);
        var pivot = door.WorldPosition!.Value;
        var tile = door.TilePosition!.Value;
        var name = SacredScriptTriggerOpcodes.NamePrefix + door.TriggerReference;
        if (!_references.TryAllocate(out var reference)) throw new InvalidDataException("Entered Door needs its actual object grant.");
        _allocationCounter.BeginAllocation();
        // The tile centre owns the logical cell. Gold writes the exact world operand in +CC.
        var basis = new GoldObjectBaseState(reference, door.TypeId, 0x90000000u | GoldPhysicalStateLayout.VectorCCFlag,
            sector.Sector, position.X, position.Y, 0, 0, trigger, _allocationCounter.Value, _owner, 0);
        var bytes = new byte[GoldPhysicalStateLayout.Size];
        basis.ToPayload().CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(GoldPhysicalStateLayout.MarkerOffset), GoldPhysicalStateLayout.Marker);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(GoldPhysicalStateLayout.QuestNumberOffset), -1);
        WriteVector(bytes.AsSpan(GoldPhysicalStateLayout.Vector70Offset), direction);
        WriteVector(bytes.AsSpan(GoldPhysicalStateLayout.SelectedVectorOffset), new(pivot.X, pivot.Y, 0));
        var link = GoldScriptResourceCodec.Create(_owner, _owner, name, reference);
        var created = new WorldScriptCreatedObject(command.FileOffset, door, basis, [])
        {
            Node = new() { Flags = 2, PeriodMilliseconds = 10_000 },
            EnteredPublications = [GoldScriptGroupCodec.CreateInsert(_owner, 0xffff0000u | sector.Sector, reference),
                GoldObjectStateCodec.Create(0x16e, _owner, bytes), link]
        };
        var world = Creatures!;
        world.Factory.Activation.ActivateInitial(created.Node, world.SchedulerClock);
        world.Terrain!.Tiles.SetHead(tile.X, tile.Y, reference);
        world.Terrain.RegisterEnteredDoor(created);
        if (_triggers is WorldScriptTriggerRegistry startupTriggers)
        {
            startupTriggers.AttachObject(door.TriggerReference!, reference);
            world.Resources.RegisterTrigger(name, trigger);
            _ = world.Resources.Apply(GoldScriptResourceCodec.Decode(link));
        }
        _objects.Add(created);
    }

    private static void WriteVector(Span<byte> bytes, Vector3 vector)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes, vector.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[4..], vector.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[8..], vector.Z);
    }
}
