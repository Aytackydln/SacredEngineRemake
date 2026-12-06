using System.Diagnostics.CodeAnalysis;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Connection;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>One server-requested Init callback on the existing session gate.
/// Retains the actual mutable KEYX environment and callback result. Repeated
/// console inspection cannot replay grants or world effects.</summary>
public sealed class WorldHostSectorInitialization
{
    private readonly WorldHostStartupState _startup;
    private readonly Func<string,uint?> _bindings;
    private Func<CancellationToken,Task<bool?>>? _enterRegion;
    private Func<CancellationToken, Task<bool>>? _enterSector;
    private Func<CancellationToken, Task<bool>>? _ambient;
    private Func<CancellationToken, Task<bool>>? _restore;
    private Func<CancellationToken, Task<bool>>? _patches;
    private Func<CancellationToken, Task<bool>>? _complete;
    public WorldHostSectorCompletion? Completion { get; internal set; }
    public Task<bool> ContinueCompletionAsync(CancellationToken token = default) =>
        _complete?.Invoke(token) ?? throw new InvalidOperationException("No current host continuation owns this Init callback.");
    public WorldHostSectorFinalPatches? FinalPatches { get; internal set; }
    public Task<bool> ContinueFinalPatchesAsync(CancellationToken token = default) =>
        _patches?.Invoke(token) ?? throw new InvalidOperationException("No current host continuation owns this Init callback.");
    public WorldHostSectorRestoration? Restoration { get; internal set; }
    public Task<bool> ContinueRestorationAsync(CancellationToken token = default) =>
        _restore?.Invoke(token) ?? throw new InvalidOperationException("No current host continuation owns this Init callback.");
    public WorldHostAmbientPopulation? AmbientPopulation { get; internal set; }
    public Task<bool> ContinueAmbientAsync(CancellationToken token = default) =>
        _ambient?.Invoke(token) ?? throw new InvalidOperationException("No current host continuation owns this Init callback.");
    public WorldHostSectorEntry? SectorEntry { get; internal set; }
    public Task<bool> ContinueSectorEntryAsync(CancellationToken token = default) =>
        _enterSector?.Invoke(token) ?? throw new InvalidOperationException("No current host continuation owns this Init callback.");
    public WorldScriptSectorEnvironment Environment { get; }
    /// <summary>Init callback only. Instruction stays Executing until its
    /// required Enter, patches and notification finish separately.</summary>
    public bool IsCompleted { get; private set; }
    public bool? NativeResult { get; private set; }
    public string? Blocker { get; private set; }
    public GoldSectorWork? Instruction { get; private set; }
    public string? EnterRegionBlocker { get; internal set; }
    internal ushort? RegionEntrySelection { get; set; }
    internal bool RegionEntryCompleted { get; set; }
    public Task<bool?> ContinueRegionEntryAsync(CancellationToken token=default)=>
        _enterRegion?.Invoke(token) ?? throw new InvalidOperationException("No current host continuation owns this Init callback.");

    internal bool IsReentry { get; private init; }

    // The executing row is owned by reference. A copy with the same ID cannot advance the queue.
    internal bool OwnsExecutingEnter([NotNullWhen(true)] GoldSectorWork? current) =>
        current is { State: GoldSectorWorkState.Executing, ExecuteScripts: true } && ReferenceEquals(current, Instruction);

    private WorldHostSectorInitialization(WorldHostStartupState startup, WorldScriptSectorEnvironment environment, Func<string,uint?> bindings)
        => (_startup, Environment, _bindings) = (startup, environment, bindings);

    internal static async Task<bool?> RunOwnedAsync(WorldHostInitializationSession session,
        GoldGameConnection connection, string installation, uint sector,
        SemaphoreSlim gate, CancellationToken lifetime, Func<WorldHostRegionInitialization> regionFactory,
        CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime,token);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (!session.IsCurrent) throw new InvalidOperationException("Initial sector work requires its live host receipt.");
            var hero = session.ActiveHero ?? throw new InvalidOperationException("Initial sector work requires the actual entered hero.");
            hero.RequireCurrent();
            var startup = session.Startup ?? throw new InvalidOperationException("Initial sector work requires completed startup.");
            if (!startup.Execution.PostStartup.IsCompleted || startup.Execution.IsInvalidated)
                throw new NotSupportedException("Initial sector work requires the actual campaign continuation.");
            var queue=session.Replicas.SectorWork;
            var first=queue.PeekNextPending();
            if (!session.Replicas.SectorInterest.IsConfirmed || first is null || first.Entry.Sector != sector ||
                (!first.Entry.RequestsInitialization && !first.ExecuteScripts))
                throw new NotSupportedException("Sector callback requires the actual first ordered 0x148 initialization or entry instruction.");
            var region = regionFactory();
            var reentry = !first.Entry.RequestsInitialization;
            if (reentry && !region.SectorEnvironments.ContainsKey(first.Entry.Sector))
            {
                region.SectorEntryBlocker = "Re-entry requires the completed original Init environment for this sector.";
                return null;
            }
            region.SectorEntryBlocker = null;
            var instruction = queue.BeginOrResume(first)
                ?? throw new InvalidOperationException("Initial sector work queue cannot begin its next operation.");
            if (region.InitialSector is { Completion: not null } previous && !ReferenceEquals(previous.Instruction, instruction))
            {
                var prior = previous.Instruction!;
                if (prior.Session != queue.Session || !queue.Work.TryGetValue(prior.Id, out var retained) || retained.State != GoldSectorWorkState.Completed)
                    throw new InvalidOperationException("Previous sector ownership cannot advance before its actual queue completion.");
                region.InitialSector = null;
            }
            if (region.InitialSector is { IsCompleted: true } completed)
            {
                if (completed.Environment.Sector!=sector || !ReferenceEquals(completed.Instruction,instruction))
                    throw new InvalidOperationException("Completed Init belongs to another queue instruction.");
                // Even a repeated region lookup can mutate the native temporary
                // region global. A completed debug retry must return before it.
                hero.RequireCurrent();
                if (!session.IsCurrent) throw new InvalidOperationException("Host receipt ended before Init inspection.");
                return completed.NativeResult;
            }
            var index = startup.SectorIndex;
            if (!index.TryGetSector(sector,out var source)) throw new InvalidDataException("Initial sector has no original KEYX source.");
            var terrain=startup.Objects.Creatures?.Terrain ?? throw new InvalidOperationException("Initial sector needs its actual world terrain.");
            _ = terrain.Tiles.GetTile(SacredSectorCoordinates.ToTileOrigin(source.RawX),SacredSectorCoordinates.ToTileOrigin(source.RawY))
                ?? throw new InvalidDataException("Requested sector has no original outdoor tile grid.");
            if (!reentry)
            {
                var regionResult = session.Phase == WorldHostInitializationPhase.InitialWorldUploadApproved
                    ? await region.InitializeLiveAsync(session, sector, linked.Token).ConfigureAwait(false)
                    : region.TryInitialize(sector, linked.Token);
                if (regionResult is null) return null;
            }
            if (region.InitialSector is null)
            {
                var environment = reentry ? region.SectorEnvironments[first.Entry.Sector] : new WorldScriptSectorEnvironment(source);
                region.InitialSector = new(startup, environment, region.FindSectorFunction)
                {
                    IsReentry = reentry,
                    IsCompleted = reentry,
                    NativeResult = reentry ? false : null,
                    Instruction = instruction
                };
                region.InitialSector.BindContinuations(session, connection, gate, lifetime);
            }
            var work = region.InitialSector;
            if (work.Environment.Sector != sector || !ReferenceEquals(work.Instruction,instruction))
                throw new InvalidOperationException("Initial sector preparation must retain its actual current queue instruction.");
            var publications = new List<GoldMessage>();
            var context = startup.Execution;
            context.CurrentSectorRuntimeFlags = queue.Runtime.Flags[instruction.Entry.Sector];
            bool? result;
            try { result = work.TryRun(publications, linked.Token); }
            finally { context.CurrentSectorRuntimeFlags = null; }
            await session.SendCallbackPublicationsAsync(publications, 0, linked.Token).ConfigureAwait(false);
            if (work.IsCompleted) region.SectorEnvironments[first.Entry.Sector] = work.Environment;
            hero.RequireCurrent();
            if (!session.IsCurrent) throw new InvalidOperationException("Host receipt ended during initial sector work.");
            return result;
        }
        finally { gate.Release(); }
    }

    private void BindContinuations(WorldHostInitializationSession session, GoldGameConnection connection,
        SemaphoreSlim gate, CancellationToken lifetime)
    {
        _enterRegion = token => WorldHostRegionEntryContinuation.RunOwnedAsync(session, this, gate, lifetime, token);
        _enterSector = token => WorldHostSectorEntryContinuation.RunOwnedAsync(session, connection, this, gate, lifetime, token);
        _ambient = token => WorldHostAmbientContinuation.RunOwnedAsync(session, connection, this, gate, lifetime, token);
        _restore = token => WorldHostSectorRestoration.RunOwnedAsync(session, this, gate, lifetime, token);
        _patches = token => WorldHostSectorFinalPatches.RunOwnedAsync(session, connection, this, gate, lifetime, token);
        _complete = token => WorldHostSectorCompletion.RunOwnedAsync(session, connection, this, gate, lifetime, token);
    }

    private bool? TryRun(List<GoldMessage> publications, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var context = _startup.Execution;
        if (context.IsInvalidated) throw new InvalidOperationException("Initial sector execution was invalidated.");
        if (IsCompleted) return NativeResult;
        Blocker = null;
        NativeResult = WorldScriptSectorInitialization.TryInvoke(context,Environment,_bindings,index =>
        {
            if (index == 0 || index >= context.Functions.Count) return true;
            Blocker = WorldHostSectorInitPreflight.FindBlocker(context, Environment, _startup.Triggers, index);
            if (Blocker is not null) return false;

            var commandPublications = new WorldHostTriggerAndCreaturePublications(_startup);
            var executor = new WorldScriptExecutor(context)
            {
                AfterCommand = () => commandPublications.AppendTo(publications)
            };
            try { executor.Invoke(index,token); }
            catch { context.IsInvalidated = true; throw; }
            return true;
        });
        IsCompleted = NativeResult is not null;
        return NativeResult;
    }
}
