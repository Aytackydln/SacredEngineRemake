using Sacred.Network.Connection;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>Gold's multiplayer exit releases sector-owned actors after the
/// interest request. The server decides removal versus transfer to a peer.</summary>
internal static class WorldHostSectorDeparture
{
    internal static async Task RunAsync(WorldHostInitializationSession session, GoldGameConnection connection,
        GoldSectorInterestRequest request, Action<GoldMessage[]> observeLocal, Action<string> log, CancellationToken token)
    {
        var startup = session.Startup ?? throw new InvalidOperationException("Sector departure needs the active startup world.");
        var world = startup.Objects.Creatures ?? throw new InvalidOperationException("Sector departure needs the active creature factory.");
        for (var index = 0; index < GoldSectorInterestLayout.SlotCount; index++)
        {
            var sector = request.GetLeftSector(index);
            if (sector == 0) continue;
            var local = world.EnteredObjects.Concat(startup.Objects.Objects.Select(obj => obj.BaseState));
            var departure = WorldSectorDeparture.Prepare(session.Replicas, sector, local);
            foreach (var release in departure.Releases)
                await connection.SendAsync(release, token).ConfigureAwait(false);
            world.RetireEnteredActors(startup.Execution, sector);
            startup.Objects.RetireEnteredDoors(sector);
            if (departure.LocalRemovals.Length == 0) continue;
            GoldGameDispatcher.Dispatch(departure.LocalRemovals, session.Replicas.Apply);
            observeLocal(departure.LocalRemovals);
            log($"Sector departure: sector {sector}, released {departure.Releases.Count} objects.");
        }
    }
}
