namespace Sacred.GameplayHost.Scripting;

/// <summary>The script callback portion of Gold initSector/enterSector. Region work, spawning,
/// tile patches and enter notifications are separate required operations.</summary>
public sealed class WorldScriptSectorCallbacks(WorldScriptExecutionContext context, WorldScriptExecutor executor)
{
    public bool Initialize(WorldScriptSectorEnvironment sector, CancellationToken cancellationToken = default) =>
        Invoke(sector, true, cancellationToken);
    public bool Enter(WorldScriptSectorEnvironment sector, CancellationToken cancellationToken = default) =>
        Invoke(sector, false, cancellationToken);

    private bool Invoke(WorldScriptSectorEnvironment sector, bool initialize, CancellationToken cancellationToken) =>
        InScope(context, sector, initialize,
            () => executor.InvokeOptional(WorldSectorScriptCatalog.Name(sector.Coordinate, initialize), cancellationToken));

    internal static T InScope<T>(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector,
        bool initialize, Func<T> invoke)
    {
        ArgumentNullException.ThrowIfNull(sector);
        if (context.CurrentSector is not null) throw new InvalidOperationException("A sector callback is already executing.");
        context.CurrentSector = sector;
        context.IsInitializingSector = initialize;
        context.IsEnteringSector = !initialize;
        // Gold 0x493A7F..0x493AA3 clears the previous sector's spawn-equipment
        // vector before lookup, including when this sector has no Enter function.
        if (!initialize) context.ClearSpawnEquipment();
        try { return invoke(); }
        finally
        {
            context.CurrentSector = null;
            context.IsInitializingSector = false;
            context.IsEnteringSector = false;
        }
    }
}
