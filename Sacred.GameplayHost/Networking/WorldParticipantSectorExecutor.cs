using System.Collections.ObjectModel;
using Sacred.Assets.Executable;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.GameplayHost.World;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.Particles;
using Sacred.World.Networking;

namespace Sacred.GameplayHost.Networking;

/// <summary>Executes ordered participant initialization/entry callbacks and delegates the patch
/// pass to bound terrain. Missing region/population services keep work pending; unsupported factory effects fail it;
/// later work cannot overtake terrain waits or failures.</summary>
public sealed class WorldParticipantSectorExecutor
{
    private readonly GoldWorldReplica _replicas;
    private readonly SacredSectorIndex _index;
    private readonly SacredSectorGrid _grid;
    private readonly WorldScriptExecutionContext _context;
    private readonly WorldScriptSectorCallbacks _callbacks;
    private readonly WorldParticipantSectorEntry _entry;
    private readonly Action<string> _log;
    private readonly long _session;
    private readonly Dictionary<ushort, WorldScriptSectorEnvironment> _environments = [];
    private GoldSectorWork? _executing;
    private WorldScriptExecutionFailure? _initializationFailure;
    private bool _initialized;
    private long _functionRevision = -1;
    private WorldParticipantCreatureRequest? _pendingCreature;
    private readonly SacredRegionDefinitions? _regions;
    private readonly SacredRandomSequence _random = new(unchecked((uint)Environment.TickCount));
    private readonly WorldSectorPopulationCommand _populationCommand;
    private uint _populationMilliseconds;
    private CancellationToken _populationToken;
    private readonly Sacred.Assets.GameBin.Balance.SacredPopulationBalance? _populationBalance;
    private readonly WorldParticipantSectorTriggers _triggers;
    private readonly Queue<(bool Creature, int Count)> _initialEffects = [];
    private (bool Creature, int Count) _stagedBatch;
    /// <summary>Gold defaults to 2 when absent; Engine supplies the actual first-contact connection setting.</summary>
    public uint NetworkSpeedSettings { get; init; } = 2;
    public uint RandomSeed { init => _random.Reset(value); }
    public SacredParticleQuality ParticleQuality { get; set; } = SacredParticleQuality.High;
    public GoldPlayerStatisticsState? InitialCharacterStatistics { get; init; }
    public SacredActorValuesLayout? InitialHeroFitValues { get; init; }
    public int SkippedCreatureEntries { get; private set; }
    public Func<GoldSectorWork, bool>? ApplySectorPatches { get; set; }
    private WorldParticipantAmbientPopulation? _population;
    private WorldParticipantInitCreatures? _initCreatures;
    public void ConfigurePopulation(WorldCreatureConstructionAssets assets,GoldObjectReferencePool references,
        SacredNetworkWorldBinding world,IGameplayNetworkTransport transport)
    {
        if(_population is not null) return;
        _population=new(assets,references,_replicas,_index,_random,world,transport);
        if (InitialCharacterStatistics is { } statistics)
        {
            _initCreatures = new(assets, _index, references, _random, world, _population, statistics, _log)
            { EquipmentFit = InitialHeroFitValues is { } fit ? new(world.Replicas, fit) : null };
            if (_populationBalance is { } balance)
            {
                _populationCommand.UsePerformanceClock(() => _populationMilliseconds);
                _populationCommand.Fill = (context, _, input, weights) => _initCreatures.Fill(context, input, weights, balance, _populationToken);
            }
        }
        PopulateSector=_population.Execute;
        _entry.HasCallbackEffects = () => _population.EnteredEffects.Count > 0;
        _entry.CallbackPublicationsComplete = () => _population.Publications.IsComplete;
        _entry.CanRunCallback = sector => _initCreatures?.CanRunEnteredCallback(_context, sector, _populationCommand, NetworkSpeedSettings) != false;
    }
    public WorldParticipantSectorExecutor(GoldWorldReplica replicas, SacredSectorIndex index,
        WorldCampaignScripts scripts, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(replicas);
        ArgumentNullException.ThrowIfNull(index);
        replicas.WorldBanks.TriggerPatches.ConfigureSectors(index);
        ArgumentNullException.ThrowIfNull(scripts);
        ArgumentNullException.ThrowIfNull(log);
        if (replicas.LocalPlayerSlot == 0) throw new InvalidOperationException("Sector execution requires a seeded participant session.");
        (_replicas, _index, _log, _session) = (replicas, index, log, replicas.SessionVersion);
        _regions = scripts.Regions;
        _populationBalance = scripts.PopulationBalance;
        _populationCommand = new(scripts.PopulationDefinitions, scripts.PopulationBalance);
        _grid = index.CreateGrid();
        // Received host definitions override the original DefPos baseline. A native zero-count
        // bank preserves existing definitions; startup itself is not rerun here.
        _triggers = new(replicas) { Staged = () => StageInitialEffect(creature: false) };
        _context = new(new(), scripts.Functions, scripts.FunctionCode, true, _random.Next)
        {
            BeforeCommand = RequireSupportedEffect,
            LocalPlayerSlot = replicas.LocalPlayerSlot,
            HasActiveHero = true,
            WorldTriggers = _triggers,
            EquipmentPools = scripts.EquipmentPoolArchive is { } pools ? new(pools) : new(),
            QueueSectorTriggerPatch = _triggers.StagePatch
        };
        replicas.WorldBanks.Functions.Configure(scripts.Vectors.Span);
        replicas.WorldBanks.Definitions.Configure(WorldScriptDefinitions.Read(scripts.Program.Definitions.Span)
            .Records.Select(row => SacredScriptDefinition.FromPayload(row.ToPayload())));
        _callbacks = new(_context, new(_context, ExecuteWorldCommand));
        _entry = new(_context, _callbacks, _regions, log);
        Environments = new ReadOnlyDictionary<ushort, WorldScriptSectorEnvironment>(_environments);
    }
    public IReadOnlyDictionary<ushort, WorldScriptSectorEnvironment> Environments { get; }
    public int InitializedSectors { get; private set; }
    public int ExecutedPopulationCommands => _populationCommand.ExecutedCommands;
    public WorldParticipantCreatureRequest? PendingCreature => IsCurrentSession ? _pendingCreature : null;
    private WorldParticipantRegionRequirement? _pendingRegion;
    public WorldParticipantRegionRequirement? PendingRegion => IsCurrentSession ? _pendingRegion ?? _entry.PendingRegion : null;
    public WorldParticipantSectorPopulation? PendingPopulation => IsCurrentSession ? _entry.PendingPopulation : null;
    public Func<WorldParticipantSectorPopulation, bool>? PopulateSector { get => _entry.PopulateSector; set => _entry.PopulateSector = value; }
    public void AdvanceGameplay(float deltaSeconds) => _initCreatures?.AdvanceGameplay(deltaSeconds);
    public string Status { get; private set; } = "waiting for native sector work";
    public bool IsCurrentSession => _session == _replicas.SessionVersion && _replicas.LocalPlayerSlot != 0;

    public IReadOnlyList<GoldMessage> Depart(GoldSectorInterestRequest request)
    {
        if (!IsCurrentSession || _population is null) return [];
        var releases = new List<GoldMessage>();
        for (var index = 0; index < GoldSectorInterestLayout.SlotCount; index++)
        {
            var sector = request.GetLeftSector(index);
            if (sector == 0) continue;
            var local = (_initCreatures?.EnteredObjects ?? []).Concat(_population.EnteredEffects.Entered);
            var departure = WorldSectorDeparture.Prepare(_replicas, sector, local);
            _initCreatures?.RetireEntered(_context, sector);
            _population.EnteredEffects.Retire(sector);
            GoldGameDispatcher.Dispatch(departure.LocalRemovals, _replicas.Apply);
            releases.AddRange(departure.Releases);
            if (departure.Releases.Count > 0) _log($"Sector departure: sector {sector}, released {departure.Releases.Count} objects.");
        }
        return releases;
    }

    public void Update(CancellationToken cancellationToken = default)
    {
        if (!IsCurrentSession)
        {
            _environments.Clear();
            _executing = null;
            _initializationFailure = null;
            _pendingCreature = null;
            _pendingRegion = null;
            _initialEffects.Clear();
            _stagedBatch = default;
            _entry.Clear();
            Status = "session ended";
            return;
        }
        var functions = _replicas.WorldBanks.Functions;
        if (_functionRevision != functions.Revision)
        {
            WorldNetworkScriptFunctions.Apply(functions, _context);
            _functionRevision = functions.Revision;
        }
        var queue = _replicas.SectorWork;
        WorldNetworkScriptDefinitions.ApplyPending(_replicas.WorldBanks.Definitions, _context.Definitions);
        WorldNetworkMovementCallbacks.ApplyPending(_replicas.WorldBanks.MovementCallbacks, _context);
        if (queue.PendingCount == 0 || queue.FailedCount != 0) return;
        if (!_replicas.WorldBanks.Current.TryGetValue(GoldWorldBankLayout.Bank1Opcode, out _) ||
            !_replicas.WorldBanks.Current.TryGetValue(GoldWorldBankLayout.Bank2Opcode, out _) ||
            _replicas.Regions.Table is null)
        {
            Status = "waiting for native script-variable, definition and region banks";
            return;
        }
        var work = _executing ?? queue.BeginNext();
        if (work is null) return;
        _executing = work;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (work.ExecuteScripts || work.Entry.RequestsInitialization && !_initialized)
            {
                if (_replicas.ScriptVariables.UnknownSlotCount != 0)
                    throw new InvalidDataException("Native script-variable state has unknown slots; callback predicates cannot be resolved.");
                _context.Variables.Import(_replicas.ScriptVariables.Records.OrderBy(pair => pair.Key).Select(pair => pair.Value));
            }
            if (!_index.TryGetSector(work.Entry.Sector, out var source))
                throw new InvalidDataException($"Sector {work.Entry.Sector} is absent from original KEYX data.");
            if (!_environments.TryGetValue(work.Entry.Sector, out var sector))
                _environments.Add(work.Entry.Sector, sector = new(source));
            if (work.Entry.RequestsInitialization && !_initialized)
            {
                // Gold initRegion returns without invoking its callback when the received
                // region singleton already has bit 1. Uninitialized regions need the full
                // native raw-region -> script-region mapping and mutable region services.
                if (!_replicas.Regions.Table.IsInitialized(source.Environment.Region))
                {
                    var requirement = new WorldParticipantRegionRequirement(work.Entry.Sector, source.Environment.Region,
                        _regions?.ScriptRegion(source.Environment.Region));
                    if (PendingRegion != requirement) _log("Network sector work pending: " + requirement + ".");
                    _pendingRegion = requirement;
                    Status = requirement.ToString();
                    return;
                }
                _pendingRegion = null;
                try
                {
                    var invoked = _callbacks.Initialize(sector, cancellationToken);
                    InitializedSectors++;
                    _log($"Network sector initialization: {sector.Sector}, callback {(invoked ? "executed" : "absent")}; monster maximum {sector.Value.MonsterMaxCount}, levels {sector.Value.MonsterMinLevel}..{sector.Value.MonsterMaxLevel}.");
                }
                catch (WorldScriptExecutionFailure error) when (_triggers.HasPending || _initCreatures?.HasPending == true)
                {
                    // Native already publishes earlier SetTrigger/Patch effects before reaching a later instruction.
                    _initializationFailure = error;
                }
                if (_stagedBatch.Count != 0) _initialEffects.Enqueue(_stagedBatch);
                _stagedBatch = default;
                _initialized = true;
            }
            while (_initialEffects.TryPeek(out var effect))
            {
                var complete = effect.Creature
                    ? _initCreatures!.CompleteBatch(_context, sector, queue.Runtime.Flags.GetValueOrDefault(work.Entry.Sector), effect.Count)
                    : _triggers.CompleteBatch(_population!.Publications, effect.Count);
                if (!complete)
                {
                    Status = $"sector {source.Id} waiting for ordered Init grants, publication or terrain patches";
                    return;
                }
                _initialEffects.Dequeue();
            }
            if (_initializationFailure is { } initializationFailure) throw initializationFailure;
            if (work.ExecuteScripts)
            {
                var bank = work.PatchBank ?? _replicas.WorldBanks.Current.GetValueOrDefault(GoldWorldBankLayout.Bank3Opcode);
                if (bank is null)
                {
                    Status = $"sector {source.Id} waiting for native population bank";
                    return;
                }
                if (!TryEnterSector(work, sector, bank, cancellationToken))
                {
                    var pending = PendingRegion?.ToString() ?? PendingPopulation?.ToString() ?? $"sector {source.Id} entry pending";
                    if (Status != pending) _log("Network sector work pending: " + pending + ".");
                    Status = pending;
                    return;
                }
            }
            if (work.ApplyPatches && (ApplySectorPatches is null || !ApplySectorPatches(work)))
            {
                Status = $"sector {source.Id} waiting for confirmed terrain and patch vectors";
                return;
            }
            queue.Complete(work);
            _executing = null;
            _initialized = false;
            _entry.Clear();
            Status = $"sector {source.Id} work completed";
            _log("Network sector work: " + Status + ".");
        }
        catch (Exception error)
        {
            queue.Fail(work, error.Message);
            Status = $"sector {work.Entry.Sector} failed: {error.Message}";
            _log("Network sector work failed: " + Status);
        }
    }

    private bool TryEnterSector(GoldSectorWork work, WorldScriptSectorEnvironment sector, GoldWorldBankSnapshot bank,
        CancellationToken cancellationToken)
    {
        _context.CurrentSectorRuntimeFlags = _replicas.SectorWork.Runtime.Flags.GetValueOrDefault(work.Entry.Sector);
        _context.LocalNetworkSpeedSettings = NetworkSpeedSettings;
        _populationMilliseconds = WorldSectorPopulationCommand.ReadPerformanceClock();
        _populationToken = cancellationToken;
        try { return _entry.TryExecute(work, sector, bank, cancellationToken); }
        finally
        {
            _context.CurrentSectorRuntimeFlags = null;
            _context.LocalNetworkSpeedSettings = null;
        }
    }

    private void RequireSupportedEffect(SacredScriptCommand command)
    {
        if (command.Opcode == SacredScriptPopulation.Opcode) return;
        if (_population is not null && _context.IsInitializingSector &&
            command.Opcode is SacredScriptTriggerOpcodes.SetTrigger or SacredScriptTriggerOpcodes.TriggerPatch)
            return;
        if (command.Opcode == SacredScriptCommandHeaderLayout.CreateObjectOpcode && _population is not null) return;
        if (command.Opcode == SacredScriptCreateCreature.Opcode)
        {
            if (_context.IsInitializingSector && _initCreatures is not null) return;
            if (_context.IsEnteringSector && _initCreatures?.CanCreateEntered(command) == true) return;
            // Gold takes this random draw before decoding even an explicit Facing.
            // The native inclusive range is 0..360 (modulo 361).
            var randomFacing = (ushort)(_random.Next() % 361);
            var creation = SacredScriptCreatureCreationReader.Read(command,
                name => _context.Definitions.ResolvePosition(name, _context.Random, _context.PositionAllowed), _context.Variables.Find);
            var named = creation.Name is null ? GoldScriptResourceLayout.UnnamedResource :
                _replicas.ScriptResources.FindLocalResource(creation.Name);
            if (named is { } known && (creation.TypeId == 0 || creation.PlacementInput.X == -1 ||
                SacredScriptCreatureEntryPolicy.SkipMultiplayerEntry(creation, _context.IsEnteringSector, known, NetworkSpeedSettings)))
            {
                _pendingCreature = null;
                SkippedCreatureEntries++;
                return;
            }
            var placement = WorldScriptCreaturePlacement.Resolve(creation, _grid);
            SacredScriptCreatureReplacement? replacement = null;
            // Gold 0x482F18: the supported subset has no special command-mode flags;
            // 0x6B must explicitly select zero. Omitted input -1 skips substitution.
            if ((creation.ConstructionFlags & 0x3C) == 0 && creation.Flag2B7Mask08Input == 0 && placement is { } position && _index.TryGetSector(position.Sector, out var placedSector))
                replacement = SacredScriptRegionReplacementTable.Read(
                    _replicas.WorldBanks.Current[GoldWorldBankLayout.Bank1Opcode].Globals!.SecondBlock)
                    .Resolve(placedSector.Environment.Region, creation.TypeId, creation.Behavior);
            var existing = named is { } resource && resource is not 0 and not uint.MaxValue ? _replicas.FindScriptObject(resource) : null;
            _pendingCreature = new(command.FileOffset, creation, placement)
                { NamedResource = named, ExistingObjectReference = existing, RegionalReplacement = replacement,
                    FacingDegrees = creation.FacingDegrees ?? randomFacing };
            var target = placement is { } point ? $"{point.X},{point.Y},{point.Surface}, sector {point.Sector}" : "native early-return placement";
            // This preflight deliberately earns no execution credit. Even an early
            // return can consume RNG/name state before placement, and constructing an
            // actor also requires native level, equipment and publication services.
            throw new InvalidDataException($"CreateNPC resource {_pendingCreature.EffectiveTypeId} (authored {creation.TypeId}), position {target}, behavior 0x{_pendingCreature.EffectiveBehaviorFlags:X8}, aggression {creation.Aggression}, group {creation.Group}, level input {creation.LevelInput} requires native RNG/name handling, creature construction, level/value initialization, equipment and publication services.");
        }
        if (command.Opcode is SacredScriptControlOpcodes.Nop or SacredScriptExecutionOpcodes.CallFunction or
            SacredScriptExecutionOpcodes.DefinePosition or SacredScriptExecutionOpcodes.DefinePoolPosition or
            SacredScriptExecutionOpcodes.SetSectorMonsterParameters or SacredScriptSpawnEquipmentLayout.Opcode) return;
        throw new InvalidDataException($"Participant sector opcode {command.Opcode} requires its native world effect/publication service.");
    }

    private bool ExecuteWorldCommand(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (command.Opcode == SacredScriptCreateCreature.Opcode && context.IsInitializingSector && _initCreatures is not null)
        {
            _initCreatures.Stage(context, command);
            StageInitialEffect(creature: true);
            return true;
        }
        if (command.Opcode == SacredScriptCreateCreature.Opcode && context.IsEnteringSector &&
            _initCreatures?.CanCreateEntered(command) == true)
        {
            _initCreatures.CreateEntered(context, command);
            return true;
        }
        if (command.Opcode == SacredScriptCreateCreature.Opcode) return _pendingCreature is null;
        if (command.Opcode == SacredScriptCommandHeaderLayout.CreateObjectOpcode && _population is not null)
        {
            if (_initCreatures?.TryCreateEnteredDoor(context, command) != true &&
                _initCreatures?.TryCreateFixedEnteredEffect(context, command) != true)
                _population.EnteredEffects.Stage(context, command, ParticleQuality);
            return true;
        }
        if (command.Opcode != SacredScriptPopulation.Opcode) return false;
        _populationCommand.Execute(context, command, NetworkSpeedSettings);
        return true;
    }

    private void StageInitialEffect(bool creature)
    {
        if (_stagedBatch.Count != 0 && _stagedBatch.Creature != creature)
        {
            _initialEffects.Enqueue(_stagedBatch);
            _stagedBatch = default;
        }
        _stagedBatch = (creature, _stagedBatch.Count + 1);
    }
}
