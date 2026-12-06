using Sacred.Assets.GameBin;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Binds the authored StartCode inputs to the world services supplied by its caller.</summary>
internal static class WorldScriptStartupContext
{
    public static WorldScriptExecutionContext Create(WorldCampaignScripts scripts, WorldScriptTriggerRegistry? triggers,
        WorldScriptObjectWorld? objects)
    {
        var definitions = WorldScriptDefinitions.Read(scripts.Program.Definitions.Span);
        var initialization = scripts.Initialization;
        var creatures = objects?.Creatures;
        WorldScriptExecutionContext? context = null;
        context = new WorldScriptExecutionContext(definitions, scripts.Functions, scripts.FunctionCode, multiplayer: true,
            random: creatures is null ? null : creatures.Random.Next,
            positionAllowed: creatures?.Terrain is { } terrain ? (x, y) => terrain.IsAllowed(context!, x, y) : null)
        {
            StartupParameters = initialization is null ? new() : new(initialization.CreateParameterBlock()),
            VariableGlobals = initialization is null ? new() : new(initialization.CreateVariableGlobals()),
            RegionReplacements = initialization is null ? null :
                SacredScriptRegionReplacementTable.Read(initialization.CreateRegionReplacements()),
            EquipmentPools = scripts.EquipmentPoolArchive is { } pools ? new(pools) : new(),
            EquipmentPoolReload = scripts.EquipmentPoolArchive,
            MatchActiveHero = creatures is null ? null : creatures.MatchEnteredHero,
            EnterHeroPopup = creatures is null ? null : creatures.EnterHeroPopup,
            IsEnteredHeroReference = creatures is null ? null : creatures.IsEnteredHeroReference,
            Quests = new(scripts.Quests)
            {
                PrepareEnteredHero = creatures is null ? null : number =>
                {
                    if (!context!.IsExecutingStartup)
                        throw new NotSupportedException("Entered quest hero needs its current startup scope.");
                    creatures.PrepareEnteredQuestHero(number);
                }
            },
            WorldTriggers = triggers,
            ObjectWorld = objects,
            CreatureWorld = creatures,
            LocalPlayerSlot = creatures?.LocalPlayerSlot,
            HasActiveHero = objects?.HasActiveHero,
            ResourceText = creatures?.ResourceText,
            MapIcons = creatures?.MapIcons,
            ScriptRegions = creatures?.ScriptRegions,
            Mouseovers = creatures?.Mouseovers,
            Hideouts = creatures?.Hideouts
        };
        if (context.HasActiveHero == true) context.Registrations.LoadAuthored(scripts.Dialogs);
        return context;
    }
}
