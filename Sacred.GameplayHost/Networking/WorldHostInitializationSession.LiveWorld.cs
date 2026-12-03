using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

public sealed partial class WorldHostInitializationSession
{
    internal void LogSectorEntryFailure(ushort sector, Exception error) => _log($"Host sector {sector} Enter failed: {error}");

    internal async Task<(GoldSectorWork? Work, int Failed)> ReadNextSectorWorkAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            var queue = Replicas.SectorWork;
            var work = queue.Work.Values.OrderBy(row => row.Id)
                .FirstOrDefault(row => row.State is GoldSectorWorkState.Queued or GoldSectorWorkState.Executing);
            return (work, queue.FailedCount);
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> ContinueApprovedSectorWorkAsync(CancellationToken token = default)
    {
        RequireApprovedWorld();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, token);
        return await WorldHostSectorSequence.RunAsync(this, SelectedCharacter!.Installation, _log, linked.Token)
            .ConfigureAwait(false);
    }

    internal async Task<bool> CompleteApprovedSectorWithoutEnterAsync(GoldSectorWork requested, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireApprovedWorld();
            ActiveHero!.RequireCurrent();
            var startup = Startup!;
            var context = startup.Execution;
            if (context.IsInvalidated || context.CurrentSector is not null)
                throw new InvalidOperationException("Tile-only entry requires a valid campaign outside a callback.");
            var queue = Replicas.SectorWork;
            var first = queue.Work.Values.OrderBy(work => work.Id)
                .FirstOrDefault(work => work.State is GoldSectorWorkState.Queued or GoldSectorWorkState.Executing);
            if (!ReferenceEquals(first, requested) || requested.ExecuteScripts || !Replicas.SectorInterest.IsConfirmed)
                return false;
            var init = RegionInitialization?.InitialSector;
            if (requested.Entry.RequestsInitialization && (init?.IsCompleted != true || !ReferenceEquals(init.Instruction, requested)))
                throw new InvalidOperationException("Completion without Enter requires the same completed Init instruction.");
            var environment = requested.ApplyPatches ? PrepareTilePass(startup, requested.Entry.Sector, init?.Instruction == requested ? init.Environment : null) : null;
            if (requested.ApplyPatches && environment is null) return false;
            var instruction = requested.State == GoldSectorWorkState.Executing ? requested : queue.BeginNext();
            if (instruction is null || instruction.Id != requested.Id)
                throw new InvalidOperationException("Tile-only entry must run on the first ordered server instruction.");
            try
            {
                // 0x7E56E0 mode zero applies 0x493440. Local weather FX
                // are independent of the approved network sector.
                if (environment is not null)
                    startup.Objects.Creatures!.Terrain!.ApplyEnteredPatches(context, environment);
                if (!queue.Complete(instruction)) throw new InvalidOperationException("Tile-only entry lost its current server instruction.");
                if (requested.Entry.RequestsInitialization) RegionInitialization!.InitialSector = null;
                ObserveCompletedSectorWork(queue.Work[instruction.Id]);
            }
            catch { context.IsInvalidated = true; _connection.Stop(); throw; }
            return true;
        }
        finally { _gate.Release(); }
    }

    private static WorldScriptSectorEnvironment? PrepareTilePass(WorldHostStartupState startup, ushort sector, WorldScriptSectorEnvironment? initialized)
    {
        if (!startup.SectorIndex.TryGetSector(sector, out var source))
            throw new InvalidDataException("Tile-only entry has no original KEYX sector.");
        var environment = initialized ?? new WorldScriptSectorEnvironment(source);
        _ = startup.Objects.Creatures!.Terrain!.Tiles.GetTile(SacredSectorCoordinates.ToTileOrigin(source.RawX), SacredSectorCoordinates.ToTileOrigin(source.RawY))
            ?? throw new InvalidDataException("Tile-only entry has no original outdoor tile grid.");
        return environment;
    }

    public async Task SendApprovedOwnedMovementAsync(GoldMessage message)
    {
        await _gate.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            RequireApprovedWorld();
            var slot = Admission.PlayerSlot;
            var movement = GoldGameEventDecoder.Decode(message);
            var reference = movement switch
            {
                GoldMovementEvent path => path.ObjectReference,
                GoldMovementEndEvent end => end.ObjectReference,
                GoldIdleEvent idle => idle.ObjectReference,
                GoldObjectPositionEvent position when message.Opcode == GoldObjectPositionCodec.Opcode => position.ObjectReference,
                _ => 0u
            };
            if (message.Sender != slot || message.Origin != slot || reference != slot ||
                !Replicas.Objects.TryGetValue(slot, out var actor) || actor.BaseState.Owner != slot ||
                (actor.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 ||
                actor.Creature is not { IsSleeping: false } || Replicas.Session.IsPaused == true)
                throw new InvalidOperationException("Host movement requires the current active owned hero.");
            await _connection.SendAsync(message, _stop.Token).ConfigureAwait(false);
            Replicas.Apply(movement);
        }
        finally { _gate.Release(); }
    }

    private void RequireApprovedWorld()
    {
        RequireCurrent();
        if (Phase != WorldHostInitializationPhase.InitialWorldUploadApproved || !_connection.HostUploadApproved)
            throw new InvalidOperationException("Live world operations require the approved host upload.");
    }
}
