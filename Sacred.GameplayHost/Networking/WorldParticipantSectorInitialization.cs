using Sacred.Assets.Executable;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Retains the current Init callback and drains its effects in script order across grant and send waits.</summary>
internal sealed class WorldParticipantSectorInitialization(GoldWorldReplica replicas, WorldScriptSectorCallbacks callbacks,
    WorldParticipantSectorTriggers triggers, SacredRegionDefinitions? regions, Action<string> log)
{
    private readonly Queue<(bool Creature, int Count)> _effects = [];
    private (bool Creature, int Count) _staged;
    private WorldScriptExecutionFailure? _failure;
    public bool CallbackCompleted { get; private set; }
    public int CompletedCallbacks { get; private set; }
    public WorldParticipantRegionRequirement? PendingRegion { get; private set; }

    public bool TryInitialize(WorldScriptSectorEnvironment sector, byte region, WorldParticipantInitCreatures? creatures,
        CancellationToken token)
    {
        // Gold initRegion skips its callback when the received singleton already has bit 1.
        if (!replicas.Regions.Table!.IsInitialized(region))
        {
            var requirement = new WorldParticipantRegionRequirement(sector.Sector, region, regions?.ScriptRegion(region));
            if (PendingRegion != requirement) log("Network sector work pending: " + requirement + ".");
            PendingRegion = requirement;
            return false;
        }

        PendingRegion = null;
        try
        {
            var invoked = callbacks.Initialize(sector, token);
            CompletedCallbacks++;
            log($"Network sector initialization: {sector.Sector}, callback {(invoked ? "executed" : "absent")}; monster maximum {sector.Value.MonsterMaxCount}, levels {sector.Value.MonsterMinLevel}..{sector.Value.MonsterMaxLevel}.");
        }
        catch (WorldScriptExecutionFailure error) when (triggers.HasPending || creatures?.HasPending == true)
        {
            // Earlier effects still have to publish before a later instruction's error is reported.
            _failure = error;
        }
        if (_staged.Count != 0) _effects.Enqueue(_staged);
        _staged = default;
        CallbackCompleted = true;
        return true;
    }

    public void StageCreature() => Stage(creature: true);
    public void StageTrigger() => Stage(creature: false);

    private void Stage(bool creature)
    {
        if (_staged.Count != 0 && _staged.Creature != creature)
        {
            _effects.Enqueue(_staged);
            _staged = default;
        }
        _staged = (creature, _staged.Count + 1);
    }

    public bool TryPublish(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector,
        WorldParticipantInitCreatures? creatures, WorldParticipantPublications? publications)
    {
        while (_effects.TryPeek(out var effect))
        {
            var complete = effect.Creature
                ? creatures!.CompleteBatch(context, sector, replicas.SectorWork.Runtime.Flags.GetValueOrDefault(sector.Sector), effect.Count)
                : triggers.CompleteBatch(publications!, effect.Count);
            if (!complete) return false;
            _effects.Dequeue();
        }
        if (_failure is { } failure) throw failure;
        return true;
    }

    public void Clear()
    {
        CallbackCompleted = false;
        PendingRegion = null;
        _failure = null;
        _effects.Clear();
        _staged = default;
    }
}
