using Sacred.Network.Gameplay;
using Sacred.GameplayHost.World;

namespace Sacred.GameplayHost.Networking;

/// <summary>Compose existing gated continuations in actual server order.
/// Unsupported effects or pending grants retain the current instruction; no
/// synthesized banks, callbacks, references or queue completion are supplied.</summary>
public static class WorldHostSectorSequence
{
    public static async Task<bool> RunAsync(WorldHostInitializationSession session, string installation,
        Action<string> log, CancellationToken token = default)
    {
        if (!session.IsCurrent || !session.Replicas.SectorInterest.IsConfirmed || session.ActiveHero is null)
            throw new InvalidOperationException("Host sector sequence needs its current entered hero and actual confirmed instructions.");
        session.ActiveHero.RequireCurrent();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var (work, failed) = await session.ReadNextSectorWorkAsync(token).ConfigureAwait(false);
            if (failed != 0 || work is not { } first) return failed == 0;
            token.ThrowIfCancellationRequested();
            WorldHostSectorInitialization? owner = null;
            if (first.Entry.RequestsInitialization || first.ExecuteScripts)
            {
                var initialized = await session.InitializeSectorAsync(installation, first.Entry.Sector, token).ConfigureAwait(false);
                owner = session.RegionInitialization?.InitialSector;
                if (initialized is null || owner is null)
                    return Pending(first.Entry.RequestsInitialization ? "Init" : "re-entry",
                        session.RegionInitialization?.SectorEntryBlocker ?? owner?.Blocker ?? session.RegionInitialization?.Blocker);
            }
            if (!first.ExecuteScripts)
            {
                if (!await session.CompleteApprovedSectorWithoutEnterAsync(owner?.Instruction ?? first, token).ConfigureAwait(false))
                    return Pending("tiles", "Waiting for the confirmed terrain and its native entry effect.");
                if (first.ApplyPatches) log($"Host ordered sector tiles complete: {first.Entry.Sector}, work {first.Id}.");
                else log($"Host ordered sector Init complete: {first.Entry.Sector}, work {first.Id}.");
                continue;
            }
            if (owner is null) throw new InvalidOperationException("Host Enter requires the Init owner.");
            if (owner.Instruction?.Id != first.Id || owner.Instruction.Session != first.Session)
                throw new InvalidOperationException("Host sequence acquired another queue instruction.");
            if (await owner.ContinueRegionEntryAsync(token).ConfigureAwait(false) is null) return Pending("EnterRegion", owner.EnterRegionBlocker);
            if (!await owner.ContinueSectorEntryAsync(token).ConfigureAwait(false)) return Pending("EnterSector", owner.SectorEntry?.Blocker);
            if (!await owner.ContinueAmbientAsync(token).ConfigureAwait(false)) return Pending("ambient", "Waiting for actual object grants.");
            if (!await owner.ContinueRestorationAsync(token).ConfigureAwait(false)) return Pending("restoration", null);
            if (!await owner.ContinueFinalPatchesAsync(token).ConfigureAwait(false)) return Pending("patches", null);
            if (!await owner.ContinueCompletionAsync(token).ConfigureAwait(false)) return Pending("completion", null);
            LogCompletedEnter(session, log, owner, first.Id);

            bool Pending(string phase, string? detail)
            {
                log($"Host ordered sector pending: {first.Entry.Sector}, work {first.Id}, phase {phase}; {detail ?? "Required native dependency is not complete."}");
                return false;
            }
        }
    }

    private static void LogCompletedEnter(WorldHostInitializationSession session, Action<string> log,
        WorldHostSectorInitialization owner, long workId)
    {
        var butterflies = WorldSectorEntryWeather.CountButterflyEntries(owner.Environment.Value);
        if (butterflies > 0) log($"Host sector weather: {owner.Environment.Sector}, {butterflies} local butterfly entries.");
        log($"Host ordered sector complete: {owner.Environment.Sector}, work {workId}, weighted {owner.SectorEntry!.FillActors}, ambient {owner.AmbientPopulation!.Created}, checked members {owner.Completion!.CheckedMembers}, activated {owner.Completion.ActivatedActors}; RNG 0x{session.ActiveHero!.RandomState:X8}, IDs {session.References.Available}/{session.References.Issued}.");
    }
}
