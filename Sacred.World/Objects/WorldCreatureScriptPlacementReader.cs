using System.Numerics;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.Core.World.Stairs;

namespace Sacred.World.Objects;

internal static class WorldCreatureScriptPlacementReader
{
    internal static WorldObjectScriptPlacement? Read(SacredScriptCommand command, uint prefix,
        IReadOnlyDictionary<ushort, ItemsPakEntry> items,
        IReadOnlyDictionary<string, SacredDefPosPosition> positions)
    {
        var unresolved = false;
        var randomized = false;
        SacredScriptCreateCreature creation;
        try { creation = SacredScriptCreatureCreationReader.Read(command, ResolveNamed, _ => 0); }
        catch (InvalidDataException) { return null; }
        if (unresolved || randomized && creation.WorldPosition is null ||
            creation.TypeId is 0 or > ushort.MaxValue || !items.TryGetValue((ushort)creation.TypeId, out var item) ||
            !item.ModelDesc.IsCreature || string.IsNullOrWhiteSpace(item.ModelName) || creation.PlacementInput.Z > byte.MaxValue ||
            SacredScriptCreatureCoordinates.Resolve(creation, SacredX87Precision.Single) is not { X: >= 0, Y: >= 0 } target)
            return null;
        return new(prefix + (uint)command.FileOffset, creation.TypeId, SacredWorldCoordinates.WorldToTile(target.X),
            SacredWorldCoordinates.WorldToTile(target.Y), target.Z)
        {
            PreciseWorldPosition = new Vector2(target.X, target.Y) / SacredSectorCoordinates.WorldUnitsPerTile,
            FacingDegrees = creation.FacingDegrees,
            CreatureLevel = PositiveLevel(creation.LevelInput),
            CreatureAssignedLevel = PositiveLevel(creation.AssignedLevelInput),
            CreatureAggression = creation.Aggression,
            CreatureBehavior = creation.Behavior,
            ScriptName = creation.Name,
            DeathCallback = creation.CallbackName,
            EquipmentTypes = creation.EquipmentTypes.Where(type => type is > 0 and <= int.MaxValue).ToArray()
        };

        SacredScriptPosition ResolveNamed(string name)
        {
            if (!positions.TryGetValue(name, out var position))
            {
                unresolved = true;
                return new(-1, 0, -1);
            }
            randomized |= position.Radius > 0;
            return new(position.X, position.Y, position.SurfaceLevel);
        }
    }

    private static ushort? PositiveLevel(int value) => value is > 0 and <= ushort.MaxValue ? (ushort)value : null;
}
