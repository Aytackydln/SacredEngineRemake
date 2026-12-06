using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Creature;
using Sacred.Core.World.Stairs;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

public sealed partial class WorldScriptCreatureWorld
{
    internal uint? GetLiveRegionMovementTriggerSector(SacredScriptPosition first, SacredScriptPosition last)
    {
        var sector = _grid.GetSector(first.X, first.Y);
        return _grid.HasSector(sector) && _grid.GetSector(last.X, last.Y) == sector ? sector : null;
    }

    internal (int References, string? AttributeTarget) PreflightLiveRegionCreature(WorldScriptExecutionContext context, SacredScriptCommand command, int priorReferences,
        WorldScriptDefinitions definitions, ISet<string>? createdNames = null)
    {
        if (_activeHero is not { } hero || !context.Multiplayer || _runtime.Owned || _runtime.Difficulty != 1 ||
            Terrain is null || _runtime.EnteredPlayerCount?.Invoke() is null)
            throw new NotSupportedException("Region CreateNPC requires the live host and current player count.");
        hero.RequireCurrent();
        var randomized = false;
        var blueprint = WorldScriptCreatureBlueprint.Read(context, command, _assets.Objects, _assets.Creatures, Position);
        var creation = blueprint.Creation;
        var horse = blueprint.Template.Class == SacredCreatureClass.Horse;
        var supportsBaseAttributeChange = WorldScriptLiveRegionCreatureProfile.Require(blueprint, _assets.Services is not null);
        var resource = WorldScriptCreatureResourceNames.Resolve(creation.Name, Resources, ResourceText);
        if (creation.CallbackName is { Length: > 0 } callback)
            _ = GoldObjectScriptCallback.Create(GoldReferenceCodec.FirstObjectReference, callback);
        if (resource is not (0 or uint.MaxValue) && FindObject(resource, context) is not null)
            throw new NotSupportedException("Region CreateNPC requires the native existing-actor placement branch.");
        var position = WorldScriptCreaturePlacement.Resolve(creation, _grid, _assets.Results.StartupPrecision);
        if (position is not { Surface: 0 } target || !_assets.Sectors.TryGetSector(target.Sector, out _))
            throw new NotSupportedException("Region CreateNPC needs its compared outdoor placement.");
        if (!randomized && Terrain.Tiles.IsLoaded(target.Sector)) _ = Terrain.PreparePlacement(context, target);
        if (creation.LevelInput == 0) _ = WorldCreatureAutomaticScriptLevel.ReadLiveRegion(_runtime, _assets, checked((ushort)target.Sector), horse);
        foreach (var item in blueprint.Equipment) _authoredEquipment.RequireSupported(blueprint, item);
        var requiredReferences = checked(priorReferences + 1 + blueprint.Equipment.Count);
        _ = _references.PeekAvailable(requiredReferences);
        if (resource is not (0 or uint.MaxValue) && creation.Name is { } name && createdNames?.Add(name) == false)
            throw new NotSupportedException("Region CreateNPC repeats a resource in the same callback and needs its native actor reuse branch.");
        return (requiredReferences, supportsBaseAttributeChange ? creation.Name : null);

        SacredScriptPosition Position(string name)
        {
            var definition = definitions.Find(WorldDefinitionKind.Position, name) ?? throw new InvalidDataException($"Unresolved position '{name}'.");
            var radius = definition.Parameter(2);
            if (radius <= 0) return definitions.ResolvePosition(name);
            var x = definition.Parameter(0); var y = definition.Parameter(1);
            var sector = _grid.GetSector(x, y);
            if (definition.Parameter(3) > 0 || !_grid.HasSector(sector) ||
                _grid.GetSector(checked(x - radius), checked(y - radius)) != sector ||
                _grid.GetSector(checked(x + radius), checked(y + radius)) != sector)
                throw new NotSupportedException($"Region position '{name}' requires sampling across surfaces or sectors.");
            randomized = true;
            return new(x, y, 0);
        }
    }
}
