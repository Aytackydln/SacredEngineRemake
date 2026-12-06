using System.Net;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

public sealed partial class WorldHostInitializationSession
{
    private readonly uint _triggerBound;
    private readonly Func<GoldSessionState, IPEndPoint, CancellationToken, Task> _seed;
    private readonly TaskCompletionSource _reservations = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _initialTriggerRangeRequested;
    public GoldObjectReferencePool References { get; } = new();

    public async Task WaitForReservationsAsync(CancellationToken cancellationToken = default)
    {
        await _reservations.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        RequireCurrent();
    }

    private void ApplyObjectReservations(GoldReferenceBatch batch)
    {
        References.Apply(batch);
        _log($"Host initialization: received {batch.Count} object IDs; issued {References.Issued}, available {References.Available}.");
    }

    private async Task AdvanceReservationsAsync(byte playerSlot)
    {
        if (!_initialTriggerRangeRequested)
        {
            await _seed(Replicas.Session, _connection.RemoteEndpoint ?? throw new IOException("No admitted TCP endpoint."), _stop.Token).ConfigureAwait(false);
            if (Replicas.Session.GameFlags is null) throw new InvalidDataException("Host initialization requires advertised or received session flags.");
            SetPhase(WorldHostInitializationPhase.WaitingForReservations);
            // Both native first-host captures request 2,000 trigger IDs and receive unsolicited object reservations.
            // Object reservations can arrive in a later batch.
            await _connection.SendAsync(GoldReferenceCodec.CreateTriggerRangeRequest(_triggerBound, 2000, playerSlot), _stop.Token).ConfigureAwait(false);
            _initialTriggerRangeRequested = true;
        }

        if (Replicas.TriggerReferences.Available != 0 && References.Available != 0 && !_reservations.Task.IsCompleted)
        {
            SetPhase(WorldHostInitializationPhase.ReservationsAvailable);
            _reservations.TrySetResult();
        }
    }

    private void EndReservations()
    {
        References.Clear();
        _reservations.TrySetException(new IOException(Failure ?? "Host initialization ended before reservations were available."));
    }
}
