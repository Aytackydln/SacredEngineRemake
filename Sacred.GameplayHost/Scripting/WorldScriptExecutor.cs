using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Executes native flat branch order against changing state. A missing world handler
/// stops the run; enumerated commands and registered callbacks are never counted as executed effects.</summary>
public sealed partial class WorldScriptExecutor
{
    private readonly WorldScriptExecutionContext _context;
    private readonly Func<WorldScriptExecutionContext, SacredScriptCommand, bool>? _worldHandler;
    private readonly List<string> _calls = [];
    private WorldScriptFunctionFrame? _functionFrame;
    private int _remaining;
    internal Action? AfterCommand { get; init; }
    public WorldScriptExecutor(WorldScriptExecutionContext context,
        Func<WorldScriptExecutionContext, SacredScriptCommand, bool>? worldHandler = null, int instructionBudget = 1_000_000)
    {
        if (instructionBudget <= 0) throw new ArgumentOutOfRangeException(nameof(instructionBudget));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _worldHandler = worldHandler;
        _remaining = instructionBudget;
    }

    public void ExecuteStartup(ReadOnlyMemory<byte> code, CancellationToken cancellationToken = default)
    {
        RequireValid();
        if (_context.StartupCompleted) throw new InvalidOperationException("Startup already executed for this context.");
        _context.IsExecutingStartup = true;
        try
        {
            Execute("StartCode.bin", code, 0, cancellationToken);
            if (_context.EquipmentPoolReload is { } pools) _context.EquipmentPools.Reload(pools);
            _context.StartupCompleted = true;
        }
        finally { _context.IsExecutingStartup = false; }
    }

    public void Invoke(int functionIndex, CancellationToken cancellationToken = default)
    {
        RequireValid();
        if (cancellationToken.IsCancellationRequested)
        {
            _context.IsInvalidated = true;
            cancellationToken.ThrowIfCancellationRequested();
        }
        if (functionIndex == 0) return;
        var previousFrame = _functionFrame;
        var frame = new WorldScriptFunctionFrame(_context.CurrentFunctionQuest);
        _functionFrame = frame;
        var firstEntry = true;
        try
        {
            while (true)
            {
                var function = _context.RequireFunction(functionIndex);
                // Restart reloads the definition, then checks deleted and quest gates.
                // It enters after the name-prefix checks at Gold 0x46BC21.
                if (unchecked((byte)function.Deleted) != 0) return;
                if (firstEntry && WorldScriptFunctionEntryPolicy.IsExcluded(function.Name)) return;
                if (function.Quest >= 0)
                {
                    var active = _context.QuestActive?.Invoke(function.Quest) ?? _context.Quests?.IsActive(function.Quest);
                    if (active is null) throw new InvalidDataException($"Function '{function.Name}' requires active quest state for {function.Quest}.");
                    if (!active.Value) return;
                }
                if (_calls.Count >= 128) throw new InvalidDataException("Script call depth exceeds the managed execution limit.");
                _context.CurrentFunctionQuest = function.Quest;
                _calls.Add(function.Name);
                try { Execute("FunkCode.bin", _context.FunctionCode.Slice(function.Start, function.ByteLength), function.Start, cancellationToken); }
                finally { _calls.RemoveAt(_calls.Count - 1); }
                if (!frame.RestartRequested) return;
                frame.RestartRequested = false;
                // Native reuses the same saved-quest local on restart. Even a
                // failed restart gate leaves the previous function quest active.
                frame.RestoreQuest = _context.CurrentFunctionQuest;
                firstEntry = false;
            }
        }
        finally
        {
            _context.CurrentFunctionQuest = frame.RestoreQuest;
            _functionFrame = previousFrame;
        }
    }

    /// <summary>Compared creature-caller scope for supported campaign handler
    /// profiles. Other commands/predicates fail before dispatch.
    /// This does not bind an active hero or complete post-startup readiness.</summary>
    public void InvokeAssociatedCreature(int functionIndex, uint creatureReference, CancellationToken cancellationToken = default)
    {
        RequireValid();
        if (creatureReference is 0 or >= Sacred.Network.Gameplay.GoldReferenceCodec.ReferenceLimit)
            throw new ArgumentOutOfRangeException(nameof(creatureReference));
        var previous = _context.AssociatedCreatureReference;
        _context.AssociatedCreatureReference = creatureReference;
        try { Invoke(functionIndex, cancellationToken); }
        finally { _context.AssociatedCreatureReference = previous; }
    }

    /// <summary>Native region initialization supplies a null associated actor.
    /// Retains ordinary callback notification behavior after completed startup.</summary>
    public void InvokeRegion(int functionIndex, CancellationToken cancellationToken = default)
    {
        RequireValid();
        if (!_context.StartupCompleted || _context.AssociatedCreatureReference != 0)
            throw new InvalidOperationException("Region callbacks require completed startup and the native null actor scope.");
        var previous = _context.IsInitializingRegion;
        _context.IsInitializingRegion = true;
        try { Invoke(functionIndex, cancellationToken); }
        finally { _context.IsInitializingRegion = previous; }
    }

    /// <summary>Sector/region callback lookup permits absent names. A present function still
    /// executes normally and fails on unresolved world effects, predicates or quest state.</summary>
    public bool InvokeOptional(string name, CancellationToken cancellationToken = default)
    {
        RequireValid();
        ArgumentNullException.ThrowIfNull(name);
        if (cancellationToken.IsCancellationRequested)
        {
            _context.IsInvalidated = true;
            cancellationToken.ThrowIfCancellationRequested();
        }
        var index = WorldScriptFunctionLookup.FindFirst(_context.Functions, name);
        if (index < 0) return false;
        Invoke(index, cancellationToken);
        return true;
    }

    private void Execute(string script, ReadOnlyMemory<byte> code, int fileOffset, CancellationToken cancellationToken)
    {
        var previousCallerIndex = _context.VariableCallerIndex;
        var previousCallerStopsImmediately = _context.VariableCallerStopsImmediately;
        _context.VariableCallerIndex = null;
        SacredScriptCommand current = new(fileOffset, code.Length >= 4 ? code[..4] : code);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var relative in SacredScriptControlFlowReader.Read(code, Predicate))
            {
                current = relative with { FileOffset = fileOffset + relative.FileOffset };
                CheckBudget();
                WorldScriptAssociatedCreatureCommands.RequireSupported(_context, current);
                if (!WorldScriptVariableCallerEffects.Preserves(_context, current))
                    _context.VariableCallerIndex = null;
                Trace(current, false);
                _context.BeforeCommand?.Invoke(current);
                if (current.Opcode == SacredScriptExecutionOpcodes.RestartFunction && script == "FunkCode.bin")
                {
                    _context.Record(current.Opcode);
                    (_functionFrame ?? throw new InvalidDataException("Restart requires a function dispatcher frame.")).RestartRequested = true;
                    return;
                }
                Dispatch(current, cancellationToken);
                _context.Record(current.Opcode);
                AfterCommand?.Invoke();
            }
        }
        catch (OperationCanceledException) { _context.IsInvalidated = true; throw; }
        catch (WorldScriptExecutionFailure) { throw; }
        catch (Exception error)
        {
            _context.IsInvalidated = true;
            var opcode = current.Bytes.Length >= 2 ? current : new(current.FileOffset, new byte[4]);
            _context.Failure = new(script, opcode, _calls, error);
            throw _context.Failure;
        }
        finally
        {
            _context.VariableCallerIndex = previousCallerIndex;
            _context.VariableCallerStopsImmediately = previousCallerStopsImmediately;
        }

        bool Predicate(SacredScriptCommand relative)
        {
            current = relative with { FileOffset = fileOffset + relative.FileOffset };
            CheckBudget();
            WorldScriptAssociatedCreatureCommands.RequireSupported(_context, current);
            _context.VariableCallerIndex = null;
            Trace(current, true);
            var value = SacredScriptConditionReader.Evaluate(current, _context.Multiplayer, _context.Variables.Find) ??
                WorldScriptHeroPredicates.Evaluate(_context,current);
            if (value is null) throw new InvalidDataException("Unresolved predicate; a branch cannot be chosen.");
            _context.Record(current.Opcode);
            return value.Value;
        }
        void CheckBudget()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (--_remaining < 0) throw new InvalidDataException("Script instruction budget exhausted.");
        }
        void Trace(SacredScriptCommand command, bool predicate)
        {
            if (_context.TraceCommand is { } observer)
                observer(new(script, command with { Bytes = command.Bytes.ToArray() },
                    Array.AsReadOnly(_calls.ToArray()), predicate));
        }

    }

    private void RequireValid()
    {
        if (_context.IsInvalidated) throw new InvalidOperationException("Discard the failed/cancelled script context before retrying.");
    }
}
