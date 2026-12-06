using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.GameplayHost.Scripting;

namespace Sacred.GameplayHost.Networking;

internal static class WorldHostSectorInitPreflight
{
    public static string? FindBlocker(WorldScriptExecutionContext context, WorldScriptSectorEnvironment environment,
        WorldScriptTriggerRegistry triggers, ushort index)
    {
        var function = context.Functions[index];
        // Inspect the whole body before effects so a pending callback can resume
        // after its actual dependencies bind without replaying partial execution.
        var commands = SacredCompiledScriptReader.Read(context.FunctionCode.Slice(function.Start, function.ByteLength)).ToArray();
        var creatureReferences = 0;
        var triggerCount = 0u;
        var definedTriggers = new HashSet<string>(WorldScriptNameComparer.Instance);
        foreach (var command in commands)
        {
            if (command.Opcode is SacredScriptControlOpcodes.Stop or SacredScriptControlOpcodes.Nop) continue;
            if (WorldScriptSectorHandlers.HasLiteralMonsterParameters(command)) continue;
            if (command.Opcode == SacredScriptCreateCreature.Opcode && context.CreatureWorld is WorldScriptCreatureWorld creatures)
            {
                try
                {
                    // The first nonzero type selects the creature. The supported
                    // following type, when present, reserves one weapon.
                    creatureReferences += SacredScriptOperandReader.Read(command)
                        .Count(operand => operand.Kind == SacredScriptArgumentKind.TypeId && operand.Integer is > 0);
                    creatures.PreflightInitCreature(context, command, creatureReferences);
                    continue;
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    return $"Sector Init '{function.Name}' at 0x{function.Start + command.FileOffset:X}: {error.Message}";
                }
            }
            if (command.Opcode == SacredScriptTriggerOpcodes.SetTrigger && SacredScriptTriggerCreationReader.Read(command) is { } creation &&
                creation.Name.Length < 64 && !creation.Name.Contains('$') && !creation.Name.Contains(':'))
            {
                if (++triggerCount > triggers.AvailableReferences)
                    return $"Sector Init '{function.Name}' at 0x{function.Start + command.FileOffset:X} needs {triggerCount} granted trigger references.";
                definedTriggers.Add(creation.Name);
                continue;
            }
            if (command.Opcode == SacredScriptTriggerOpcodes.TriggerPatch && SacredScriptTriggerPatchReader.Read(command) is { } patch &&
                (definedTriggers.Contains(patch.Name) || triggers.Find(patch.Name) is not null) &&
                patch.Cells.Count <= 100 && patch.Cells.All(cell => cell.Z == 0 && cell.X / 64 == environment.Coordinate.X &&
                    cell.Y / 64 == environment.Coordinate.Y)) continue;
            return $"Initial sector callback '{function.Name}' needs opcode {command.Opcode} at 0x{function.Start + command.FileOffset:X}; no body executed.";
        }
        return null;
    }
}
