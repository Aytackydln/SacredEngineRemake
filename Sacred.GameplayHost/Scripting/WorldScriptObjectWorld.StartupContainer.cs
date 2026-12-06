using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

public sealed partial class WorldScriptObjectWorld
{
    private void CreateStartupContainer(WorldScriptExecutionContext context, SacredScriptCommand command,
        SacredScriptCreateObject creation, ItemsPakEntry item, WorldScriptTriggerRegistry startupTriggers)
    {
        if (creation.WorldPosition is not null || creation.HeightOffset is not null || creation.Name is not null)
            throw new InvalidDataException("CreateObj requires native world-offset, height or named-object association semantics.");
        var instance = _templates.GetInstance(creation.TypeId);
        var position = creation.TilePosition!.Value;
        if (position.X < 0 || position.Y < 0)
            throw new InvalidDataException("Negative CreateObj coordinates require native placement fallback.");
        var sector = checked((ushort)_sectors.GetSector(position.X, position.Y));
        var nativePosition = new GoldObjectPosition(ToNative(position.X), ToNative(position.Y),
            unchecked((byte)Math.Max(0, position.Z)), sector);
        var terrain = Creatures?.Terrain;
        WorldCreatureLoadedPlacementPlan? loadedPlacement = null;
        if (terrain?.Tiles.IsLoaded(sector) == true)
            loadedPlacement = terrain.PrepareContainerPlacement(context, nativePosition);
        var callbackNames = WorldScriptObjectCallbacks.PrepareUseAndTake(creation);
        if (_hasActiveHero) _ = _references.PeekAvailable(1);
        var values = _hasActiveHero
            ? (Creatures ?? throw new InvalidDataException("CreateObj needs its shared creature/hero services.")).PrepareObjectValues(creation.TypeId, instance)
            : instance;
        if (!_references.TryAllocate(out var reference))
            throw new InvalidDataException("CreateObj needs a 0x153 object-reference reservation.");
        _allocationCounter.BeginAllocation();
        // Actual unpublished multiplayer 5FB530 sets 0x10000. The base writer
        // clears it on export; retained runtime state must not drop it early.
        var flags = 2u | (context.Multiplayer ? 0x10000u : 0);
        if (((ushort)item.ModelDesc.GraphicFlags & 0x0100) != 0) flags |= 0x800;
        if (callbackNames.Count != 0) flags |= 1;
        var trigger = string.IsNullOrEmpty(creation.TriggerReference) ? 0 : startupTriggers.AttachObject(creation.TriggerReference, reference);
        var animate = trigger != 0 && startupTriggers.PrepareContainerAnimation(trigger);
        if (animate) flags |= 0x2000000;
        var state = new GoldObjectBaseState(reference, creation.TypeId, flags,
            sector, nativePosition.X, nativePosition.Y, checked((byte)nativePosition.Surface),
            BitConverter.SingleToUInt32Bits(creation.FacingDegrees is > 0 ? creation.FacingDegrees.Value : item.ModelDesc.Angle3D),
            trigger, _allocationCounter.Value, _owner, 0);
        var created = new WorldScriptCreatedObject(command.FileOffset, creation, state, instance)
            { CurrentValues = values, PendingAnimationEvent = animate ? (ushort)0xAB : null };
        _objects.Add(created);
        if (Creatures is { } creatures)
        {
            creatures.Factory.Activation.ActivateInitial(created.Node, creatures.SchedulerClock);
            if (loadedPlacement is { } plan)
            {
                WorldScriptContainerPlacement.PlaceOnFloor(created, plan);
                terrain!.RegisterCreatedContainer(created);
            }
            else creatures.Factory.Activation.DeactivateInitial(created.Node);
        }
        // Actual caller 48750C clears unplaced state and marks the script object
        // after positioned/deferred factory completion; no model is loaded here.
        created.BaseState = created.BaseState with { Flags = (created.BaseState.Flags & ~2u) | 0x200u,
            Word34 = string.IsNullOrEmpty(creation.TriggerReference) ? created.BaseState.TriggerReference : trigger };
        foreach (var name in callbackNames)
            AppendCallback(context, GoldObjectScriptCallback.Create(reference, name));
    }

    // Gold uses x87 extended intermediates before truncation, rather than a rounded float product.
    private static int ToNative(int tile) => checked((int)((tile + 0.5d) * SacredSectorCoordinates.WorldUnitsPerTile));
}
