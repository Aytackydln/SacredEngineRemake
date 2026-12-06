namespace Sacred.GameplayHost.Scripting;

/// <summary>4939F0's callback scope only. Post-callback area population,
/// saved objects and final patches remain required before sector completion.</summary>
internal static class WorldScriptSectorEntryCallback
{
    public static ushort? Select(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector, Func<string, uint?> cached)
    {
        var name = WorldSectorScriptCatalog.Name(sector.Coordinate, initialize: false);
        if (cached(name) is { } packed) return (ushort)packed;
        var index = WorldScriptFunctionLookup.FindFirst(context.Functions, name);
        return index == 0 ? null : unchecked((ushort)index);
    }

    public static bool TryInvoke(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector,
        uint connectionSetting, ushort? index, Func<ushort, bool> invoke)
    {
        if (!context.StartupCompleted || context.IsInvalidated || context.CurrentSector is not null ||
            context.AssociatedCreatureReference != 0 || context.IsExecutingStartup)
            throw new InvalidOperationException("Sector entry requires valid completed startup and its unassociated ordinary caller.");
        var previousSetting = context.LocalNetworkSpeedSettings;
        context.LocalNetworkSpeedSettings = connectionSetting;
        try { return WorldScriptSectorCallbacks.InScope(context, sector, initialize: false,
            () => index is not { } selected || invoke(selected)); }
        finally { context.LocalNetworkSpeedSettings = previousSetting; }
    }
}
