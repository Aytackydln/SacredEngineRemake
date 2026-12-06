using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Applies scalar variable commands and exposes the literal region form for preflight.</summary>
internal static class WorldScriptVariableCommands
{
    private static string TextForVariable(SacredScriptOperand operand)
    {
        var text = operand.Text ?? throw new InvalidDataException("Expected variable name.");
        if (text.Contains('$') || text.StartsWith("res:", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Variable '{text}' requires resource resolution.");
        return text;
    }

    internal static (string Name, int Value)? ReadRegionVariable(SacredScriptCommand command)
    {
        if (command.Opcode != SacredScriptExecutionOpcodes.SetVariable) return null;
        var operands = SacredScriptOperandReader.Read(command);
        if (operands.Count != 2 || operands[0] is not
            { Kind: SacredScriptArgumentKind.NullTerminatedString, Text: { Length: >= 7 and < 32 } name } ||
            name.Contains('$') || name.Contains('+') || name.Contains(':') ||
            operands[1] is not { Kind: SacredScriptArgumentKind.Integer, Integer: { } value }) return null;
        return (name, value);
    }

    public static void Apply(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        string? name = null;
        int? value = null;
        foreach (var operand in SacredScriptOperandReader.Read(command))
        {
            if (operand.Kind == SacredScriptArgumentKind.NullTerminatedString)
            {
                if (name is null or "") name = WorldScriptVariableNames.Expand(TextForVariable(operand), context.Variables.Find);
                else value = context.Variables.Find(WorldScriptOperands.Text(operand)) ?? throw new InvalidDataException($"Unresolved source variable '{operand.Text}'.");
            }
            else if (operand.Kind == SacredScriptArgumentKind.Integer) value = WorldScriptOperands.Integer(context, operand);
            // Native handlers ignore successfully decoded operands outside their cases.
        }
        if (string.IsNullOrEmpty(name)) return;
        if (value is null) throw new InvalidDataException($"Variable '{name}' has no initialized value operand.");
        if (command.Opcode == SacredScriptExecutionOpcodes.AddVariable) context.Variables.Add(name, value.Value);
        else if (command.Opcode == SacredScriptExecutionOpcodes.SetVariable && context.IsInitializingRegion && context.Multiplayer &&
            context.HasActiveHero == true && context.LocalPlayerSlot is >= 1 and <= 16)
            context.RegionScriptPublications.Add(context.Variables.SetAndPublish(name, value.Value, (byte)context.LocalPlayerSlot.Value));
        else context.Variables.Set(name, value.Value);
        context.VariableCallerIndex = context.VariableGlobals.RecordWithCallerIndex(name, value.Value,
            command.Opcode == SacredScriptExecutionOpcodes.AddVariable, context.VariableCallerIndex);
        if (name.Length >= 7)
            context.VariableCallerStopsImmediately = WorldScriptVariableCallerEffects.StopsImmediately(name.Length == 7 ? '\0' : name[7]);
    }
}
