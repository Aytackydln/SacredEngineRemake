using System.Numerics;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.Core.World.Stairs;

namespace Sacred.World.Objects;

/// <summary>Projects the literal placement effects of an executed quest callback.</summary>
public static class WorldQuestPlacementReader
{
    // Same authored-object reference space as the static script index. These objects
    // come from executed function commands, outside the indexed top-level sources.
    private const uint QuestFunctionPrefix = 0x7C000000;

    public static WorldObjectScriptPlacement Read(SacredScriptCommand command, Func<uint, ItemsPakEntry?> getItem,
        IReadOnlyDictionary<string, SacredDefPosPosition> positions)
    {
        if (command.Opcode == SacredScriptCreateCreature.Opcode)
        {
            var items = SacredScriptOperandReader.Read(command)
                .Where(o => o.Kind == SacredScriptArgumentKind.TypeId && o.Integer is > 0 and <= ushort.MaxValue)
                .Select(o => (ushort)o.Integer!.Value).Distinct().Select(id => getItem(id))
                .OfType<ItemsPakEntry>().ToDictionary(item => item.ItemIndex);
            return WorldCreatureScriptPlacementReader.Read(command, QuestFunctionPrefix, items, positions)
                ?? throw new NotSupportedException("Quest creature placement requires an original model and fixed position.");
        }

        if (!SacredScriptCreateObjectReader.TryReadLiteralPlacement(command, out var creation) ||
            getItem(creation.TypeId) is not { } item || !item.ModelDesc.GraphicType.HasFlag(SacredItemGraphicType.Model) ||
            string.IsNullOrWhiteSpace(item.ModelName) || item.ModelDesc.Category == SacredItemCategory.Door ||
            creation.HeightOffset is not (null or 0) || creation.TriggerReference is not null ||
            creation.TakeScript is not null || creation.SecondaryName is not null)
            throw new NotSupportedException("Quest object placement requires a literal, fixed model without unresolved trigger or pickup effects.");

        var tile = creation.TilePosition;
        if (tile is null && creation.SymbolicTilePosition is { } name &&
            positions.TryGetValue(name, out var named) && named.Radius <= 0)
            tile = new(named.X, named.Y, named.SurfaceLevel);
        Vector2? precise = null;
        if (creation.WorldPosition is { } world)
        {
            tile = new(SacredWorldCoordinates.WorldToTile(world.X), SacredWorldCoordinates.WorldToTile(world.Y), tile?.Z ?? 0);
            precise = new Vector2(world.X, world.Y) / SacredSectorCoordinates.WorldUnitsPerTile;
        }
        if (tile is not { X: >= 0, Y: >= 0, Z: >= 0 and <= byte.MaxValue } position)
            throw new NotSupportedException("Quest object placement requires a fixed tile and surface.");

        return new(QuestFunctionPrefix + (uint)command.FileOffset, creation.TypeId, position.X, position.Y, position.Z)
        {
            FacingDegrees = creation.FacingDegrees, PreciseWorldPosition = precise,
            ScriptName = creation.Name, UseCallback = creation.UseScript
        };
    }
}
