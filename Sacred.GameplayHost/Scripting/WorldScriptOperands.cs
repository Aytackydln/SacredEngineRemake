using Sacred.Assets.GameBin;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Resolves the supported text and integer forms used by command handlers.</summary>
internal static class WorldScriptOperands
{
    internal static string Text(SacredScriptOperand operand)
    {
        var name = operand.Text ?? throw new InvalidDataException($"Expected name at +0x{operand.Offset:X}.");
        if (name.Contains('$') || name.Contains("+Var(",StringComparison.Ordinal) || name.StartsWith("res:", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Name '{name}' requires the native string/resource resolver at +0x{operand.Offset:X}.");
        return name;
    }
    internal static int Integer(WorldScriptExecutionContext context, SacredScriptOperand operand) =>
        operand.Integer ?? context.Variables.Find(Text(operand)) ??
        throw new InvalidDataException($"Unresolved integer variable '{operand.Text}' at +0x{operand.Offset:X}.");
}
