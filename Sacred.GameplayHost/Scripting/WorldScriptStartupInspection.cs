using Sacred.Assets.World;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Runs authored startup in isolated state and exposes its first missing dependency.
/// Inspection never uploads a partial world or mutates a live participant session.</summary>
public static class WorldScriptStartupInspection
{
    /// <summary>Loads authored host dependencies for an isolated startup inspection.</summary>
    public static WorldScriptExecutionContext RunFromInstallation(string gameDirectory,
        SacredCampaignFiles files, Action<string> log, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = SacredWorldTriggerArchive.Load(Path.Combine(gameDirectory, "World", "Triggers.PAK"));
        var sectors = SacredSectorIndex.Read(Path.Combine(gameDirectory, "World", "sectors.keyx")).CreateGrid();
        var triggers = new WorldScriptTriggerRegistry(source, new GoldTriggerReferencePool(), sectors);
        return Run(WorldCampaignScripts.Load(files), log, cancellationToken, triggers);
    }

    public static WorldScriptExecutionContext Run(WorldCampaignScripts scripts, Action<string> log,
        CancellationToken cancellationToken = default, WorldScriptTriggerRegistry? triggers = null)
        => Run(scripts, log, cancellationToken, triggers, null);

    public static WorldScriptExecutionContext Run(WorldCampaignScripts scripts, Action<string> log,
        CancellationToken cancellationToken, WorldScriptTriggerRegistry? triggers, WorldScriptObjectWorld? objects)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        ArgumentNullException.ThrowIfNull(log);
        var context = WorldScriptStartupContext.Create(scripts, triggers, objects);
        log($"Network startup execution: {scripts.Files.Name}; {context.Definitions.Records.Count} authored definitions, {context.Functions.Count} functions loaded.");
        try { new WorldScriptExecutor(context).ExecuteStartup(scripts.StartupCode, cancellationToken); }
        catch (WorldScriptExecutionFailure failure) { log($"Network startup blocked: {failure.Message}"); }
        WorldScriptStartupDiagnostics.LogResult(context, log);
        return context;
    }
}
