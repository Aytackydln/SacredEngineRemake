using System.Diagnostics;
using Sacred.Assets.GameBin;
using Sacred.Assets.GameBin.Balance;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World.Networking;

namespace Sacred.GameplayHost.Networking;

/// <summary>Runs the sector NPC constructors for the approved participant using the session's shared grants.</summary>
internal sealed class WorldParticipantInitCreatures(WorldCreatureConstructionAssets assets, SacredSectorIndex index,
    GoldObjectReferencePool references, SacredRandomSequence random, SacredNetworkWorldBinding terrain,
    WorldParticipantAmbientPopulation population, GoldPlayerStatisticsState statistics, Action<string> log)
{
    private readonly List<(SacredScriptCommand Command, WorldScriptSectorEnvironment Environment)> _commands = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private WorldScriptCreatureWorld? _factory;
    private WorldScriptObjectWorld? _enteredObjects;
    private bool _publishing;
    private int _requestedAt = -1;
    private uint _automaticLevelElapsed = statistics.AutomaticLevelElapsedMilliseconds;
    public bool HasPending => _commands.Count != 0;
    public WorldActiveHeroEquipmentFit? EquipmentFit { get; init; }
    internal IEnumerable<GoldObjectBaseState> EnteredObjects =>
        (_factory?.EnteredObjects ?? []).Concat(_enteredObjects?.Objects.Select(obj => obj.BaseState) ?? []);

    internal void RetireEntered(WorldScriptExecutionContext context, ushort sector)
    {
        _factory?.RetireEnteredActors(context, sector);
        _enteredObjects?.RetireEnteredDoors(sector);
    }

    public void AdvanceGameplay(float deltaSeconds)
    {
        // Gold 0x60E64E..0x60E692 ticks this statistic only with a current,
        // unpaused hero in fight mode. 0x424AA3..0x424ADC truncates each tick.
        if (!terrain.IsCurrentSession || terrain.Replicas.Session.IsPaused == true ||
            !terrain.Replicas.Objects.TryGetValue(terrain.PlayerSlot, out var hero) ||
            hero.BaseState.Owner != terrain.PlayerSlot || hero.Creature?.IsInFightMode != true ||
            deltaSeconds <= 0 || !float.IsFinite(deltaSeconds)) return;
        const uint maximum = 0x7ffffffe;
        var milliseconds = deltaSeconds * 1000f;
        if ((double)milliseconds < unchecked(maximum - _automaticLevelElapsed))
            _automaticLevelElapsed = (uint)((double)_automaticLevelElapsed + milliseconds);
    }

    public bool CanRunEnteredCallback(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector,
        WorldSectorPopulationCommand populationCommand, uint setting)
    {
        if (!terrain.IsCurrentSession || !terrain.Sectors.ContainsKey(sector.Sector)) return false;
        var index = WorldScriptSectorEntryCallback.Select(context, sector, _ => null);
        if (index is not { } functionIndex || functionIndex >= context.Functions.Count) return true;
        var function = context.RequireFunction(functionIndex);
        // Reserve an upper bound for the flat callback before any RNG or script
        // state changes. Counts include skipped branches and authored equipment.
        var preview = sector.Snapshot();
        var required = 0;
        foreach (var command in SacredCompiledScriptReader.Read(context.FunctionCode.Slice(function.Start, function.ByteLength)))
        {
            if (WorldScriptSectorHandlers.HasLiteralMonsterParameters(command))
            {
                var (density, min, max) = WorldScriptSectorHandlers.ReadMonsterParameters(command, operand => operand.Integer!.Value);
                preview.SetMonsterParameters(density, min, max);
            }
            required += command.Opcode switch
            {
                SacredScriptCreateCreature.Opcode => SacredScriptOperandReader.Read(command)
                    .Count(operand => operand.Kind == SacredScriptArgumentKind.TypeId),
                SacredScriptCommandHeaderLayout.CreateObjectOpcode => 1,
                SacredScriptPopulation.Opcode => populationCommand.ReserveForEntry(command, setting, preview, () => _factory ??= CreateFactory()),
                _ => 0
            };
        }
        return WaitForReferences(required);
    }

    public void Fill(WorldScriptExecutionContext context, SacredScriptPopulation input, WorldPopulationWeights weights,
        SacredPopulationBalance balance, CancellationToken token)
    {
        _factory ??= CreateFactory();
        population.EnteredEffects.Publish();
        var messages = new List<GoldMessage>();
        _factory.FillPopulation(context, input, weights, balance, messages, token);
        foreach (var message in messages) population.Publications.Send(message, applyLocally: true);
    }

    public bool CanCreateEntered(SacredScriptCommand command) => SacredScriptOperandReader.Read(command).All(operand => operand.Kind is
        SacredScriptArgumentKind.NullTerminatedString or SacredScriptArgumentKind.TypeId or SacredScriptArgumentKind.Facing or
        SacredScriptArgumentKind.TilePosition or SacredScriptArgumentKind.WorldPosition or SacredScriptArgumentKind.CreatureTrader or
        SacredScriptArgumentKind.CreatureBehavior8 or SacredScriptArgumentKind.CreatureBehavior10 or
        SacredScriptArgumentKind.CreatureBehavior20 or SacredScriptArgumentKind.CreatureBehavior40 or
        SacredScriptArgumentKind.CreatureBehavior40Alias or SacredScriptArgumentKind.CreatureBehavior400 or
        SacredScriptArgumentKind.CreatureBehavior4000 or SacredScriptArgumentKind.CreatureNonAggressive or
        SacredScriptArgumentKind.CreatureNpcBehavior);

    public void CreateEntered(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        _factory ??= CreateFactory();
        var sector = context.CurrentSector ?? throw new InvalidOperationException("Entered NPC has no executing sector.");
        var start = _factory.Prepared.Count;
        var skipped = WorldScriptEnteredCreatureGate.CanSkip(context, command, context.LocalNetworkSpeedSettings!.Value,
            _factory.Resources, _factory.ResourceText);
        if (!skipped)
        {
            _ = references.PeekAvailable(population.EnteredEffects.Count + SacredScriptOperandReader.Read(command)
                .Count(operand => operand.Kind == SacredScriptArgumentKind.TypeId));
            _factory.PrepareEnteredCreature(context, command, sector);
            population.EnteredEffects.Publish();
        }
        _factory.Create(context, command);
        foreach (var prepared in _factory.Prepared.Skip(start))
            foreach (var message in prepared.Publications)
                population.Publications.Send(message, applyLocally: true);
    }

    public bool TryCreateEnteredDoor(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (!context.IsEnteringSector || !SacredScriptCreateObjectReader.TryReadLiteralPlacement(command, out var creation) ||
            !assets.Items.TryGetValue(creation.TypeId, out var descriptor) || descriptor.ModelDesc.Category != SacredItemCategory.Door)
            return false;
        RequireCurrent(context.CurrentSector ?? throw new InvalidOperationException("Entered Door has no executing sector."));
        _factory ??= CreateFactory();
        _enteredObjects ??= new(assets.ObjectTemplates.Value, references, index.CreateGrid(), context.WorldTriggers!, terrain.PlayerSlot,
            population.AllocationCounter, hasActiveHero: true) { Creatures = _factory };
        _ = references.PeekAvailable(population.EnteredEffects.Count + 1);
        if (!_enteredObjects.TryCreateParticipantDoor(context, command, population.EnteredEffects.Publish)) return false;
        var created = _enteredObjects.Objects[^1];
        foreach (var message in created.EnteredPublications)
            population.Publications.Send(message, applyLocally: true);
        log($"Network sector Enter Door: ref {created.BaseState.ObjectReference}, trigger {created.BaseState.TriggerReference}, sector {created.BaseState.Sector}.");
        return true;
    }

    public bool TryCreateFixedEnteredEffect(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (!context.IsEnteringSector || !SacredScriptCreateObjectReader.TryReadLiteralPlacement(command, out var creation) ||
            !assets.Items.TryGetValue(creation.TypeId, out var descriptor) || descriptor.ModelDesc.Category != SacredItemCategory.Effect)
            return false;
        var sector = context.CurrentSector ?? throw new InvalidOperationException("Entered Effect has no executing sector.");
        RequireCurrent(sector);
        _factory ??= CreateFactory();
        if (_factory.Effects is not { } effects || !effects.IsFixedEnteredEffect(creation.TypeId)) return false;
        if (creation.WorldPosition is not { } position ||
            _factory.Terrain!.GetPopulationTile(context, SacredWorldCoordinates.WorldToTile(position.X),
                SacredWorldCoordinates.WorldToTile(position.Y)) is null)
            throw new InvalidDataException("Entered fixed Effect requires its original terrain cell.");
        _ = references.PeekAvailable(population.EnteredEffects.Count + 1);
        population.EnteredEffects.Publish();
        effects.CreateEntered(context, command, _factory);
        population.Publications.Send(effects.Created[^1].Publication, applyLocally: true);
        return true;
    }

    public void Stage(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (SacredScriptOperandReader.Read(command).Any(operand => operand.Kind is not
            (SacredScriptArgumentKind.NullTerminatedString or SacredScriptArgumentKind.TypeId or
             SacredScriptArgumentKind.CreatureBehavior1 or SacredScriptArgumentKind.CreatureAggressive or
             SacredScriptArgumentKind.TilePosition or SacredScriptArgumentKind.WorldPosition)))
            throw new NotSupportedException("Participant Init NPC requires the compared literal aggressive profile.");
        var environment = context.CurrentSector ?? throw new InvalidOperationException("Init NPC has no executing sector.");
        _commands.Add((command, environment.Snapshot()));
    }

    public bool CompleteBatch(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector, uint runtimeFlags, int count)
    {
        if (_publishing)
        {
            if (!population.Publications.IsComplete) return false;
            _publishing = false;
            return true;
        }
        var commands = _commands.GetRange(0, count);
        var required = commands.Sum(work => SacredScriptOperandReader.Read(work.Command)
            .Count(operand => operand.Kind == SacredScriptArgumentKind.TypeId && operand.Integer is > 0));
        if (!WaitForReferences(required)) return false;
        _factory ??= CreateFactory();
        context.IsInitializingSector = true;
        context.CurrentSectorRuntimeFlags = runtimeFlags;
        try
        {
            foreach (var work in commands)
            {
                context.CurrentSector = work.Environment;
                _factory.PreflightInitCreature(context, work.Command, required);
            }
            var start = _factory.Prepared.Count;
            foreach (var work in commands)
            {
                context.CurrentSector = work.Environment;
                _factory.Create(context, work.Command);
            }
            foreach (var prepared in _factory.Prepared.Skip(start))
                foreach (var message in prepared.Publications)
                    population.Publications.Send(message, applyLocally: true);
            log($"Network sector Init NPCs: sector {sector.Sector}, {_factory.Prepared.Count - start} constructed and queued for publication.");
        }
        finally
        {
            context.CurrentSector = null;
            context.IsInitializingSector = false;
            context.CurrentSectorRuntimeFlags = null;
        }
        _commands.RemoveRange(0, count);
        _publishing = true;
        return false;
    }

    private bool WaitForReferences(int required)
    {
        if (references.Available >= required) return true;
        if (_requestedAt != references.Issued)
        {
            _requestedAt = references.Issued;
            population.Publications.Send(GoldReferenceCodec.CreateRequest(1000, terrain.PlayerSlot));
        }
        _ = population.Publications.IsComplete;
        return false;
    }

    private WorldScriptCreatureWorld CreateFactory()
    {
        var replicas = terrain.Replicas;
        if (replicas.Session.GameFlags is null) throw new InvalidDataException("Participant NPC construction requires the actual difficulty.");
        var runtime = new WorldScriptCreatureRuntime(terrain.PlayerSlot, replicas.Session.Difficulty, false, null,
            () => unchecked((uint)_clock.ElapsedMilliseconds))
        {
            EnteredPlayerCount = () => replicas.Session.Lobby.Control.Roster.NativePlayerCount,
            RequireParticipantInitialization = RequireCurrent,
            AutomaticLevelInputs = _ => throw new InvalidOperationException("Participant NPC generation requires the current Init callback."),
            EnteredAutomaticLevelInputs = ReadLevels,
            EffectProjection = WorldStartupEffectProjection.ComparedGold,
            ActiveHeroEquipmentFit = () => EquipmentFit?.Read() is { } values ? (terrain.LocalHero.BaseState.ObjectType, values) : null
        };
        return new(WorldScriptCreatureAssets.Load(assets.Installation, assets.ObjectTemplates.Value, index),
            references, population.AllocationCounter, runtime, random, log);
    }

    private void RequireCurrent(WorldScriptSectorEnvironment sector)
    {
        if (!terrain.IsCurrentSession || terrain.LocalHero.Creature is null || terrain.LocalHero.Values is null ||
            terrain.LocalHero.BaseState.Owner != terrain.PlayerSlot || !terrain.Sectors.ContainsKey(sector.Sector))
            throw new InvalidOperationException("Participant startup NPC requires its admitted actor and confirmed sector.");
    }

    private WorldCreatureAutomaticLevelInputs ReadLevels(WorldScriptSectorEnvironment sector)
    {
        RequireCurrent(sector);
        var replicas = terrain.Replicas;
        var teams = replicas.Session.Teams;
        var team = teams.GetTeam(terrain.PlayerSlot);
        var members = team == 0 ? [] : Enumerable.Range(1, 16).Where(slot => teams.GetTeam((uint)slot) == team)
            .Select(slot => replicas.Objects.GetValueOrDefault((uint)slot)?.Values?.Level).ToArray();
        var level = terrain.LocalHero.Values!.Level;
        var environment = sector.Value;
        // The participant starts with the constructor's cleared progress byte.
        // The compared Init and Enter profiles exclude horses.
        return new(level, members, _automaticLevelElapsed, 0, 0,
            true, true, environment.MonsterMinLevel, environment.MonsterMaxLevel);
    }
}
