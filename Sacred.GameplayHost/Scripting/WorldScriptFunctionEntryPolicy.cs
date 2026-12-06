using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Gold's function name gates at first entry. Restart enters after these checks.</summary>
internal static class WorldScriptFunctionEntryPolicy
{
    public static bool IsExcluded(string name) =>
        HasPrefix(name, "InitRg") && (name.Contains("Pools", StringComparison.Ordinal) ||
            name.Contains("(DQ_Quest)", StringComparison.Ordinal)) ||
        HasPrefix(name, "DQTrgRegion") || HasPrefix(name, "DQStartRegion");

    private static bool HasPrefix(string value, string prefix) => value.Length >= prefix.Length &&
        WorldScriptNameComparer.Instance.Equals(value[..prefix.Length], prefix);

    public static bool IsExcludedCall(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        var operands = SacredScriptOperandReader.Read(command);
        if (operands.Count != 1 || operands[0].Kind != SacredScriptArgumentKind.NullTerminatedString) return false;
        var name = WorldScriptOperands.Text(operands[0]);
        // Other name shapes first enter object/resource association services.
        if (name.Contains('+') || name.Contains(':')) return false;
        var index = WorldScriptFunctionLookup.FindFirst(context.Functions, name, firstIndex: 1);
        return index >= 0 && IsExcluded(context.Functions[index].Name);
    }
}
