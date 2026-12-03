using System.Numerics;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.GameRes;
using Sacred.Core.Pak.Items;
using Sacred.Core.World.Sector;
using Sacred.Core.World.Stairs;
using Sacred.GameplayHost.World;
using Sacred.World.Objects;
using static Sacred.Core.GameBin.Scripts.SacredScriptExecutionOpcodes;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Local quest progression for supported authored callbacks. Effects are staged together
/// so an unimplemented instruction cannot publish half of a quest transition.</summary>
internal sealed class OfflineQuestSession
{
    private readonly GameResStore _resources;
    private readonly Func<uint, ItemsPakEntry?> _getItem;
    private readonly ReadOnlyMemory<byte> _code;
    private readonly IReadOnlyList<SacredScriptFunction> _functions;
    private readonly Dictionary<string, int> _functionNames = new(WorldScriptNameComparer.Instance);
    private readonly Action<string> _log;
    private readonly WorldDoorStateLayer _doorState;
    private readonly WorldObjectScriptIndex _authored;
    private readonly WorldDoorDefinition[] _doors;
    private OfflineQuestState _state;
    private int _remaining;

    public long Revision { get; private set; }
    public string Status { get; private set; } = "offline quest session initialized";

    public OfflineQuestSession(SacredCampaignProgram program, GameResStore resources, Func<uint, ItemsPakEntry?> getItem,
        WorldObjectScriptIndex authored, WorldDoorStateLayer doorState, Action<string> log)
    {
        (_resources, _getItem, _log) = (resources, getItem, log);
        (_authored, _doorState) = (authored, doorState);
        _doors = authored.InitialDoors.ToArray();
        _code = program.FunctionCode;
        _functions = program.Functions;
        for (var index = 1; index < _functions.Count; index++)
            if (unchecked((byte)_functions[index].Deleted) == 0) _functionNames.TryAdd(_functions[index].Name, index);
        _state = new(new(program.Quests));
        foreach (var position in program.Positions)
            _state.Positions.TryAdd(position.Name, position);
        Initialize(program.StartupCode);
    }

    public IEnumerable<OfflineQuestSpawn> Spawns(SectorCoord sector) =>
        _state.Spawns.Values.Where(spawn => spawn.Sector == sector && !_state.Retired.Contains(spawn.Reference));

    public bool IsRetired(uint reference) => _state.Retired.Contains(reference);

    public bool IsTarget(GameplayWorldObject obj) => obj.Placement.ScriptName is { } name &&
        _state.Targets.Any(pair => CurrentEntry(pair.Key) >= 0 && WorldScriptNameComparer.Instance.Equals(pair.Value, name));

    public Vector2? MainTarget(IEnumerable<GameplayWorldObject> objects)
    {
        var journal = _state.Quests.Journal;
        var index = journal.GetIndex(0, other: false);
        if ((uint)index >= journal.Count || journal.ReadWord(index, SacredScriptJournalLayout.StateOffset) != SacredScriptJournalLayout.InProgressState)
            return null;
        var number = unchecked((int)journal.ReadWord(index, SacredScriptJournalLayout.QuestNumberOffset));
        if (_state.Targets.TryGetValue(number, out var name))
        {
            foreach (var obj in objects)
                if (WorldScriptNameComparer.Instance.Equals(obj.Placement.ScriptName ?? "", name))
                    return new Vector2(obj.Position.X, obj.Position.Y);
            foreach (var spawn in _state.Spawns.Values)
                if (!_state.Retired.Contains(spawn.Reference) &&
                    WorldScriptNameComparer.Instance.Equals(spawn.Placement.ScriptName ?? "", name))
                    return spawn.Placement.PreciseWorldPosition ?? new Vector2(spawn.Placement.WorldX + .5f, spawn.Placement.WorldY + .5f);
            return _authored.FindNamedPlacement(name) is { } authored &&
                !_state.Retired.Contains(0x80000000u | authored.ScriptOffset)
                ? authored.PreciseWorldPosition ?? new Vector2(authored.WorldX + .5f, authored.WorldY + .5f) : null;
        }
        var x = journal.ReadWord(index, SacredScriptJournalLayout.TargetXOffset);
        var y = journal.ReadWord(index, SacredScriptJournalLayout.TargetYOffset);
        return (x != 0 || y != 0) && x <= int.MaxValue && y <= int.MaxValue ? new Vector2(x, y) : null;
    }

    public string Describe(int number)
    {
        var slot = _state.Quests.FindNumber(number);
        if (slot <= 0) return $"Quest {number} is absent from the campaign.";
        var quest = _state.Quests.Get(slot);
        var journal = _state.Quests.Journal.FindQuest(number);
        var target = _state.Targets.GetValueOrDefault(number);
        return $"Quest {number} {quest.Name}, flags 0x{quest.Flags:X}, journal {journal}, " +
            $"target {target ?? "none"}, world objects {_state.Spawns.Values.Count(spawn => spawn.Quest == number && !IsRetired(spawn.Reference))}.";
    }

    public bool InvokeObjectCallback(string callback, IEnumerable<GameplayWorldObject> objects)
    {
        if (!_functionNames.TryGetValue(callback, out var function))
        {
            Status = $"Quest callback {callback} is absent from FunkCode.bin.";
            return false;
        }
        return Commit(state => Invoke(state, function, objects, 0), callback);
    }

    public bool Enter(int number, IEnumerable<GameplayWorldObject> objects) =>
        Commit(state =>
        {
            var slot = state.Quests.FindNumber(number);
            if (slot <= 0) throw new InvalidDataException($"No quest {number} in the campaign.");
            state.Quests.ClearScratch();
            state.Quests.Activate(slot, index => Invoke(state, index, objects, 0));
            Trigger(state, slot, objects, 0);
        }, $"quest {number}");

    private int CurrentEntry(int number)
    {
        var journal = _state.Quests.Journal;
        var index = journal.FindQuest(number);
        return index >= 0 && journal.ReadWord(index, SacredScriptJournalLayout.StateOffset) == SacredScriptJournalLayout.InProgressState ? index : -1;
    }

    private void Initialize(ReadOnlyMemory<byte> startup)
    {
        var rejected = 0;
        string? firstRejection = null;
        foreach (var command in SacredGameplayWorldFactory.ReadTopLevelCommands(startup, 0))
        {
            if (command.Opcode is DefinePosition or SetVariable or DefineVariable or SetVariableBits or ClearVariableBits)
            {
                try { ApplyLiteral(_state, command); }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException) { }
            }
            else if (command.Opcode is ActivateQuest or TriggerQuest &&
                !Commit(state => Execute(state, command, null, [], 0), $"StartCode +0x{command.FileOffset:X}", report: false))
            {
                rejected++;
                firstRejection ??= Status;
            }
        }
        _log($"Offline quests loaded: {_state.Quests.Journal.Count} journal entries, {_state.Spawns.Count} quest placements, " +
            $"{rejected} unsupported startup quest commands. {firstRejection}");
    }

    private bool Commit(Action<OfflineQuestState> execute, string caller, bool report = true)
    {
        var staged = _state.Copy();
        _remaining = 8192;
        try { execute(staged); }
        catch (Exception error) when (error is NotSupportedException or InvalidDataException)
        {
            Status = $"{caller}: {error.Message}";
            if (report) _log(Status);
            return false;
        }
        _state = staged;
        foreach (var (reference, state) in staged.DoorChanges)
            _doorState.ApplyReceivedState(reference, state.Open, state.Locked);
        staged.DoorChanges.Clear();
        Revision++;
        Status = $"{caller} applied";
        if (report) _log("Offline quest: " + Status);
        return true;
    }

    private bool Invoke(OfflineQuestState state, int index, IEnumerable<GameplayWorldObject> objects, int depth)
    {
        if (index <= 0 || index >= _functions.Count) return false;
        if (depth >= 64) throw new InvalidDataException("Quest call depth exceeded.");
        var function = _functions[index];
        if (unchecked((byte)function.Deleted) != 0 || function.Quest >= 0 && !state.Quests.IsActive(function.Quest)) return false;
        var code = _code.Slice(function.Start, function.ByteLength);
        foreach (var command in SacredScriptControlFlowReader.Read(code, instruction =>
                     SacredScriptConditionReader.Evaluate(instruction, multiplayer: false, state.Variables.Find)
                     ?? throw new NotSupportedException($"{function.Name} has unsupported IF at +0x{function.Start + instruction.FileOffset:X}.")))
        {
            var instruction = command with { FileOffset = command.FileOffset + function.Start };
            if (!Execute(state, instruction, function.Quest >= 0 ? function.Quest : null, objects, depth + 1)) return false;
        }
        return true;
    }

    private bool Execute(OfflineQuestState state, SacredScriptCommand command, int? scope,
        IEnumerable<GameplayWorldObject> objects, int depth)
    {
        if (--_remaining <= 0) throw new InvalidDataException("Quest instruction limit exceeded.");
        if (ApplyLiteral(state, command) || command.Opcode == SacredScriptControlOpcodes.Nop) return true;
        if (command.Opcode is SacredScriptDoorOpcodes.SetObjectState or SacredScriptDoorOpcodes.SetTriggerState)
        {
            ApplyDoorChange(state, command);
            return true;
        }
        var args = SacredScriptOperandReader.Read(command);
        switch (command.Opcode)
        {
            case ActivateQuest:
                state.Quests.Execute(command, startup: true, index => Invoke(state, index, objects, depth));
                break;
            case TriggerQuest:
                var numberArg = args.LastOrDefault(arg => arg.Kind == SacredScriptArgumentKind.Integer);
                var nameArg = args.LastOrDefault(arg => arg.Kind == SacredScriptArgumentKind.NullTerminatedString);
                if (args.Any(arg => arg.Kind is not (SacredScriptArgumentKind.Integer or SacredScriptArgumentKind.NullTerminatedString)) ||
                    numberArg.Kind == SacredScriptArgumentKind.Integer && numberArg.Integer is null)
                    throw new NotSupportedException("TriggerQuest requires a literal number or name.");
                var triggerSlot = numberArg.Integer is { } selected ? state.Quests.FindNumber(selected) : -1;
                if (triggerSlot <= 0 && nameArg.Text is { Length: > 0 })
                    triggerSlot = SelectQuests(state.Quests, [nameArg]).FirstOrDefault();
                if (triggerSlot > 0) Trigger(state, triggerSlot, objects, depth);
                break;
            case QuestDone or QuestNotDone or QuestInProgress or QuestNotInProgress:
                var flag = command.Opcode is QuestDone or QuestNotDone ? SacredScriptQuestLayout.SolvedFlag : SacredScriptQuestLayout.TriggeredFlag;
                var expect = command.Opcode is QuestDone or QuestInProgress;
                return SelectQuests(state.Quests, args).All(slot => ((state.Quests.Get(slot).Flags & flag) != 0) == expect);
            case FinishQuest or LoseQuest:
                var slots = SelectQuests(state.Quests, args).ToArray();
                if (slots.Length == 0 && scope is { } number && state.Quests.FindNumber(number) is > 0 and var scoped) slots = [scoped];
                foreach (var slot in slots) Finish(state, slot, command.Opcode == FinishQuest, objects, depth);
                break;
            case SacredScriptCreateCreature.Opcode or SacredScriptCommandHeaderLayout.CreateObjectOpcode:
                if (args.Any(arg => arg.Kind is SacredScriptArgumentKind.ObjectDeliveryFlag1 or SacredScriptArgumentKind.ObjectDeliveryFlag2))
                    throw new NotSupportedException($"CreateObj at +0x{command.FileOffset:X} needs the quest-item inventory delivery path.");
                var placement = WorldQuestPlacementReader.Read(command, _getItem, state.Positions);
                var spawn = new OfflineQuestSpawn(placement, scope);
                if (!state.Spawns.TryAdd(spawn.Reference, spawn))
                    throw new NotSupportedException("Repeated quest spawn needs a new world object lifetime.");
                break;
            case DeleteCreature:
                var name = LiteralName(args);
                var owned = state.Spawns.Values.FirstOrDefault(spawn => WorldScriptNameComparer.Instance.Equals(spawn.Placement.ScriptName ?? "", name));
                var existing = objects.FirstOrDefault(obj => WorldScriptNameComparer.Instance.Equals(obj.Placement.ScriptName ?? "", name));
                if (owned is not null) state.Retired.Add(owned.Reference);
                else if (existing is not null) state.Retired.Add(existing.Reference);
                else if (_authored.FindNamedPlacement(name) is { } authored) state.Retired.Add(0x80000000u | authored.ScriptOffset);
                else throw new NotSupportedException($"DelNPC cannot resolve '{name}' in the local world.");
                break;
            case CallFunction:
                var callable = LiteralName(args);
                if (!_functionNames.TryGetValue(callable, out var function)) throw new NotSupportedException($"Unknown quest callback '{callable}'.");
                Invoke(state, function, objects, depth);
                break;
            case QuestBook when args is [{ Integer: { } book }, { Integer: { } mode }, { Text: { } resource }]:
                state.Quests.Journal.UpdateBook(book, mode, WorldScriptResourceReference.Resolve(resource, _resources));
                break;
            case SetQuestInformation when scope is { } infoQuest && args.All(arg => arg.Integer is not null):
                var journal = state.Quests.Journal.FindQuest(infoQuest);
                var info = args.LastOrDefault().Integer ?? -1;
                if (journal >= 0)
                    state.Quests.Journal.WriteWord(journal, SacredScriptJournalLayout.Native16CWordOffset, unchecked((uint)info));
                break;
            case QuestCompassPosition when args.Count is 2 or 3 && args.All(a => a.Integer is >= 0):
                var quest = args.Count == 3 ? args[2].Integer : scope;
                if (quest is null || state.Quests.Journal.FindQuest(quest.Value) < 0 || state.Targets.ContainsKey(quest.Value))
                    throw new NotSupportedException("Quest compass coordinates require an existing literal journal target.");
                WorldScriptQuestCompass.ApplyLiteral(state.Quests, quest.Value, (uint)args[0].Integer!.Value,
                    (uint)args[1].Integer!.Value, SacredScriptJournalLayout.DefaultTargetRadius, 1, _ => { });
                break;
            case QuestCompassObject:
                SetObjectTarget(state, args, scope);
                break;
            default:
                throw new NotSupportedException($"Unsupported quest command {SacredScriptOpcodeNames.GetName(command.Opcode)} at +0x{command.FileOffset:X}.");
        }
        return true;
    }

    private void Trigger(OfflineQuestState state, int slot, IEnumerable<GameplayWorldObject> objects, int depth)
    {
        var quest = state.Quests.Get(slot);
        if ((quest.Flags & SacredScriptQuestLayout.ActiveFlag) == 0) return;
        var callback = quest.ActivationFunction;
        if (callback == 0)
        {
            callback = _functionNames.GetValueOrDefault($"QIS_Trigger{quest.Number}", -1);
            state.Quests.WriteWord(slot, SacredScriptQuestLayout.ActivationFunctionOffset, unchecked((uint)callback));
        }
        if (!Invoke(state, callback, objects, depth)) return;
        if ((quest.Flags & SacredScriptQuestLayout.TriggeredFlag) == 0)
        {
            state.Quests.Journal.AppendTriggerEntry(quest.Number, 1);
            state.Quests.WriteWord(slot, SacredScriptQuestLayout.FlagsOffset, state.Quests.Get(slot).Flags | SacredScriptQuestLayout.TriggeredFlag);
            Invoke(state, quest.EnterFunction, objects, depth);
        }
        state.Quests.ClearScratch();
    }

    private void Finish(OfflineQuestState state, int slot, bool won, IEnumerable<GameplayWorldObject> objects, int depth)
    {
        var quest = state.Quests.Get(slot);
        if ((quest.Flags & (SacredScriptQuestLayout.TriggeredFlag | SacredScriptQuestLayout.SolvedFlag)) == SacredScriptQuestLayout.TriggeredFlag)
        {
            Invoke(state, won ? quest.SuccessFunction : quest.FailureFunction, objects, depth);
            var flags = state.Quests.Get(slot).Flags;
            state.Quests.WriteWord(slot, SacredScriptQuestLayout.FlagsOffset,
                (flags & ~SacredScriptQuestLayout.TriggeredFlag) | SacredScriptQuestLayout.SolvedFlag);
        }
        var journal = state.Quests.Journal.FindQuest(quest.Number);
        if (journal >= 0) state.Quests.Journal.WriteWord(journal, SacredScriptJournalLayout.StateOffset,
            won ? SacredScriptJournalLayout.SucceededState : SacredScriptJournalLayout.FailedState);
        state.Targets.Remove(quest.Number);
    }

    private void ApplyDoorChange(OfflineQuestState state, SacredScriptCommand command)
    {
        if (SacredScriptDoorArguments.Read(command) is not { Name: { Length: > 0 } name } change ||
            (change.Open is null && change.Locked is null))
            throw new NotSupportedException($"Quest door change needs literal open or lock operands at +0x{command.FileOffset:X}.");
        var target = _doors.FirstOrDefault(door => WorldScriptNameComparer.Instance.Equals(name,
            command.Opcode == SacredScriptDoorOpcodes.SetObjectState ? door.ObjectName : door.TriggerName));
        if (target is null) throw new NotSupportedException($"Quest door state has no authored target '{name}'.");
        var (open, locked) = state.DoorChanges.GetValueOrDefault(target.Id,
            (_doorState.IsOpen(target.Id), _doorState.IsLocked(target.Id)));
        state.DoorChanges[target.Id] = (change.Open ?? open, change.Locked ?? locked);
    }

    private static void SetObjectTarget(OfflineQuestState state, IReadOnlyList<SacredScriptOperand> args, int? scope)
    {
        var name = args.FirstOrDefault(arg => arg.Kind == SacredScriptArgumentKind.NullTerminatedString).Text;
        var quest = args.LastOrDefault(arg => arg.Kind == SacredScriptArgumentKind.Integer).Integer ?? scope;
        if (name is null || args.Count is < 1 or > 2 || name.Contains('$') || name.Contains('+') ||
            (args.Count == 2 && args.All(arg => arg.Integer is null)) || quest is null ||
            state.Quests.Journal.FindQuest(quest.Value) is not (>= 0 and var journal))
            throw new NotSupportedException("Quest object compass requires a literal object name and an existing journal entry.");
        state.Targets[quest.Value] = name;
        state.Quests.Journal.WriteWord(journal, SacredScriptJournalLayout.TargetRadiusOffset, SacredScriptJournalLayout.DefaultTargetRadius);
    }

    private static IEnumerable<int> SelectQuests(WorldScriptQuests quests, IReadOnlyList<SacredScriptOperand> args)
    {
        foreach (var operand in args)
        {
            var slot = operand.Kind switch
            {
                SacredScriptArgumentKind.Integer when operand.Integer is { } number => quests.FindNumber(number),
                SacredScriptArgumentKind.NullTerminatedString when operand.Text is { Length: > 0 } name =>
                    Enumerable.Range(1, quests.Count - 1).FirstOrDefault(index => WorldScriptNameComparer.Instance.Equals(quests.Get(index).Name, name)),
                _ => throw new NotSupportedException("Quest selector requires an original literal number or name.")
            };
            if (slot > 0) yield return slot;
        }
    }

    private static bool ApplyLiteral(OfflineQuestState state, SacredScriptCommand command)
    {
        if (command.Opcode is not (DefinePosition or SetVariable or DefineVariable or SetVariableBits or ClearVariableBits)) return false;
        var args = SacredScriptOperandReader.Read(command);
        if (args.Count < 2 || args[0].Kind != SacredScriptArgumentKind.NullTerminatedString ||
            args[0].Text is not { Length: > 0 } name || name.Contains('$') || name.Contains('+') || name.Contains(':') ||
            string.Equals(name, "HeroQBit", StringComparison.OrdinalIgnoreCase) || args.Skip(1).Any(arg => arg.Integer is null))
            throw new NotSupportedException($"Unsupported literal quest variable or position at +0x{command.FileOffset:X}.");
        var values = args.Skip(1).Select(arg => arg.Integer!.Value).ToArray();
        switch (command.Opcode)
        {
            case DefinePosition when values.Length is >= 2 and <= 4:
                if (values[0] != -1 && values[1] != -1)
                    state.Positions[name] = new(name, values[0], values[1], values.ElementAtOrDefault(2))
                    { SurfaceLevel = Math.Max(0, values.ElementAtOrDefault(3)) };
                return true;
            case SetVariable or DefineVariable when values.Length == 1:
                state.Variables.Set(name, values[0]);
                return true;
            case SetVariableBits or ClearVariableBits when values.All(bit => bit is >= 0 and <= 31):
                var current = state.Variables.Find(name);
                var mask = values.Aggregate(0, (word, bit) => word | 1 << bit);
                if (command.Opcode == SetVariableBits) state.Variables.Set(name, current.GetValueOrDefault() | mask);
                else if (current is { } word) state.Variables.Set(name, word & ~mask);
                return true;
            default: throw new NotSupportedException($"Unsupported literal quest operands at +0x{command.FileOffset:X}.");
        }
    }

    private static string LiteralName(IReadOnlyList<SacredScriptOperand> args) =>
        args is [{ Kind: SacredScriptArgumentKind.NullTerminatedString, Text: { Length: > 0 } name }]
            ? name : throw new NotSupportedException("Quest effect requires a literal object or function name.");
}
