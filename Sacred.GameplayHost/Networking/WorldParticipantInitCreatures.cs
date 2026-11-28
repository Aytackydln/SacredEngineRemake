using System.Diagnostics;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.GameplayHost.Networking;

/// <summary>Runs the verified Init NPC constructor using the approved participant actor and shared grants.</summary>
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
    public bool HasPending => _commands.Count != 0;

    public bool CanRunEnteredCallback(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector)
    {
        if (!terrain.IsCurrentSession || !terrain.Sectors.ContainsKey(sector.Sector)) return false;
        var index = WorldScriptSectorEntryCallback.Select(context, sector, _ => null);
        if (index is not { } functionIndex || functionIndex >= context.Functions.Count) return true;
        var function = context.RequireFunction(functionIndex);
        // Reserve an upper bound for the flat callback before any RNG or script
        // state changes. Counts include skipped branches and authored equipment.
        var required = SacredCompiledScriptReader.Read(context.FunctionCode.Slice(function.Start, function.ByteLength))
            .Sum(command => command.Opcode switch
            {
                SacredScriptCreateCreature.Opcode => SacredScriptOperandReader.Read(command)
                    .Count(operand => operand.Kind == SacredScriptArgumentKind.TypeId),
                SacredScriptCommandHeaderLayout.CreateObjectOpcode => 1,
                _ => 0
            });
        return WaitForReferences(required);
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

    public bool Complete(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector, uint runtimeFlags)
    {
        if (_publishing)
        {
            if (!population.Publications.IsComplete) return false;
            _publishing = false;
        }
        if (_commands.Count == 0) return true;
        var required = _commands.Sum(work => SacredScriptOperandReader.Read(work.Command)
            .Count(operand => operand.Kind == SacredScriptArgumentKind.TypeId && operand.Integer is > 0));
        if (!WaitForReferences(required)) return false;
        _factory ??= CreateFactory();
        context.IsInitializingSector = true;
        context.CurrentSectorRuntimeFlags = runtimeFlags;
        try
        {
            foreach (var work in _commands)
            {
                context.CurrentSector = work.Environment;
                _factory.PreflightInitCreature(context, work.Command, required);
            }
            var start = _factory.Prepared.Count;
            foreach (var work in _commands)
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
        _commands.Clear();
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
            EnteredAutomaticLevelInputs = ReadLevels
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
        // This is the first admission pass before the local gameplay loop. The
        // constructor clears progress byte 28, and this profile excludes horses.
        return new(level, members, statistics.AutomaticLevelElapsedMilliseconds, 0, 0,
            true, true, environment.MonsterMinLevel, environment.MonsterMaxLevel);
    }
}
