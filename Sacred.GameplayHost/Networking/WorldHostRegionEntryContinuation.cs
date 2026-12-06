using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.GameplayHost.Scripting;

namespace Sacred.GameplayHost.Networking;

/// <summary>Continue the actual server instruction into EnterRegion.</summary>
internal static class WorldHostRegionEntryContinuation
{
    public static async Task<bool?> RunOwnedAsync(WorldHostInitializationSession session,
        WorldHostSectorInitialization owner, SemaphoreSlim gate,
        CancellationToken lifetime, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (!session.IsCurrent) throw new InvalidOperationException("Region entry needs its live host receipt.");
            var hero = session.ActiveHero ?? throw new InvalidOperationException("Region entry needs the actual entered hero.");
            hero.RequireCurrent();
            var startup = session.Startup ?? throw new InvalidOperationException("Region entry needs completed startup.");
            var context = startup.Execution;
            if (context.IsInvalidated || !context.PostStartup.IsCompleted)
                throw new InvalidOperationException("Region entry needs valid completed campaign work.");
            var region = session.RegionInitialization ?? throw new InvalidOperationException("Region entry requires the initialized region.");
            if (!ReferenceEquals(region.InitialSector, owner)) throw new InvalidOperationException("Region entry belongs to a different sector instruction.");
            var current = session.Replicas.SectorWork.PeekNextPending();
            if (!owner.IsCompleted || !owner.OwnsExecutingEnter(current))
                throw new NotSupportedException("Region entry needs the same executing server instruction and completed Init.");
            if (owner.RegionEntryCompleted) return false;
            if (owner.RegionEntrySelection is null)
            {
                var heroSector = session.Phase == WorldHostInitializationPhase.InitialWorldUploadApproved
                    ? session.Replicas.Objects[session.Admission.PlayerSlot].BaseState.Sector : hero.Actor.Base.Sector;
                // Gold 0x492D3F..0x492D6F uses the current hero's sector after
                // validating the instructed sector. Keep that selection across retries.
                owner.RegionEntrySelection = region.ScriptRegion(heroSector);
            }
            region.Entry ??= new(region.Lifecycle);
            owner.EnterRegionBlocker = null;
            try
            {
                var publications = context.Variables.Publications;
                var firstPublication = publications.Count;
                var result = region.Entry.TryEnter(owner.RegionEntrySelection.Value, true, region.FindSectorFunction,
                    region.FindEntryFunction, index => TryInvokeCallback(context, owner, index, linked.Token));
                await session.SendCallbackPublicationsAsync(publications, firstPublication, linked.Token).ConfigureAwait(false);
                owner.RegionEntryCompleted = result.HasValue;
                return result;
            }
            finally
            {
                hero.RequireCurrent();
                if (!session.IsCurrent) throw new InvalidOperationException("Host receipt ended during region entry.");
            }
        }
        finally { gate.Release(); }
    }

    private static bool TryInvokeCallback(WorldScriptExecutionContext context, WorldHostSectorInitialization owner,
        ushort index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (index == 0 || index >= context.Functions.Count) return true;
        var function = context.Functions[index];
        foreach (var command in SacredCompiledScriptReader.Read(context.FunctionCode.Slice(function.Start, function.ByteLength)))
        {
            if (command.Opcode is SacredScriptControlOpcodes.Stop or SacredScriptControlOpcodes.Nop or SacredScriptControlOpcodes.BranchEnd)
                continue;
            if (command.Opcode is SacredScriptControlOpcodes.If or SacredScriptControlOpcodes.ElseIf &&
                SacredScriptConditionReader.Evaluate(command, context.Multiplayer, context.Variables.Find) is not null)
                continue;
            if (WorldScriptEnteredVariableBits.Supports(command) &&
                context.Variables.Find(SacredScriptOperandReader.Read(command)[0].Text!) is not null)
                continue;
            if (command.Opcode == SacredScriptExecutionOpcodes.CallFunction && WorldScriptFunctionEntryPolicy.IsExcludedCall(context, command))
                continue;
            owner.EnterRegionBlocker = $"Region entry callback '{function.Name}' (function {index}) requires opcode {command.Opcode} at 0x{function.Start + command.FileOffset:X}; no body executed.";
            return false;
        }
        context.IsEnteringRegion = true;
        try
        {
            new WorldScriptExecutor(context).Invoke(index, token);
            return true;
        }
        catch { context.IsInvalidated = true; throw; }
        finally { context.IsEnteringRegion = false; }
    }
}
