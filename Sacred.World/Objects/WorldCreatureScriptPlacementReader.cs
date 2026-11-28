using System.Numerics;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.Core.World.Stairs;

namespace Sacred.World.Objects;

internal static class WorldCreatureScriptPlacementReader
{
    internal static WorldObjectScriptPlacement? Read(SacredScriptCommand command, uint prefix,
        IReadOnlyDictionary<ushort, ItemsPakEntry> items,
        IReadOnlyDictionary<string, SacredDefPosPosition> positions)
    {
        IReadOnlyList<SacredScriptOperand> operands;
        try { operands = SacredScriptOperandReader.Read(command); }
        catch (InvalidDataException) { return null; }
        // CreateNPC reads type operands until it gets a nonzero creature type.
        // Subsequent type operands name equipment rather than another creature.
        var types = operands.Where(operand => operand.Kind == SacredScriptArgumentKind.TypeId)
            .SkipWhile(operand => operand.Integer == 0).ToArray();
        var type = types.FirstOrDefault().Integer;
        if (type is not (> 0 and <= ushort.MaxValue) || !items.TryGetValue((ushort)type.Value, out var item) ||
            !item.ModelDesc.IsCreature || string.IsNullOrWhiteSpace(item.ModelName))
            return null;
        var tileIndex = -1;
        var worldIndex = -1;
        for (var index = 0; index < operands.Count; index++)
        {
            var kind = operands[index].Kind;
            if (kind is SacredScriptArgumentKind.TilePosition or SacredScriptArgumentKind.TriggerFirstCorner or
                SacredScriptArgumentKind.TriggerLastCorner or SacredScriptArgumentKind.TriggerPatchPosition)
                tileIndex = index;
            else if (kind == SacredScriptArgumentKind.WorldPosition)
                worldIndex = index;
        }
        var world = worldIndex > tileIndex ? operands[worldIndex].Position : null;
        SacredScriptPosition? tile = null;
        if (tileIndex >= 0)
        {
            var operand = operands[tileIndex];
            tile = operand.Position;
            if (tile is null && operand.Text is { } name && positions.TryGetValue(name, out var named) &&
                (named.Radius <= 0 || world.HasValue))
                tile = new(named.X, named.Y, named.SurfaceLevel);
            if (tile is null) return null;
        }
        if (tile is null && world is null) return null;
        var surface = Math.Max(0, tile?.Z ?? 0);
        if (surface > byte.MaxValue || (world ?? tile) is not { X: >= 0, Y: >= 0 } target) return null;
        // World-position operands retain the floor from the most recent tile operand.
        var nativeX = world.HasValue ? target.X : SacredWorldCoordinates.TileCenterToWorldStartup(target.X);
        var nativeY = world.HasValue ? target.Y : SacredWorldCoordinates.TileCenterToWorldStartup(target.Y);
        var x = SacredWorldCoordinates.WorldToTile(nativeX);
        var y = SacredWorldCoordinates.WorldToTile(nativeY);
        var facing = operands.LastOrDefault(operand => operand.Kind == SacredScriptArgumentKind.Facing).Integer;
        return new(prefix + (uint)command.FileOffset, (uint)type.Value, x, y, surface)
        {
            PreciseWorldPosition = new Vector2(nativeX, nativeY) / SacredSectorCoordinates.WorldUnitsPerTile,
            FacingDegrees = facing is { } degrees ? checked((ushort)degrees) : null,
            EquipmentTypes = types.Skip(1).Where(operand => operand.Integer is > 0)
                .Select(operand => (uint)operand.Integer!.Value).ToArray()
        };
    }
}
