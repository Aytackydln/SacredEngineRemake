using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.Network.Gameplay;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Creature;
using Sacred.GameplayHost.Equipment;
using System.Buffers.Binary;
using Sacred.GameplayHost.Runtime;
using Sacred.GameplayHost.Networking;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Initial CreateNPC stages in a fresh KEYX-only startup world. Native
/// sector runtime flags begin at zero; randomized sampling can demand-load tiles.
/// Loaded sectors use the compared positioned factory and original indoor grids.
/// Supported ordinary commands retain complete publication buffers;
/// unresolved special branches still fail without granting complete campaign upload.</summary>
public sealed partial class WorldScriptCreatureWorld : IWorldScriptCreatureWorld, IWorldScriptEquipmentWorld, IWorldScriptCreatureStateWorld, IWorldScriptObjectStateWorld, IWorldScriptCreatureAttributeWorld, IWorldScriptCreatureHealthWorld
{
    private readonly WorldScriptCreatureAssets _assets;
    private readonly WorldScriptCreatureRuntime _runtime;
    private readonly GoldObjectReferencePool _references;
    private readonly SacredSectorGrid _grid;
    private readonly Action<string> _log;
    private readonly WorldHostActiveHeroBinding? _activeHero;
    private readonly List<WorldScriptCreaturePreparation> _prepared = [];
    private WorldNpcRangedWeaponSelection? _rangedWeapons;
    public WorldScriptCreatureWorld(WorldScriptCreatureAssets assets, GoldObjectReferencePool references,
        WorldObjectAllocationCounter counter, WorldScriptCreatureRuntime runtime, SacredRandomSequence random, Action<string> log)
        : this(assets, references, counter, runtime, random, log, null) { }

    internal WorldScriptCreatureWorld(WorldScriptCreatureAssets assets, GoldObjectReferencePool references,
        WorldObjectAllocationCounter counter, WorldScriptCreatureRuntime runtime, SacredRandomSequence random, Action<string> log,
        WorldHostActiveHeroBinding? activeHero)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(runtime.Clock);
        ArgumentNullException.ThrowIfNull(log);
        (_assets, _runtime, _references, Random, _log) = (assets, runtime, references, random, log);
        _activeHero = activeHero;
        _grid = assets.Sectors.CreateGrid();
        ScriptRegions = new(_grid,assets.Equipment?.Naming?.Resources,runtime.Owner);
        MapIcons = new(_grid, assets.Equipment?.Naming?.Resources);
        Factory = activeHero?.Factory ?? new(assets.Results, assets.Construction, references, counter, random, runtime.Owner, runtime.Difficulty);
        EquipmentFactory = activeHero?.EquipmentFactory ?? new(references, counter, Factory.Activation, runtime.Owner);
        StateCommands = new(this, assets, runtime, log);
        ObjectStateCommands = new(this,log);
        EquipmentCommands = new(this, assets, runtime, log);
        if (activeHero is not null) Terrain = activeHero.Terrain.BeginStartup(this, assets, log);
        else if (assets.ReadOutdoorTiles is { } readTiles && !runtime.Owned &&
            (runtime.Players == 0 || runtime.RequireParticipantInitialization is not null))
            Terrain = new(this,assets,readTiles,log);
        if (Terrain is { } terrain && assets.Equipment?.Naming?.Resources is { } resources)
        {
            Mouseovers = new(name => WorldScriptResourceReference.Resolve("Res:" + name, resources), terrain.MarkMouseover);
            Hideouts = new(name => WorldScriptResourceReference.Resolve(name,resources),terrain.GetInitialSectorFlags);
        }
        ItemResources = new(Resources, assets.Equipment?.Naming?.Resources);
        Items = new(assets.Objects, EquipmentFactory, runtime, _grid, log)
            { PrepareCurrentValues = activeHero is null ? null : PrepareObjectValues,
                PrepareWeaponValues = activeHero is null ? null : PrepareInitialWeapon };
        if (assets.FixedEffects is { } effects && runtime.EffectProjection is { } projection)
            Effects = new(effects,projection,references,counter,Factory.Activation,random,runtime,_grid,log)
            { MagicPrison = assets.MagicPrison, BubblePrison = assets.BubblePrison,
                EnteredSmoke = assets.EnteredSmoke, EnteredSmallFire = assets.EnteredSmallFire };
        Prepared = _prepared.AsReadOnly();
    }
    public WorldScriptRegions ScriptRegions { get; }
    public WorldScriptObjectStateCommands ObjectStateCommands { get; }
    public void SetObjectState(WorldScriptExecutionContext context,SacredScriptCommand command)=>ObjectStateCommands.SetObjectState(context,command);
    public WorldScriptCreatureStateWorld StateCommands { get; }
    public WorldScriptStartupTerrain? Terrain { get; }
    public void SetState(WorldScriptExecutionContext context, SacredScriptCommand command) => StateCommands.SetState(context,command);
    public void SetBaseAttribute(WorldScriptExecutionContext context, SacredScriptCommand command) =>
        WorldScriptCreatureAttributeCommand.Apply(context, command, this, _assets, _runtime, _log);
    public void SetHitPoints(WorldScriptExecutionContext context, SacredScriptCommand command) =>
        WorldScriptCreatureHealthCommand.Apply(context, command, this, _assets, _runtime, _log);
    internal void UpdateScriptActor(WorldCreatureInitialActor actor)
    {
        if (_activeHero is not null && actor.Base.ObjectReference == _runtime.Owner)
        {
            _activeHero.UpdateActor(actor);
            return;
        }
        Factory.Update(actor);
        var prepared = _prepared.Single(value => value.Actor?.Base.ObjectReference == actor.Base.ObjectReference);
        prepared.Actor = actor;
        prepared.CreatureState = WorldCreatureInitialSerialization.Write(actor,prepared.Blueprint.Visuals,EquipmentFactory.Items,_assets.Objects.GetItem);
    }
    public Sacred.Core.GameRes.GameResStore? ResourceText => _assets.Equipment?.Naming?.Resources;
    public byte LocalPlayerSlot => _runtime.Owner;
    internal byte[] PrepareObjectValues(uint resource, byte[] original)
    {
        var hero = _activeHero?.Actor ?? throw new NotSupportedException("CreateObj values require the actual entered local hero binding.");
        return WorldScriptObjectValues.Prepare(resource, original, hero.Base.ObjectType,
            _assets.Equipment ?? throw new InvalidDataException("CreateObj requires original equipment data."),
            _assets.ObjectValues ?? throw new InvalidDataException("CreateObj requires original item-value exclusion definitions."), Random);
    }
    public SacredRandomSequence Random { get; }
    internal bool IsEnteredHeroReference(uint reference) => _activeHero is { } hero &&
        reference == hero.Actor.Base.ObjectReference && Factory.Actors.TryGetValue(reference, out var actor) && ReferenceEquals(actor, hero.Actor);
    internal void EnterHeroPopup(WorldScriptExecutionContext context, int selected)
    {
        if (!context.IsExecutingStartup || !context.Multiplayer)
            throw new NotSupportedException("Entered hero POPUP requires its current multiplayer startup scope.");
        var hero = _activeHero ?? throw new NotSupportedException("POPUP requires the actual entered hero binding.");
        hero.RequireCurrent();
        var result = WorldScriptEnteredPopup.Prepare(hero.Actor, context.Registrations, selected);
        var state = WorldCreatureHostSerialization.Write(result.Dialog, EquipmentFactory.Items, _assets.Objects.GetItem, 0);
        StateCommands.RetainPublication(GoldCreatureUpdateCodec.CreateState(_runtime.Owner,
            result.Dialog.Base.ObjectReference, result.Dialog.Base.ObjectType, GoldCreatureUpdateState.FromCreature(state)));
        hero.UpdateActor(result.Pending);
    }
    internal bool? MatchEnteredHero(string name)
    {
        if (_activeHero is not { } hero || !name.StartsWith("TYPE_", StringComparison.OrdinalIgnoreCase)) return null;
        var lookup = _assets.Equipment?.ResourceName ?? throw new NotSupportedException("IsHero needs the original symbolic type table.");
        var resolved = _assets.Objects.Items.Keys.FirstOrDefault(type => string.Equals(lookup(type), name, StringComparison.OrdinalIgnoreCase));
        return WorldScriptHeroPredicates.Matches(hero.Actor.Base.ObjectType, resolved);
    }
    internal void PrepareEnteredQuestHero(int number)
    {
        var hero = _activeHero ?? throw new NotSupportedException("Present-hero quest entry requires the actual entered host binding.");
        hero.RequireCurrent();
        var flags = _runtime.SessionGameFlags ?? throw new NotSupportedException("Quest entry requires received session game flags.");
        hero.UpdateActor(WorldScriptEnteredQuestHero.Prepare(hero.Actor, number, flags, connected: true));
    }
    private void PrepareInitialWeapon(Sacred.GameplayHost.Equipment.WorldEquipmentInitialItem item, GoldObjectPosition position)
    {
        var hero = _activeHero ?? throw new NotSupportedException("CreateObj weapon needs its actual entered hero.");
        hero.RequireCurrent();
        if (_assets.Sectors.TryGetSector(position.Sector, out var sector) && sector.Environment.MonsterMaxLevel != 0)
            throw new NotSupportedException("CreateObj weapon with nonzero sector maximum requires current level-bound/addition inputs.");
        // 487C1B/487C2D skips every sector adjustment and the runtime addition
        // when the actual current sector has no maximum. Startup has not run
        // sector callbacks; their mutable environment lifecycle remains separate.
        WorldScriptInitialWeaponValues.Apply(item, hero.Actor.Base.ObjectType, hero.Level, _runtime.Difficulty,
            _assets.Equipment ?? throw new InvalidDataException("CreateObj weapon needs original generation data."), Random);
    }
    internal double SchedulerClock => _runtime.Clock() / 1000d;
    public WorldCreatureInitialFactory Factory { get; }
    public WorldEquipmentInitialFactory EquipmentFactory { get; }
    public WorldScriptEquipmentWorld EquipmentCommands { get; }
    public void Equip(WorldScriptExecutionContext context, SacredScriptCommand command) => EquipmentCommands.Equip(context, command);
    public WorldScriptItemResources ItemResources { get; }
    public WorldScriptItemWorld Items { get; }
    public IReadOnlyList<WorldScriptCreaturePreparation> Prepared { get; }
    public WorldScriptCreaturePreparation? Pending { get; private set; }
    public int SkippedEntryCreatures { get; private set; }
    internal WorldHostAmbientCreatureFactory AmbientFactory(WorldScriptExecutionContext context) => new(this, _assets, _runtime, context);
    internal void BindActiveHeroEquipmentFit(WorldActiveHeroEquipmentFit fit, uint heroResource) =>
        _runtime.ActiveHeroEquipmentFit = () => fit.Read() is { } values ? (heroResource, values) : null;
    public GoldScriptResourceReplica Resources { get; } = new();
    public WorldScriptMapIcons MapIcons { get; }
    public WorldScriptMouseovers? Mouseovers { get; }
    public WorldScriptHideouts? Hideouts { get; }
    public WorldScriptEffectWorld? Effects { get; }

    private WorldCreatureLoadedPlacementPlan PrepareEnteredCreature(WorldScriptExecutionContext context,
        WorldScriptCreatureBlueprint blueprint, WorldScriptSectorEnvironment environment)
    {
        var creation = blueprint.Creation;
        if (!context.Multiplayer || context.HasActiveHero != true ||
            (_activeHero is null && _runtime.RequireParticipantInitialization is null) ||
            context.CurrentSectorRuntimeFlags is not { } flags || (flags & GoldSectorEntryRuntime.EnteredFlag) == 0 ||
            _runtime.EnteredAutomaticLevelInputs is null || _runtime.EnteredPlayerCount?.Invoke() is null ||
            _runtime.Difficulty != 1 || _assets.Results.StartupPrecision != SacredX87Precision.Single)
            throw new NotSupportedException("Entered NPC requires the actual initial multiplayer hero, statistics, player count and entered-sector runtime.");
        _activeHero?.RequireCurrent();
        _runtime.RequireParticipantInitialization?.Invoke(environment);
        var trader = creation.ConstructionFlags == 4;
        var ambient = IsEnteredAmbientCreature(blueprint);
        var supportedExplicit = creation.HasExplicitBehavior && creation.Aggression == -1 &&
            (trader ? creation.Behavior == 0 : creation.ConstructionFlags == 0 && creation.Behavior == 0x4000);
        if ((!supportedExplicit && !ambient) ||
            creation.Flag2B7Mask08Input != -1 || creation.Group != 0 ||
            creation.AssignedLevelInput != 0 || creation.LevelInput != 0 || creation.PackedSpell != 0 ||
            creation.DialogSelection is not null || creation.CallbackName is not null || creation.SeeCallbackName is not null ||
            blueprint.Template.Class is SacredCreatureClass.Hero or SacredCreatureClass.Horse ||
            WorldScriptCreatureResourceNames.Resolve(creation.Name, Resources, ResourceText) != GoldScriptResourceLayout.UnnamedResource)
            throw new NotSupportedException("Entered NPC requires its compared unnamed ambient, mercenary or trader construction profile.");
        if (_assets.Equipment is null || _assets.AutomaticLevelDefinitions is null)
            throw new NotSupportedException("Entered NPC requires its original equipped-result and automatic-level definitions.");
        if (trader)
        {
            if (blueprint.Equipment.Count != 0 || _assets.Services is not { TraderFlags: not 0 })
                throw new NotSupportedException("Entered trader requires its original merchant definitions and empty equipment.");
        }
        else if (!ambient)
        {
            var handEquipment = blueprint.Equipment.Count switch
            {
                1 => blueprint.Equipment[0].ModelDesc.Category == SacredItemCategory.Weapon,
                2 => (blueprint.Equipment[0].ModelDesc.Category, blueprint.Equipment[1].ModelDesc.Category) is
                    (SacredItemCategory.Shield, SacredItemCategory.Weapon) or (SacredItemCategory.Weapon, SacredItemCategory.Shield),
                _ => false
            };
            if (_assets.EquipmentSlots is null || !handEquipment)
                throw new NotSupportedException("Entered mercenary requires its original weapon and optional shield definitions.");
        }
        foreach (var descriptor in blueprint.Equipment)
            RequireEquipment(blueprint, descriptor);
        var position = WorldScriptCreaturePlacement.Resolve(creation, _grid, _assets.Results.StartupPrecision);
        if (position is not { } resolved || resolved.Sector != environment.Sector ||
            Terrain is not { } terrain ||
            (_runtime.RequireParticipantInitialization is null && !terrain.Tiles.IsLoaded(resolved.Sector)))
            throw new NotSupportedException("Entered NPC requires its original position on the same loaded callback sector.");
        var plan = terrain.PreparePlacement(context, resolved);
        var groundPlacement = plan.Position.Surface == 0 && plan.StaticSurfaceReference == 0 && plan.TriggerReference == 0;
        if (trader || ambient)
        {
            if (!groundPlacement && (plan.Position.Surface == 0 || plan.StaticSurfaceReference == 0 || plan.TriggerReference == 0))
                throw new NotSupportedException("Entered NPC requires its ground tile or its resolved indoor floor and loaded parent trigger.");
        }
        else if (!groundPlacement)
            throw new NotSupportedException("Entered NPC requires its compared outdoor placement without a floor trigger.");
        _ = _references.PeekAvailable(1 + blueprint.Equipment.Count);
        return plan;
    }

    private static bool IsEnteredAmbientCreature(WorldScriptCreatureBlueprint blueprint)
    {
        var creation = blueprint.Creation;
        if (blueprint.Equipment.Count != 0 || creation.HasExplicitBehavior || creation.ConstructionFlags != 0 || creation.Aggression > 0)
            return false;
        return blueprint.Template.Class switch
        {
            SacredCreatureClass.Animal => creation.Behavior is 0x10 or 0x20 or 0x40,
            SacredCreatureClass.Human or SacredCreatureClass.Npc => creation.Behavior is 8 or 0x400 or 0x8000,
            SacredCreatureClass.Elf => creation.Behavior == 0x400,
            _ => false
        };
    }

    internal void PrepareEnteredCreature(WorldScriptExecutionContext context, SacredScriptCommand command,
        WorldScriptSectorEnvironment environment)
    {
        // Entry preflight uses the same literal-only decoder as the native skip
        // check. It must not sample a DefPos or advance the shared RNG.
        var blueprint = WorldScriptCreatureBlueprint.Read(context, command, _assets.Objects, _assets.Creatures);
        _ = PrepareEnteredCreature(context, blueprint, environment);
    }

    public void Create(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        var entered = context.IsEnteringSector;
        var initializing = context.IsInitializingSector;
        var liveRegion = context.IsInitializingRegion && context.HasActiveHero == true && _runtime.LiveRegionLevelInputs is not null;
        if (!entered && !initializing)
        {
            if (context.HasActiveHero == true && !liveRegion) _ = _runtime.RequirePlayerCount();
            if (!context.IsExecutingStartup && !liveRegion && !(context.IsInitializingRegion && context.Multiplayer && context.HasActiveHero == false))
                throw new InvalidDataException("CreateNPC requires its compared startup or absent-hero region callback scope.");
        }
        if (liveRegion) PreflightLiveRegionCreature(context, command, 0, context.Definitions);
        // The native facing draw precedes decoding, even for an early return
        // or an explicit heading.
        var randomFacing = SacredStartupHeading.SampleDegrees(Random);
        if (entered)
        {
            if (context.Multiplayer && context.LocalNetworkSpeedSettings is { } setting &&
                WorldScriptEnteredCreatureGate.CanSkip(context, command, setting, Resources, ResourceText))
            { SkippedEntryCreatures++; return; }
        }
        var blueprint = WorldScriptCreatureBlueprint.Read(context, command, _assets.Objects, _assets.Creatures);
        var enteredPlan = entered ? PrepareEnteredCreature(context, blueprint, context.CurrentSector ??
            throw new InvalidOperationException("Entered NPC needs its executing sector.")) : null;
        var initPlan = initializing ? PrepareInitPlacement(context, blueprint) : null;
        var runtime = entered || initializing || liveRegion ? _runtime with { Players = _runtime.EnteredPlayerCount!() } : _runtime;
        var creation = blueprint.Creation;
        if (!context.IsExecutingStartup && (creation.ConstructionFlags & 0x20) != 0)
            throw new NotSupportedException("Region HorseMerchant construction requires its additional dialog publication lifecycle.");
        WorldCreatureAutomaticScriptLevel.RequireInputs(context,creation,_runtime,_assets);
        // Gold 0x482E06 gates implicit behavior only for an owned caller.
        // This initial no-owned profile rejects that caller below; no class exception is needed.
        var pending = new WorldScriptCreaturePreparation(blueprint, creation.FacingDegrees ?? randomFacing);
        Pending = pending;
        var resource = WorldScriptCreatureResourceNames.Resolve(creation.Name, Resources, _assets.Equipment?.Naming?.Resources);
        if (resource is not (0 or uint.MaxValue) && FindObject(resource, context) is { } existing)
            throw new InvalidDataException($"CreateNPC named resource {resource} already resolves to object {existing}; native duplicate reuse/teleport requires its lifecycle.");
        // Both associated-creature branches are excluded by this supported mask,
        // independently of caller identity and quest-object table contents.
        if ((creation.ConstructionFlags & ~SacredScriptCreatureAssociationFlags.StartupServicesMask) != 0 || (creation.ConstructionFlags != 0 && _assets.Services is null) || creation.Flag2B7Mask08Input == 0)
            throw new InvalidDataException($"CreateNPC requires native named-resource, special-mode or regional replacement state before initial construction (name '{creation.Name ?? ""}', construction 0x{creation.ConstructionFlags:X}, regional input {creation.Flag2B7Mask08Input}, explicit behavior {creation.HasExplicitBehavior}, behavior 0x{creation.Behavior:X}).");
        if (_runtime.Difficulty is not (1 or 2))
            throw new InvalidDataException("CreateNPC requires higher-difficulty actor predicate services.");
        if (_runtime.Owned && !entered)
            throw new InvalidDataException("CreateNPC owned caller requires its later ownership/group/physical flag effects.");
        if (!string.IsNullOrEmpty(creation.CallbackName))
            _ = GoldObjectScriptCallback.Create(GoldReferenceCodec.FirstObjectReference, creation.CallbackName);
        if (creation.SeeCallbackName is { } seeCallback)
            _ = GoldObjectScriptCallback.Create(GoldReferenceCodec.FirstObjectReference, SacredScriptObjectCallbackLayout.SeePrefix + seeCallback);
        var position = WorldScriptCreaturePlacement.Resolve(creation,_grid,_assets.Results.StartupPrecision);
        if (position is null) { Pending = null; return; }
        ushort sectorMaximumLevel;
        if (_assets.Sectors.TryGetSector(position.Value.Sector,out var sector))
            sectorMaximumLevel=sector.Environment.MonsterMaxLevel;
        else if (position.Value.Sector==0 && creation.AssignedLevelInput==0 && creation.LevelInput==0)
            sectorMaximumLevel=0; // Zero assigned/absent-hero levels do not use it; automatic requests use the current snapshot's cap.
        else
            throw new NotSupportedException($"CreateNPC needs its original sector-zero level context or missing KEYX entry: {position.Value.X},{position.Value.Y}, surface {position.Value.Surface}, sector {position.Value.Sector}; source {creation.PlacementInput}.");
        var loadedPlacement=enteredPlan ?? initPlan ?? (Terrain?.Tiles.IsLoaded(position.Value.Sector)==true
            ? Terrain.PreparePlacement(context,position.Value) : null);
        // 0x62373A initializes fresh sector runtime +30 to zero. KEYX +1CC
        // is copied into +2E and cannot establish tile-data readiness.
        var clock = _runtime.Clock();
        var actor = Factory.Create(blueprint.Template, blueprint.Visuals, clock, clock / 1000d, context.Multiplayer, entered || _runtime.Owned);
        pending.Actor = actor; pending.Stage = "constructed";
        _log($"Startup NPC constructed: source 0x{command.FileOffset:X}, ref {actor.Base.ObjectReference}, type {actor.Base.ObjectType}, counter {actor.Base.Byte38}.");
        if (enteredPlan is not null)
        {
            actor = WorldCreatureAmbientPlacement.Place(actor, enteredPlan);
            Terrain!.Membership.RegisterAmbient(actor, context.CurrentSectorRuntimeFlags!.Value);
        }
        else if ((initPlan ?? (liveRegion ? loadedPlacement : null)) is { } activePlacement)
        {
            actor = WorldCreatureLoadedPlacement.PlaceActive(actor, activePlacement);
            Terrain!.Membership.Move(actor.Base.ObjectReference, 0, actor.Base.Sector);
        }
        else actor = loadedPlacement is null ? WorldCreatureScriptPlacement.PlaceDormant(actor,position.Value,Factory.Activation)
            : Terrain!.Place(actor,loadedPlacement);
        actor = WorldCreatureScriptPose.Apply(actor, pending.FacingDegrees);
        Factory.Update(actor); pending.Actor = actor; pending.Stage = "placed";
        actor = WorldCreatureScriptLevel.Apply(actor, blueprint.Template, creation.AssignedLevelInput, _assets.Results,
            _assets.Levels, _assets.Progression, _assets.LevelDefinitions, _runtime.Difficulty, _runtime.Owner,
            context.Multiplayer, sectorMaximumLevel, runtime.RequirePlayerCount());
        Factory.Update(actor); pending.Actor = actor; pending.Stage = "level initialized";
        context.ObjectCallbacks.RegisterCreature(actor.Base.ObjectReference, creation.CallbackName);
        var behavior = creation.Behavior;
        if (creation.SeeCallbackName is { } seen)
        {
            context.ObjectCallbacks.RegisterCreatureSee(actor.Base.ObjectReference, seen, creation.CallbackName);
            behavior |= 0x400000;
        }
        var enteredAmbient = entered && IsEnteredAmbientCreature(blueprint);
        // A peaceful animal keeps its constructor relation class when the entered hero is present.
        actor = WorldCreatureScriptControl.Apply(actor, behavior,
            enteredAmbient && blueprint.Template.Class == SacredCreatureClass.Animal ? -1 : creation.Aggression, creation.Flag2B7Mask08Input);
        Factory.Update(actor); pending.Actor = actor; pending.Stage = "behavior initialized";
        if (resource is not (0 or uint.MaxValue))
        {
            actor = actor with { Base = WorldScriptCreatureResourceNames.Bind(actor.Base, resource, Resources,
                key => FindObject(key, context)) };
            Factory.Update(actor); pending.Actor = actor; pending.Stage = "resource bound";
        }
        actor = context.Groups.AssignInitial(actor, creation.Group);
        Factory.Update(actor); pending.Actor = actor; pending.Stage = "group initialized";
        var selectedDialog = WorldCreatureScriptDialog.Resolve(context.Registrations, creation.DialogSelection);
        actor = WorldCreatureScriptDialog.ApplyInitial(actor, context, creation.DialogSelection);
        var dialogPublication = !context.IsExecutingStartup && selectedDialog > 0
            ? GoldCreatureUpdateCodec.CreateState(_runtime.Owner, actor.Base.ObjectReference, actor.Base.ObjectType,
                GoldCreatureUpdateState.FromCreature(WorldCreatureInitialSerialization.Write(actor, blueprint.Visuals,
                    EquipmentFactory.Items, _assets.Objects.GetItem))) : null;
        actor = WorldCreatureScriptServices.ApplyInitial(actor, creation.ConstructionFlags, _assets.Services);
        var spell = new SacredCreatureScriptSpellState(actor.KiMode, actor.SpellSelector, actor.SpellParameter).Apply(creation.PackedSpell);
        actor = actor with { KiMode = spell.Mode, SpellSelector = spell.Selector, SpellParameter = spell.Parameter };
        actor = WorldCreatureAutomaticScriptLevel.Apply(actor,blueprint,context,runtime,_assets,sectorMaximumLevel,Random,_log);
        Factory.Update(actor); pending.Actor = actor; pending.Stage = "service initialized";
        _log($"Startup NPC level/behavior/group initialized: ref {actor.Base.ObjectReference}, level {BinaryPrimitives.ReadUInt16LittleEndian(actor.Component.Values.AsSpan(78))} " +
            $"(requested {creation.LevelInput}, assigned {creation.AssignedLevelInput}), dialog {actor.DialogIndex}, sector {actor.Base.Sector}, position {actor.Base.X},{actor.Base.Y},{actor.Base.Surface}, " +
            $"facing {pending.FacingDegrees}, relation {actor.RelationClass}, group {actor.ScriptGroup}; equipment and placed serialization pending.");
        foreach (var authoredEquipment in blueprint.Equipment)
        {
            RequireEquipment(blueprint, authoredEquipment, initializing);
            var descriptor = authoredEquipment;
            var clockForItem = _runtime.Clock() / 1000d;
            byte[] initialValues;
            if (initializing && RequiresRangedFallback(blueprint, authoredEquipment))
            {
                var fit = _runtime.ActiveHeroEquipmentFit!()!.Value;
                _rangedWeapons ??= new(_assets.Equipment!, EquipmentFactory, Random);
                var replacement = _rangedWeapons.Resolve(authoredEquipment, BinaryPrimitives.ReadUInt16LittleEndian(actor.Component.Values.AsSpan(78)),
                    motion => _assets.Motions!.HasMotion(blueprint.Visuals.ModelName, motion), fit.Resource, fit.Values, clockForItem);
                _log($"NPC weapon fallback: actor {actor.Base.ObjectReference}, authored {authoredEquipment.ItemIndex}, selected {replacement?.ItemIndex ?? 0}.");
                if (replacement is null) continue;
                descriptor = replacement.Value;
                initialValues = _rangedWeapons.CopySharedValues(descriptor.ItemIndex);
            }
            else initialValues = descriptor.ModelDesc.Category == SacredItemCategory.Weapon && _rangedWeapons is not null
                ? _rangedWeapons.CopySharedValues(descriptor.ItemIndex) : _assets.Objects.GetInstance(descriptor.ItemIndex);
            // For assigned NPCs both supported categories have an eligible hand
            // slot (0x54B0E0/0x54ACC0); no player model-slot query is required.
            var equipment = EquipmentFactory.Create(descriptor, initialValues, clockForItem, context.Multiplayer);
            pending.AddEquipment(equipment); pending.Stage = "equipment constructed";
            _log($"Startup NPC equipment constructed: actor {actor.Base.ObjectReference}, item ref {equipment.Physical.Base.ObjectReference}, type {equipment.Physical.Base.ObjectType}, counter {equipment.Physical.Base.Byte38}, node period {equipment.Node.PeriodMilliseconds}; generation/installation pending.");
            WorldScriptCreatureEquipmentValues.Apply(equipment, BinaryPrimitives.ReadUInt16LittleEndian(actor.Component.Values.AsSpan(78)),
                _runtime.Difficulty, _assets.Equipment ?? throw new InvalidDataException("CreateNPC needs original equipment generation/naming definitions."),
                Random, _assets.Results.StartupPrecision);
            pending.Stage = "equipment values prepared";
            _log($"Startup NPC equipment values prepared: ref {equipment.Physical.Base.ObjectReference}, generated {equipment.Generated}, quality {equipment.Quality}, name '{equipment.Name?.Text}'; installation pending.");
            actor = WorldCreatureInitialEquipmentInstallation.Apply(actor, equipment, descriptor.ItemIndex, _assets.Equipment,
                _assets.EquipmentSlots ?? throw new InvalidDataException("CreateNPC needs original equipment slot definitions."), EquipmentFactory.Items, context.Multiplayer);
            Factory.Update(actor); pending.Actor = actor; pending.Stage = "equipment installed";
            _log($"Startup NPC equipment installed: actor {actor.Base.ObjectReference}, item ref {equipment.Physical.Base.ObjectReference}, parent {equipment.Physical.AttachmentParent}; actor calculation and placed serialization pending.");
        }
        // Gold sets the entered flag before final results. The peaceful unnamed
        // entry branch at 0x48502E also marks the native ambient ownership bit.
        if (entered) actor = actor with { Base = actor.Base with { Flags = actor.Base.Flags | 0x80000000u } };
        if (enteredAmbient) actor = actor with { RuntimeFlags = actor.RuntimeFlags | GoldCreatureStateLayout.AmbientOwnershipFlag };
        actor = WorldCreatureEquippedResults.Apply(actor, blueprint.Template, _assets.Results,
            _assets.Equipment ?? throw new InvalidDataException("CreateNPC needs original equipped-result definitions."),
            EquipmentFactory.Items, _runtime.Difficulty, _runtime.Owner, context.Multiplayer, runtime.RequirePlayerCount());
        Factory.Update(actor); pending.Actor = actor; pending.Stage = "results initialized";
        _log($"Startup NPC equipped calculation complete: ref {actor.Base.ObjectReference}, result valid {actor.Component.ResultValid}; placed serialization pending.");
        pending.CreatureState = WorldCreatureInitialSerialization.Write(actor, blueprint.Visuals, EquipmentFactory.Items, _assets.Objects.GetItem);
        // 0x449D71 clears the original pending bit while writing the base block.
        actor = actor with { Base = actor.Base with { Flags = actor.Base.Flags & ~0x10000u } };
        Factory.Update(actor); pending.Actor = actor; pending.Stage = "creature serialized";
        _log($"Startup NPC serialization complete: ref {actor.Base.ObjectReference}, {pending.CreatureState.ToPayload().Length} bytes; equipment streams/publication pending.");
        var publications = WorldCreatureInitialPublication.Prepare(actor, pending.CreatureState, EquipmentFactory.Items, _assets.Objects.GetItem).ToList();
        if (dialogPublication is not null) publications.Insert(0, dialogPublication);
        if (liveRegion && context.Multiplayer && (actor.ScriptGroup & 0xFFFF) != 0)
            publications.Insert(0, GoldScriptGroupCodec.CreateInsert(_runtime.Owner, actor.ScriptGroup, actor.Base.ObjectReference));
        if (liveRegion && context.Multiplayer && !string.IsNullOrEmpty(creation.CallbackName))
        {
            var callback = context.ObjectCallbacks.Records.Last(row => row.ObjectReference == actor.Base.ObjectReference);
            publications.Add(GoldDeathScriptCodec.Create(_runtime.Owner, GoldDeathScriptRegistration.FromPayload(callback.ToPayload())));
        }
        foreach (var reference in actor.EquipmentReferences.Take(18).Where(value => value != 0))
        {
            var physical = EquipmentFactory.Items[reference].Physical;
            physical.Base = physical.Base with { Flags = physical.Base.Flags & ~0x10000u };
        }
        pending.RandomStateAfter = Random.State;
        pending.Complete(publications); _prepared.Add(pending); Pending = null;
        _log($"{(entered ? "Entered" : "Startup")} NPC preparation complete: ref {actor.Base.ObjectReference}, {publications.Count} ordered messages queued.");
    }

    private void RequireEquipment(WorldScriptCreatureBlueprint blueprint, ItemsPakEntry descriptor, bool allowParticipantFallback = false)
    {
        if (descriptor.ModelDesc.Category is not (SacredItemCategory.Weapon or SacredItemCategory.Shield) ||
            !_assets.Objects.Equipment.ContainsKey(descriptor.ItemIndex))
            throw new InvalidDataException("CreateNPC requires its equipment category constructor and resolved original shared definition.");
        if (RequiresRangedFallback(blueprint, descriptor) && (!allowParticipantFallback ||
            _assets.Motions is null || _assets.Equipment is not { EquipmentClassFitRules: not null, SelectionPreferences: not null } ||
            _runtime.ActiveHeroEquipmentFit?.Invoke() is null))
            throw new InvalidDataException("CreateNPC ranged weapon fallback requires original model motions, selection rules and current hero equipment-fit values.");
    }

    private bool RequiresRangedFallback(WorldScriptCreatureBlueprint blueprint, ItemsPakEntry descriptor) =>
        !WorldCreatureRangedEquipment.CanRetain(_assets.Objects.Equipment[descriptor.ItemIndex].UsageIdentifier,
            motion => _assets.Motions?.HasMotion(blueprint.Visuals.ModelName, motion) ?? false);

    internal uint? FindObject(uint resource, WorldScriptExecutionContext context)
    {
        // Native ascending registry scan includes inactive objects and uses the
        // original descriptor resource when instance +0x3C is zero.
        var objects = Factory.Actors.Values.Select(value => value.Base)
            .Concat(EquipmentFactory.Items.Values.Select(value => value.Physical.Base));
        if (context.ObjectWorld is WorldScriptObjectWorld world)
            objects = objects.Concat(world.Objects.Select(value => value.BaseState));
        if (Effects is not null) objects = objects.Concat(Effects.Created.Select(value => value.BaseState));
        return Resources.FindObject(resource, objects.ToDictionary(value => value.ObjectReference,
            value => new GoldReplicatedObject(value, null, null)), type => _assets.Objects.GetItem(type).ModelDesc.ResourceId);
    }
}
