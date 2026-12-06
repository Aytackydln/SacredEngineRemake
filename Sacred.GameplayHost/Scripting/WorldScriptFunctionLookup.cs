using Sacred.Assets.GameBin;

namespace Sacred.GameplayHost.Scripting;

/// <summary>First matching name in the original function table, with a caller-selected start index.</summary>
internal static class WorldScriptFunctionLookup
{
    public static int FindFirst(IReadOnlyList<SacredScriptFunction> functions, string name, int firstIndex = 0)
    {
        for (var index = firstIndex; index < functions.Count; index++)
            if (WorldScriptNameComparer.Instance.Equals(functions[index].Name, name)) return index;
        return -1;
    }
}
