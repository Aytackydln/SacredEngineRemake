using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Authored CreateNPC profiles compared on the live-region path.</summary>
internal static class WorldScriptLiveRegionCreatureProfile
{
    /// <returns>Whether a following SetCV can use the compared equipped-actor calculation.</returns>
    public static bool Require(WorldScriptCreatureBlueprint blueprint, bool hasServices)
    {
        var creation = blueprint.Creation;
        var horse = blueprint.Template.Class == SacredCreatureClass.Horse;
        var trader = blueprint.Template.Class != SacredCreatureClass.Hero && creation.ConstructionFlags == 4 &&
                     hasServices && creation.Group == 0 && creation.Flag2B7Mask08Input > 0 && creation.Aggression == -1;
        var groupedHorse = horse && creation.ConstructionFlags == 0 && creation.Group > 0 && creation.Flag2B7Mask08Input == -1;
        var namedHorse = horse && creation.ConstructionFlags == 0 && creation.Group == 0 &&
                         creation.Aggression == 0 && creation.Flag2B7Mask08Input == -1 && creation.Name is not null;
        var questGiver = blueprint.Template.Class != SacredCreatureClass.Hero && creation.ConstructionFlags == 0 &&
                         creation.Group == 0 && (creation.Aggression == 0 || creation.Aggression == -1 && blueprint.Template.Class == SacredCreatureClass.Npc) &&
                         creation.Flag2B7Mask08Input != 0 && creation.DialogSelection is not null;
        var armed = blueprint.Equipment.Count is 1 or 2 && blueprint.Equipment[0].ModelDesc.Category == SacredItemCategory.Weapon &&
                    (blueprint.Equipment.Count == 1 || blueprint.Equipment[1].ModelDesc.Category == SacredItemCategory.Shield);
        var dialogEquipment = questGiver && HasSupportedDialogEquipment(blueprint, armed);
        var groupedMercenary = blueprint.Template.Class == SacredCreatureClass.Mercenary && creation.ConstructionFlags == 0 &&
                               creation.Group > 0 && creation.Aggression == 0 && creation.Behavior == 0x4000 && creation.Flag2B7Mask08Input == -1 &&
                               creation.Name is null && armed && (creation.DialogSelection is not null ? creation.LevelInput == 0 :
                                   creation.LevelInput == WorldCreatureScriptLevel.SpecialHealthRequestLevel && blueprint.Equipment.Count == 2);
        var passive = (horse ? namedHorse || groupedHorse && creation.Aggression == -1 && creation.Name is null : trader || questGiver) &&
                      creation.Behavior == 0 && creation.LevelInput == 0 && (blueprint.Equipment.Count == 0 || dialogEquipment);
        var namedMercenary = IsNamedRegionMercenary(blueprint);
        var scout = namedMercenary && creation.Flag2B7Mask08Input > 0 && creation.Behavior is 0 or 0x2000 && creation.LevelInput == 0 &&
                    creation.DialogSelection is null && creation.CallbackName is null && blueprint.Equipment.Count == 1 && armed;
        var dualWeapon = namedMercenary && creation.Flag2B7Mask08Input == -1 && creation.Behavior == 0x4000 &&
                         creation.LevelInput == WorldCreatureScriptLevel.SpecialHealthRequestLevel &&
                         creation.DialogSelection is null && creation.CallbackName is null &&
                         blueprint.Equipment.Count == 2 && blueprint.Equipment[0].ModelDesc.Category == SacredItemCategory.Weapon &&
                         blueprint.Equipment[0].ItemIndex == blueprint.Equipment[1].ItemIndex;
        var hostile = blueprint.Template.Class is SacredCreatureClass.Human or SacredCreatureClass.Animal && creation.ConstructionFlags == 0 &&
                      creation.Group > 0 && creation.Aggression == 1 && creation.Behavior == 1 && creation.Flag2B7Mask08Input == -1 &&
                      creation.LevelInput is 0 or WorldCreatureScriptLevel.SpecialHealthRequestLevel &&
                      (blueprint.Template.Class == SacredCreatureClass.Animal ? blueprint.Equipment.Count == 0 :
                          blueprint.Equipment.Count == 1 && blueprint.Equipment[0].ModelDesc.Category == SacredItemCategory.Weapon);
        var ungroupedHostile = blueprint.Template.Class is SacredCreatureClass.Monster or SacredCreatureClass.Goblin && creation.ConstructionFlags == 0 &&
                               creation.Group == 0 && creation.Name is null && creation.Aggression == 1 && creation.Behavior == 1 && creation.Flag2B7Mask08Input == -1 &&
                               creation.LevelInput == WorldCreatureScriptLevel.SpecialHealthRequestLevel && (blueprint.Equipment.Count == 0 || blueprint.Equipment.Count == 1 && armed);
        var namedGuard = blueprint.Template.Class == SacredCreatureClass.Human && creation.ConstructionFlags == 0 &&
                         creation.Group == 0 && creation.Aggression == 0 && creation.Behavior == 0x4000 &&
                         creation.Flag2B7Mask08Input == -1 && creation.LevelInput == WorldCreatureScriptLevel.SpecialHealthRequestLevel &&
                         creation.Name?.StartsWith("res:", StringComparison.OrdinalIgnoreCase) == true &&
                         creation.CallbackName is { Length: > 0 } && blueprint.Equipment.Count == 1 && armed;
        if (!(passive || scout || dualWeapon || groupedMercenary || hostile || ungroupedHostile || namedGuard) ||
            creation.AssignedLevelInput != 0 || creation.PackedSpell != 0 ||
            !questGiver && !groupedMercenary && creation.DialogSelection is not null ||
            !questGiver && !hostile && !namedHorse && !namedGuard && creation.CallbackName is not null ||
            creation.SeeCallbackName is not null)
            throw new NotSupportedException($"Region CreateNPC needs its remaining creature, equipment or callback profile " +
                                            $"(class {blueprint.Template.Class}, construction 0x{creation.ConstructionFlags:X}, group {creation.Group}, " +
                                            $"behavior 0x{creation.Behavior:X}, aggression {creation.Aggression}, regional {creation.Flag2B7Mask08Input}, " +
                                            $"level {creation.LevelInput}, assigned {creation.AssignedLevelInput}, equipment {blueprint.Equipment.Count}, " +
                                            $"dialog {creation.DialogSelection?.Name}, name {creation.Name}).");
        return namedGuard;
    }

    private static bool HasSupportedDialogEquipment(WorldScriptCreatureBlueprint blueprint, bool weaponFirst)
    {
        var equipment = blueprint.Equipment;
        if (equipment.Count == 1) return weaponFirst;
        if (equipment.Count != 2) return false;
        if (equipment[0].ModelDesc.Category == SacredItemCategory.Shield &&
            equipment[1].ModelDesc.Category == SacredItemCategory.Weapon)
            return true;

        return weaponFirst && IsNamedRegionMercenary(blueprint) && blueprint.Creation.Flag2B7Mask08Input > 0 &&
            blueprint.Creation.CallbackName is { Length: > 0 };
    }

    private static bool IsNamedRegionMercenary(WorldScriptCreatureBlueprint blueprint)
    {
        var creation = blueprint.Creation;
        return blueprint.Template.Class == SacredCreatureClass.Mercenary &&
            creation.ConstructionFlags == 0 && creation.Group == 0 && creation.Aggression == 0 &&
            creation.Name?.StartsWith("res:", StringComparison.OrdinalIgnoreCase) == true;
    }
}
