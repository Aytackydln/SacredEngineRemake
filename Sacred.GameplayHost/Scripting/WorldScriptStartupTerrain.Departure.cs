using System.Buffers.Binary;
using Sacred.Core.World;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

public sealed partial class WorldScriptStartupTerrain
{
    internal void RemoveEnteredDoor(WorldScriptCreatedObject value) =>
        _groundObjects.Remove(value.BaseState.ObjectReference);

    internal void UnlinkEnteredObject(GoldObjectBaseState basis, uint floor, uint next)
    {
        if (!Tiles.IsLoaded(basis.Sector)) return;
        var x = SacredWorldCoordinates.WorldToTile(basis.X);
        var y = SacredWorldCoordinates.WorldToTile(basis.Y);
        var cell = floor == 0 ? Tiles.GetCell(x, y) : Surfaces?.IndoorCell(x, y, floor);
        if (cell is not { } target) return;
        var link = target.Bytes.AsSpan(target.Offset + WldxTileRecord.WorldObjectChainHeadOffset);
        var head = BinaryPrimitives.ReadUInt32LittleEndian(link);
        if (head == basis.ObjectReference)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(link, next == head ? 0u : next);
            return;
        }
        var visited = new HashSet<uint>();
        for (var reference = head; reference != 0 && visited.Add(reference);)
        {
            if (_world.Factory.Actors.TryGetValue(reference, out var actor))
            {
                if (actor.NextOnTile == basis.ObjectReference)
                {
                    _world.Factory.Update(actor with { NextOnTile = next });
                    return;
                }
                reference = actor.NextOnTile;
            }
            else if (_groundObjects.TryGetValue(reference, out var obj))
            {
                if (obj.NextOnTile == basis.ObjectReference) { obj.NextOnTile = next; return; }
                reference = obj.NextOnTile;
            }
            else if (_world.EquipmentFactory.Items.TryGetValue(reference, out var item))
            {
                if (item.NextOnTile == basis.ObjectReference) { item.NextOnTile = next; return; }
                reference = item.NextOnTile;
            }
            else if (_world.Effects is not { } effects || !effects.TryUnlinkSuccessor(reference, basis.ObjectReference, next, out reference))
                return;
        }
    }
}
