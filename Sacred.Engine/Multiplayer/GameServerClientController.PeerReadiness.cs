using System;
using System.Threading.Tasks;
using Sacred.Network.Connection;
using Sacred.Network.Gameplay;

namespace Sacred.Engine.Multiplayer;

internal sealed partial class GameServerClientController
{
    public Task SendPeerReadyAsync()
    {
        var flags = IsFirstHostApproved
            ? _hostSession!.GetApprovedPeerReadinessFlags(WorldReplicas)
            : GetParticipantPeerReadinessFlags();
        return SendPeerReadyForSessionAsync(_connection!, PlayerSlot, flags);
    }

    private uint GetParticipantPeerReadinessFlags()
    {
        var replicas = WorldReplicas;
        if (replicas.WorldTriggers.Pending.Count != 0)
            throw new InvalidOperationException($"Peer readiness requires native trigger world effects: {replicas.WorldTriggers.Pending.Count} pending. Inspect set server resources before retrying.");
        if (!IsParticipantWorldApproved || replicas.LocalPlayerSlot == 0 || replicas.Sectors.Count == 0 || !replicas.WorldBanks.IsComplete)
            throw new InvalidOperationException("Peer readiness requires approved character upload, confirmed world sectors and all four native world banks.");
        if (!replicas.SectorWork.IsComplete)
            throw new InvalidOperationException($"Peer readiness requires completion of requested native sector work: {replicas.SectorWork.PendingCount} pending, {replicas.SectorWork.FailedCount} failed. Inspect set server work before retrying.");
        return replicas.Session.GameFlags ?? 0;
    }

    private async Task SendPeerReadyForSessionAsync(GoldGameConnection connection, byte slot, uint flags)
    {
        var statistics = _startupStatistics ?? throw new InvalidOperationException("Peer readiness requires the selected character's startup statistics.");
        await connection.SendAsync(GoldPlayerStatisticsCodec.Create(slot, statistics)).ConfigureAwait(false);
        EngineLog.WriteLine($"Network: slot {slot} sent saved startup statistics before peer readiness.");
        if (GoldSessionGameFlagsCodec.IsCampaignGame(flags))
        {
            await connection.SendAsync(GoldTeamCodec.CreateCampaignJoin(slot)).ConfigureAwait(false);
            EngineLog.WriteLine($"Network: slot {slot} sent campaign team join before peer readiness.");
        }
        await connection.SendAsync(GoldWorldEntryCodec.CreatePeerReady(slot)).ConfigureAwait(false);
    }

    public void RetainPublishedStartupStatistics()
    {
        if (IsWorldApproved && _startupStatistics is { } statistics)
            WorldReplicas.Statistics.RetainLocalPublication(statistics);
    }
}
