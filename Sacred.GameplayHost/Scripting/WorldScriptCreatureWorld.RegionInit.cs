using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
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

    internal int PreflightLiveRegionCreature(WorldScriptExecutionContext context, SacredScriptCommand command, int priorReferences,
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
        var trader = blueprint.Template.Class != SacredCreatureClass.Hero && creation.ConstructionFlags == 4 &&
            _assets.Services is not null && creation.Group == 0 && creation.Flag2B7Mask08Input > 0 && creation.Aggression == -1;
        var groupedHorse = horse && creation.ConstructionFlags == 0 && creation.Group > 0 && creation.Flag2B7Mask08Input == -1;
        var namedHorse = horse && creation.ConstructionFlags == 0 && creation.Group == 0 &&
            creation.Aggression == 0 && creation.Flag2B7Mask08Input == -1 && creation.Name is not null;
        var questGiver = blueprint.Template.Class != SacredCreatureClass.Hero && creation.ConstructionFlags == 0 &&
            creation.Group == 0 && (creation.Aggression == 0 || creation.Aggression == -1 && blueprint.Template.Class == SacredCreatureClass.Npc) &&
            creation.Flag2B7Mask08Input != 0 && creation.DialogSelection is not null;
        var armed = blueprint.Equipment.Count is 1 or 2 && blueprint.Equipment[0].ModelDesc.Category == SacredItemCategory.Weapon &&
            (blueprint.Equipment.Count == 1 || blueprint.Equipment[1].ModelDesc.Category == SacredItemCategory.Shield);
        var dialogEquipment = questGiver && (blueprint.Equipment.Count == 1 && armed ||
            blueprint.Equipment.Count == 2 && blueprint.Equipment[0].ModelDesc.Category == SacredItemCategory.Shield &&
            blueprint.Equipment[1].ModelDesc.Category == SacredItemCategory.Weapon);
        var groupedMercenary = blueprint.Template.Class == SacredCreatureClass.Mercenary && creation.ConstructionFlags == 0 &&
            creation.Group > 0 && creation.Aggression == 0 && creation.Behavior == 0x4000 && creation.Flag2B7Mask08Input == -1 &&
            creation.Name is null && armed && (creation.DialogSelection is not null ? creation.LevelInput == 0 :
                creation.LevelInput == WorldCreatureScriptLevel.SpecialHealthRequestLevel && blueprint.Equipment.Count == 2);
        var passive = (horse ? namedHorse || groupedHorse && creation.Aggression == -1 && creation.Name is null : trader || questGiver) &&
            creation.Behavior == 0 && creation.LevelInput == 0 && (blueprint.Equipment.Count == 0 || dialogEquipment);
        var hostile = blueprint.Template.Class is SacredCreatureClass.Human or SacredCreatureClass.Animal && creation.ConstructionFlags == 0 &&
            creation.Group > 0 && creation.Aggression == 1 && creation.Behavior == 1 && creation.Flag2B7Mask08Input == -1 &&
            creation.LevelInput is 0 or WorldCreatureScriptLevel.SpecialHealthRequestLevel &&
            (blueprint.Template.Class == SacredCreatureClass.Animal ? blueprint.Equipment.Count == 0 :
                blueprint.Equipment.Count == 1 && blueprint.Equipment[0].ModelDesc.Category == SacredItemCategory.Weapon);
        var ungroupedHostile = blueprint.Template.Class is SacredCreatureClass.Monster or SacredCreatureClass.Goblin && creation.ConstructionFlags == 0 &&
            creation.Group == 0 && creation.Name is null && creation.Aggression == 1 && creation.Behavior == 1 && creation.Flag2B7Mask08Input == -1 &&
            creation.LevelInput == WorldCreatureScriptLevel.SpecialHealthRequestLevel && (blueprint.Equipment.Count == 0 || blueprint.Equipment.Count == 1 && armed);
        if (!(passive || groupedMercenary || hostile || ungroupedHostile) || creation.AssignedLevelInput != 0 || creation.PackedSpell != 0 ||
            !questGiver && !groupedMercenary && creation.DialogSelection is not null ||
            !questGiver && !hostile && !namedHorse && creation.CallbackName is not null ||
            creation.SeeCallbackName is not null)
            throw new NotSupportedException($"Region CreateNPC needs its remaining creature, equipment or callback profile " +
                $"(class {blueprint.Template.Class}, construction 0x{creation.ConstructionFlags:X}, group {creation.Group}, " +
                $"behavior 0x{creation.Behavior:X}, aggression {creation.Aggression}, regional {creation.Flag2B7Mask08Input}, " +
                $"level {creation.LevelInput}, assigned {creation.AssignedLevelInput}, equipment {blueprint.Equipment.Count}, " +
                $"dialog {creation.DialogSelection?.Name}, name {creation.Name}).");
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
        foreach (var item in blueprint.Equipment) RequireEquipment(blueprint, item);
        var requiredReferences = checked(priorReferences + 1 + blueprint.Equipment.Count);
        _ = _references.PeekAvailable(requiredReferences);
        if (resource is not (0 or uint.MaxValue) && creation.Name is { } name && createdNames?.Add(name) == false)
            throw new NotSupportedException("Region CreateNPC repeats a resource in the same callback and needs its native actor reuse branch.");
        return requiredReferences;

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
