using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Compared region-wrapper scope: scalar predicates and calls rejected
/// by native entry-name gates. Inspect the whole body before executing anything;
/// an effectful callback remains pending rather than leaving a partial wrapper.</summary>
public static class WorldScriptRegionCallbackProfile
{
    public static bool TryInvoke(WorldScriptExecutionContext context, ushort index,
        CancellationToken token, out string? blocker) => TryInvoke(context, index, token, out blocker, null);

    internal static bool TryInvoke(WorldScriptExecutionContext context, ushort index,
        CancellationToken token, out string? blocker, Action? afterCommand)
    {
        token.ThrowIfCancellationRequested();
        blocker = null;
        // 0x492880 ignores the native dispatcher's false return.
        if (index == 0 || index >= context.Functions.Count) return true;
        var function = context.Functions[index];
        var triggers = context.WorldTriggers as WorldScriptTriggerRegistry;
        var newTriggers = new HashSet<string>(WorldScriptNameComparer.Instance);
        var newActors = new HashSet<string>(WorldScriptNameComparer.Instance);
        var triggerCount = 0u;
        var actorCount = 0;
        WorldScriptDefinitions? definitions = null;
        var body = context.FunctionCode.Slice(function.Start, function.ByteLength);
        var previewVariables = new Dictionary<string, int>(WorldScriptNameComparer.Instance);
        SacredScriptCommand predicate = default;
        SacredScriptCommand[] commands;
        try
        {
            commands = SacredScriptControlFlowReader.Read(body, command =>
            {
                predicate = command;
                return SacredScriptConditionReader.Evaluate(command, context.Multiplayer, name =>
                    previewVariables.TryGetValue(name, out var value) ? value : context.Variables.Find(name)) ??
                    throw new NotSupportedException("unresolved region predicate");
            }).Select(command =>
            {
                if (afterCommand is not null && WorldScriptDefinitionHandlers.ReadRegionVariable(command) is { } variable)
                    previewVariables[variable.Name] = variable.Value;
                return command;
            }).ToArray();
        }
        catch (NotSupportedException error)
        {
            blocker = $"Region callback '{function.Name}' (function {index}) opcode {predicate.Opcode} at 0x{function.Start + predicate.FileOffset:X}: {error.Message}";
            return false;
        }
        foreach (var command in commands)
        {
            if (command.Opcode == SacredScriptControlOpcodes.Nop) continue;
            if (afterCommand is not null && WorldScriptDefinitionHandlers.ReadRegionVariable(command) is not null) continue;
            if (afterCommand is not null && WorldScriptCreatureHealthCommand.ReadRegionTarget(command) is { } target &&
                newActors.Contains(target)) continue;
            if (command.Opcode == SacredScriptExecutionOpcodes.CallFunction && IsExcludedCall(context, command))
                continue;
            if (command.Opcode == SacredScriptExecutionOpcodes.DefinePosition)
            {
                if (afterCommand is null) continue;
                if (definitions is null)
                {
                    definitions = new();
                    definitions.Import(context.Definitions.Records);
                }
                if (TryPreviewPosition(command, definitions)) continue;
            }
            if (command.Opcode == SacredScriptCreateCreature.Opcode && context is { HasActiveHero: false, CreatureWorld: WorldScriptCreatureWorld })
                continue;
            if (command.Opcode == SacredScriptExecutionOpcodes.ActivateQuest && WorldScriptRegionQuestActivation.Supports(context, command))
                continue;
            if (afterCommand is not null && command.Opcode == SacredScriptPortalOpcodes.SetBaseTrigger &&
                context.CreatureWorld is WorldScriptCreatureWorld movement && context.LocalPlayerSlot is >= 1 and <= 16)
            {
                var operands = SacredScriptOperandReader.Read(command);
                if (operands.Count == 3 && operands[0] is { Kind: SacredScriptArgumentKind.NullTerminatedString, Text: { Length: > 0 and < 64 } name } &&
                    !name.Contains('$') && !name.Contains("+Var(", StringComparison.Ordinal) && !name.StartsWith("res:", StringComparison.OrdinalIgnoreCase) &&
                    operands[1] is { Kind: SacredScriptArgumentKind.TriggerFirstCorner, Position: { } first } &&
                    operands[2] is { Kind: SacredScriptArgumentKind.TriggerLastCorner, Position: { } last } &&
                    movement.GetLiveRegionMovementTriggerSector(first, last).HasValue) continue;
            }
            if (afterCommand is not null && command.Opcode == SacredScriptCreateCreature.Opcode &&
                context.CreatureWorld is WorldScriptCreatureWorld creatures)
            {
                try
                {
                    actorCount = creatures.PreflightLiveRegionCreature(context, command, actorCount, definitions ?? context.Definitions, newActors);
                    continue;
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    blocker = $"Region callback '{function.Name}' (function {index}) opcode {command.Opcode} at 0x{function.Start + command.FileOffset:X}: {error.Message}";
                    return false;
                }
            }
            if (afterCommand is not null && triggers is not null && context.LocalPlayerSlot is >= 1 and <= 16)
            {
                if (command.Opcode == SacredScriptTriggerOpcodes.SetTrigger &&
                    SacredScriptTriggerCreationReader.Read(command) is { } creation &&
                    creation.Name.Length < 64 && !creation.Name.Contains('$') && !creation.Name.Contains(':') &&
                    ++triggerCount <= triggers.AvailableReferences)
                {
                    newTriggers.Add(creation.Name);
                    continue;
                }
                if (command.Opcode == SacredScriptTriggerOpcodes.TriggerPatch &&
                    context.CreatureWorld is WorldScriptCreatureWorld { Terrain: not null } &&
                    SacredScriptTriggerPatchReader.Read(command) is { } patch && patch.Cells.Count <= 100 &&
                    patch.Cells.All(cell => cell.Z == 0 && cell.X is >= 0 and < 8192 && cell.Y is >= 0 and < 8192) &&
                    (newTriggers.Contains(patch.Name) || triggers.Find(patch.Name) is not null)) continue;
            }
            blocker = $"Region callback '{function.Name}' (function {index}) requires native caller services for opcode {command.Opcode} at 0x{function.Start + command.FileOffset:X}; no body executed.";
            return false;
        }
        new WorldScriptExecutor(context) { AfterCommand = afterCommand }.InvokeRegion(index, token);
        return true;
    }

    private static bool TryPreviewPosition(SacredScriptCommand command, WorldScriptDefinitions definitions)
    {
        var operands = SacredScriptOperandReader.Read(command);
        if (operands.Count is < 3 or > 5 || operands[0] is not
            { Kind: SacredScriptArgumentKind.NullTerminatedString, Text: { Length: > 0 and < 64 } name } ||
            name.Contains('$') || name.Contains("+Var(", StringComparison.Ordinal) || name.StartsWith("res:", StringComparison.OrdinalIgnoreCase) ||
            operands.Skip(1).Any(operand => operand.Kind != SacredScriptArgumentKind.Integer || operand.Integer is null or -1))
            return false;
        definitions.DefinePosition(name, operands[1].Integer!.Value, operands[2].Integer!.Value,
            operands.Count > 3 ? operands[3].Integer!.Value : -1, operands.Count > 4 ? operands[4].Integer!.Value : -1);
        return true;
    }

    internal static bool IsExcludedCall(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        var operands = SacredScriptOperandReader.Read(command);
        if (operands.Count != 1 || operands[0].Kind != SacredScriptArgumentKind.NullTerminatedString) return false;
        var name = WorldScriptDefinitionHandlers.Text(operands[0]);
        // Other name shapes first enter object/resource association services.
        if (name.Contains('+') || name.Contains(':')) return false;
        for (var index = 1; index < context.Functions.Count; index++)
        {
            var target = context.Functions[index];
            if (!WorldScriptNameComparer.Instance.Equals(target.Name, name)) continue;
            return Prefix("InitRg") && (target.Name.Contains("Pools", StringComparison.Ordinal) ||
                target.Name.Contains("(DQ_Quest)", StringComparison.Ordinal)) || Prefix("DQTrgRegion") || Prefix("DQStartRegion");
            bool Prefix(string prefix) => target.Name.Length >= prefix.Length &&
                WorldScriptNameComparer.Instance.Equals(target.Name[..prefix.Length], prefix);
        }
        return false;
    }
}
