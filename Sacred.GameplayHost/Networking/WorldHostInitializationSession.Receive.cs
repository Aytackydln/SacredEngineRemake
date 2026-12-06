using Sacred.Network.Admission;
using Sacred.Network.Connection;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

public sealed partial class WorldHostInitializationSession
{
    private bool _admissionObserved;

    private async Task ReceiveAsync()
    {
        try
        {
            SetPhase(WorldHostInitializationPhase.WaitingForHostAssignment);
            await foreach (var entry in ReadHostEventsAsync().ConfigureAwait(false))
            {
                await _gate.WaitAsync(_stop.Token).ConfigureAwait(false);
                try
                {
                    if (entry is GoldConnectionClosed closed) throw new IOException(closed.Reason);
                    if (entry is GoldMessagesReceived received)
                    {
                        ApplyHostMessages(received.Messages);
                        if (ReferenceEquals(received, _consumedHostMessages)) _consumedHostMessages = null;
                        else _observeHostBatch?.Invoke(received.Messages);
                    }
                    var admission = Admission;
                    if (admission.Phase == GoldAdmissionPhase.Rejected)
                        throw new InvalidDataException($"Host admission rejected: reason {admission.RejectionReason}, mismatch 0x{admission.DataMismatchMask:X8}.");
                    // Transport state can already reflect a later queued batch.
                    // Do not require its receipt while consuming earlier notices
                    // or game messages; first consume the actual admission event.
                    if (!_admissionObserved) continue;
                    if (admission.Phase != GoldAdmissionPhase.SlotAssigned) continue;
                    var world = admission.WorldStartup;
                    if (AdmissionReceipt is not { IsCurrent: true } receipt || receipt.PlayerSlot != admission.PlayerSlot)
                        throw new InvalidOperationException($"Host initialization lost its current admission receipt after {Describe(entry)}.");
                    if (!world.AssignedClientHost || world.ParticipantStartApproved ||
                        (world.HostWorldAvailable && !_connection.HostUploadApproved))
                        throw new InvalidOperationException($"Host initialization requires an empty server first-host assignment (slot {admission.PlayerSlot}, flags 0x{admission.Flags:X2}).");
                    await AdvanceReservationsAsync(admission.PlayerSlot).ConfigureAwait(false);
                }
                finally { _gate.Release(); }
            }
            if (!_stop.IsCancellationRequested) throw new IOException("Host connection event stream ended.");
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error) { Failure = error.Message; _log($"Host initialization failed: {error.Message}"); }
        finally
        {
            _connection.Stop();
            await _connection.Completion.ConfigureAwait(false);
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Startup is not null) Startup.Execution.IsInvalidated = true;
                RegionInitialization = null;
                Character?.HeroConstruction.Invalidate();
                ActiveHero = null;
                Character = null;
                WorldSession.Clear();
                _initialInterest.ObserveReplyOrDisconnect();
                EndReservations();
                SetPhase(WorldHostInitializationPhase.Disconnected);
            }
            finally { _gate.Release(); }
        }
    }

    private static string Describe(GoldConnectionEvent entry) => entry is GoldMessagesReceived received
        ? string.Join(',', received.Messages.Select(message => $"0x{message.Opcode:X3}")) : entry.GetType().Name;

    private async IAsyncEnumerable<GoldConnectionEvent> ReadHostEventsAsync()
    {
        if (_consumedHostMessages is { } consumed) yield return consumed;
        await foreach (var entry in _connection.Events.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            yield return entry;
    }

    private void ApplyHostMessages(IReadOnlyList<GoldMessage> messages)
    {
        GoldGameDispatcher.Dispatch(messages, message =>
        {
            WorldSession.Apply(message);
            if (message is GoldSectorEntryEvent) _initialInterest.ObserveReplyOrDisconnect();
            if (message is GoldAdmissionEvent) _admissionObserved = true;
            if (message is GoldReferenceBatchEvent batch) ApplyObjectReservations(batch.Batch);
        });
    }
}
