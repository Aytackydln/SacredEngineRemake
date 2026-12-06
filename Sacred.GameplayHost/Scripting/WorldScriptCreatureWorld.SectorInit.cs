using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

public sealed partial class WorldScriptCreatureWorld
{
    internal void PreflightInitCreature(WorldScriptExecutionContext context, SacredScriptCommand command, int requiredReferences)
    {
        // Symbolic position operands can consume RNG during blueprint resolution.
        // Validate the literal profile before touching the shared sequence.
        if (SacredScriptOperandReader.Read(command).Any(value => value.Kind is not
            (SacredScriptArgumentKind.NullTerminatedString or SacredScriptArgumentKind.TypeId or
             SacredScriptArgumentKind.CreatureBehavior1 or SacredScriptArgumentKind.CreatureAggressive or
             SacredScriptArgumentKind.TilePosition or SacredScriptArgumentKind.WorldPosition)))
            throw new NotSupportedException("Sector Init NPC needs its compared literal operands.");
        var blueprint = WorldScriptCreatureBlueprint.Read(context, command, _assets.Objects, _assets.Creatures);
        _ = PrepareInitPlacement(context, blueprint);
        if (_references.Available < requiredReferences)
            throw new NotSupportedException($"Sector Init needs {requiredReferences} granted object references; {_references.Available} are available.");
    }

    private WorldCreatureLoadedPlacementPlan PrepareInitPlacement(WorldScriptExecutionContext context, WorldScriptCreatureBlueprint blueprint)
    {
        if (!context.Multiplayer || !context.IsInitializingSector || context.CurrentSector is not { } environment ||
            context.CurrentSectorRuntimeFlags is not { } flags || (flags & GoldSectorEntryRuntime.EnteredFlag) == 0 ||
            context.HasActiveHero != true || (_activeHero is null && _runtime.RequireParticipantInitialization is null) ||
            _runtime.Owned || _runtime.Difficulty != 1 ||
            _assets.Results.StartupPrecision != SacredX87Precision.Single || _runtime.EnteredAutomaticLevelInputs is null ||
            _runtime.EnteredPlayerCount?.Invoke() is null || _assets.AutomaticLevelDefinitions is null ||
            _assets.EquipmentSlots is null || _assets.Equipment is null)
            throw new NotSupportedException("Sector Init NPC needs the current host, player count and loaded interest sector.");
        _activeHero?.RequireCurrent();
        _runtime.RequireParticipantInitialization?.Invoke(environment);
        var creation = blueprint.Creation;
        if (creation.Behavior != 1 || creation.Aggression != 1 || !creation.HasExplicitBehavior ||
            creation.WorldPosition is null || creation.Group != 0 || creation.ConstructionFlags != 0 ||
            creation.LevelInput != 0 || creation.AssignedLevelInput != 0 || creation.Flag2B7Mask08Input != -1 ||
            creation.PackedSpell != 0 || creation.CallbackName is not null || creation.SeeCallbackName is not null ||
            creation.DialogSelection is not null || blueprint.Template.Class is SacredCreatureClass.Hero or SacredCreatureClass.Horse ||
            WorldScriptCreatureResourceNames.Resolve(creation.Name, Resources, ResourceText) != GoldScriptResourceLayout.UnnamedResource ||
            blueprint.Equipment.Count > 1 || blueprint.Equipment.Any(item => item.ModelDesc.Category != SacredItemCategory.Weapon))
            throw new NotSupportedException("Sector Init NPC needs its compared unnamed aggressive actor with at most one authored weapon.");
        foreach (var item in blueprint.Equipment) _authoredEquipment.RequireSupported(blueprint, item, allowParticipantFallback: true);
        var position = WorldScriptCreaturePlacement.Resolve(creation, _grid, _assets.Results.StartupPrecision);
        if (position is not { } target || target.Sector != environment.Sector || Terrain is not { } terrain ||
            (_runtime.RequireParticipantInitialization is null && !terrain.Tiles.IsLoaded(target.Sector)))
            throw new NotSupportedException("Sector Init NPC needs its position in the loaded callback sector.");
        var plan = terrain.PreparePlacement(context, target);
        if (plan.Position.Surface != 0 || plan.StaticSurfaceReference != 0 || plan.TriggerReference != 0 ||
            !WorldCreatureLoadedPlacement.SupportsTile(plan.Tile, plan.Position, 0))
            throw new NotSupportedException("Sector Init NPC needs the compared outdoor ground placement.");
        return plan;
    }
}
