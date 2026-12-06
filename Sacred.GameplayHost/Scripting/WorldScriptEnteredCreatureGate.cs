using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.GameRes;
using Sacred.Core.Pak.Creature;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Read-only checks for the native pre-placement return and supported construction profiles.</summary>
internal static class WorldScriptEnteredCreatureGate
{
    public static bool CanSkip(WorldScriptExecutionContext context, SacredScriptCommand command,
        uint connectionSetting, GoldScriptResourceReplica resources, GameResStore? text)
    {
        var creation = SacredScriptCreatureCreationReader.Read(command,
            _ => throw new NotSupportedException("Entry preflight requires literal position inputs."), context.Variables.Find);
        var name = WorldScriptCreatureResourceNames.Resolve(creation.Name, resources, text);
        return SacredScriptCreatureEntryPolicy.SkipMultiplayerEntry(creation, true, name, connectionSetting);
    }

    public static WorldScriptEnteredCreatureProfile RequireProfile(SacredScriptCreateCreature creation,
        SacredCreatureClass creatureClass, int equipmentCount, GoldScriptResourceReplica resources, GameResStore? text)
    {
        var profile = SelectProfile(creation, creatureClass, equipmentCount);
        if (profile is { } supported &&
            creation.Flag2B7Mask08Input == -1 && creation.Group == 0 &&
            creation.AssignedLevelInput == 0 && creation.LevelInput == 0 && creation.PackedSpell == 0 &&
            creation.DialogSelection is null && creation.CallbackName is null && creation.SeeCallbackName is null &&
            creatureClass is not (SacredCreatureClass.Hero or SacredCreatureClass.Horse) &&
            WorldScriptCreatureResourceNames.Resolve(creation.Name, resources, text) == GoldScriptResourceLayout.UnnamedResource)
            return supported;

        throw new NotSupportedException("Entered NPC requires its compared unnamed ambient, mercenary or service construction profile.");
    }

    private static WorldScriptEnteredCreatureProfile? SelectProfile(SacredScriptCreateCreature creation,
        SacredCreatureClass creatureClass, int equipmentCount)
    {
        if (creation.HasExplicitBehavior)
        {
            if (creation.Aggression != -1) return null;
            return (creation.ConstructionFlags, creation.Behavior) switch
            {
                (4, 0) => WorldScriptEnteredCreatureProfile.Trader,
                (16, 0) when IsOutdoorService() => WorldScriptEnteredCreatureProfile.Smith,
                (8, 0) when IsOutdoorService() => WorldScriptEnteredCreatureProfile.ComboMaster,
                (0, 0x4000) when equipmentCount == 0 && creatureClass == SacredCreatureClass.Mercenary &&
                                   creation.WorldPosition is not null => WorldScriptEnteredCreatureProfile.UnarmedMercenary,
                (0, 0x4000) => WorldScriptEnteredCreatureProfile.Mercenary,
                _ => null
            };
        }

        if (equipmentCount != 0 || creation.ConstructionFlags != 0 || creation.Aggression > 0) return null;
        // The three authored 0x80 animals retain their native relation and ambient ownership on outdoor tiles.
        return (creatureClass, creation.Behavior) switch
        {
            (SacredCreatureClass.Animal, 0x80) when creation.WorldPosition is not null && creation.Aggression == 0 =>
                WorldScriptEnteredCreatureProfile.OutdoorAmbient,
            (SacredCreatureClass.Animal, 0x10 or 0x20 or 0x40) => WorldScriptEnteredCreatureProfile.Ambient,
            (SacredCreatureClass.Human or SacredCreatureClass.Npc, 8 or 0x400 or 0x8000) => WorldScriptEnteredCreatureProfile.Ambient,
            (SacredCreatureClass.Elf, 0x400) => WorldScriptEnteredCreatureProfile.Ambient,
            _ => null
        };

        bool IsOutdoorService() => equipmentCount == 0 && creatureClass == SacredCreatureClass.Npc &&
            creation.WorldPosition is not null;
    }
}

internal enum WorldScriptEnteredCreatureProfile { Ambient, OutdoorAmbient, Mercenary, UnarmedMercenary, Trader, Smith, ComboMaster }
