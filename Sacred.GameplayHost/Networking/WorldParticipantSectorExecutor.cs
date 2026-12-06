using System.Collections.ObjectModel;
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
    private readonly WorldScriptExecutionContext _context;
    private readonly WorldParticipantSectorInitialization _initialization;
    private readonly WorldParticipantCreaturePreflight _creaturePreflight;
    private readonly WorldParticipantScriptBanks _scriptBanks;
    private readonly WorldParticipantSectorEntry _entry;
    private readonly Action<string> _log;
    private readonly long _session;
    private readonly Dictionary<ushort, WorldScriptSectorEnvironment> _environments = [];
    private GoldSectorWork? _executing;
    private readonly SacredRandomSequence _random = new(unchecked((uint)Environment.TickCount));
    private readonly WorldSectorPopulationCommand _populationCommand;
    private uint _populationMilliseconds;
    private CancellationToken _populationToken;
    private readonly Sacred.Assets.GameBin.Balance.SacredPopulationBalance? _populationBalance;
    /// <summary>Gold defaults to 2 when absent; Engine supplies the actual first-contact connection setting.</summary>
    public uint NetworkSpeedSettings { get; init; } = 2;
    public uint RandomSeed { init => _random.Reset(value); }
    public SacredParticleQuality ParticleQuality { get; set; } = SacredParticleQuality.High;
    public GoldPlayerStatisticsState? InitialCharacterStatistics { get; init; }
    public SacredActorValuesLayout? InitialHeroFitValues { get; init; }
    public int SkippedCreatureEntries => _creaturePreflight.SkippedEntries;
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
        _populationBalance = scripts.PopulationBalance;
        _populationCommand = new(scripts.PopulationDefinitions, scripts.PopulationBalance);
        _creaturePreflight = new(replicas, index, _random);
        var triggers = new WorldParticipantSectorTriggers(replicas) { Staged = StageInitialTrigger };
        _context = new(new(), scripts.Functions, scripts.FunctionCode, true, _random.Next)
        {
            BeforeCommand = RequireSupportedEffect,
            LocalPlayerSlot = replicas.LocalPlayerSlot,
            HasActiveHero = true,
            WorldTriggers = triggers,
            EquipmentPools = scripts.EquipmentPoolArchive is { } pools ? new(pools) : new(),
            QueueSectorTriggerPatch = triggers.StagePatch
        };
        _scriptBanks = new(replicas, _context);
        _scriptBanks.Configure(scripts.Vectors.Span, scripts.Program.Definitions.Span);
        var callbacks = new WorldScriptSectorCallbacks(_context, new(_context, ExecuteWorldCommand));
        _initialization = new(replicas, callbacks, triggers, scripts.Regions, log);
        _entry = new(_context, callbacks, scripts.Regions, log);
        Environments = new ReadOnlyDictionary<ushort, WorldScriptSectorEnvironment>(_environments);
    }
    public IReadOnlyDictionary<ushort, WorldScriptSectorEnvironment> Environments { get; }
    public int InitializedSectors => _initialization.CompletedCallbacks;
    public int ExecutedPopulationCommands => _populationCommand.ExecutedCommands;
    public WorldParticipantCreatureRequest? PendingCreature => IsCurrentSession ? _creaturePreflight.Pending : null;
    public WorldParticipantRegionRequirement? PendingRegion => IsCurrentSession ? _initialization.PendingRegion ?? _entry.PendingRegion : null;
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
            ClearEndedSession();
            return;
        }
        _scriptBanks.ApplyPending();
        var queue = _replicas.SectorWork;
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
            if (work.ExecuteScripts || work.Entry.RequestsInitialization && !_initialization.CallbackCompleted)
                _scriptBanks.ImportVariables();
            if (!_index.TryGetSector(work.Entry.Sector, out var source))
                throw new InvalidDataException($"Sector {work.Entry.Sector} is absent from original KEYX data.");
            if (!_environments.TryGetValue(work.Entry.Sector, out var sector))
                _environments.Add(work.Entry.Sector, sector = new(source));
            if (work.Entry.RequestsInitialization && !_initialization.CallbackCompleted &&
                !_initialization.TryInitialize(sector, source.Environment.Region, _initCreatures, cancellationToken))
            {
                Status = _initialization.PendingRegion!.ToString();
                return;
            }
            if (!_initialization.TryPublish(_context, sector, _initCreatures, _population?.Publications))
            {
                Status = $"sector {source.Id} waiting for ordered Init grants, publication or terrain patches";
                return;
            }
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
            _initialization.Clear();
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

    private void ClearEndedSession()
    {
        _environments.Clear();
        _executing = null;
        _creaturePreflight.ClearPending();
        _initialization.Clear();
        _entry.Clear();
        Status = "session ended";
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
            _creaturePreflight.RequireSupportedFallback(_context, command, NetworkSpeedSettings);
            return;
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
            _initialization.StageCreature();
            return true;
        }
        if (command.Opcode == SacredScriptCreateCreature.Opcode && context.IsEnteringSector &&
            _initCreatures?.CanCreateEntered(command) == true)
        {
            _initCreatures.CreateEntered(context, command);
            return true;
        }
        if (command.Opcode == SacredScriptCreateCreature.Opcode) return _creaturePreflight.Pending is null;
        if (command.Opcode == SacredScriptCommandHeaderLayout.CreateObjectOpcode && _population is not null)
        {
            if (_initCreatures?.TryCreateEnteredObject(context, command) != true)
                _population.EnteredEffects.Stage(context, command, ParticleQuality);
            return true;
        }
        if (command.Opcode != SacredScriptPopulation.Opcode) return false;
        _populationCommand.Execute(context, command, NetworkSpeedSettings);
        return true;
    }

    private void StageInitialTrigger() => _initialization.StageTrigger();
}
