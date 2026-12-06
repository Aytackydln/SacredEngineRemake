using Sacred.Assets.GameBin;

namespace Sacred.GameplayHost.Scripting;

/// <summary>493680's sector callback selection and temporary scope, after its
/// separate 492880 region call. Cached selection uses only the low word.
/// Sector Enter/spawning and final world flags are separate obligations.</summary>
internal static class WorldScriptSectorInitialization
{
    public static (ushort? Function, bool NativeResult) Select(WorldScriptSectorEnvironment sector,
        IReadOnlyList<SacredScriptFunction> functions, Func<string,uint?> cached)
    {
        var name = WorldSectorScriptCatalog.Name(sector.Coordinate, initialize: true);
        if (cached(name) is { } packed) return ((ushort)packed,true);
        var index = WorldScriptFunctionLookup.FindFirst(functions, name);
        return index == 0 ? (null,false) : (unchecked((ushort)index),true);
    }

    public static bool? TryInvoke(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector,
        Func<string,uint?> cached, Func<ushort,bool> invoke)
    {
        if (context.IsInvalidated || !context.StartupCompleted || context.CurrentSector is not null ||
            context.IsExecutingStartup || context.AssociatedCreatureReference != 0)
            throw new InvalidOperationException("Sector initialization requires its completed startup and unassociated ordinary scope.");
        var selection = Select(sector,context.Functions,cached);
        return WorldScriptSectorCallbacks.InScope<bool?>(context, sector, initialize: true,
            () => selection.Function is { } index && !invoke(index) ? null : selection.NativeResult);
    }
}
