using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

public sealed partial class WorldHostInitializationSession
{
    private readonly WorldHostInitialInterest _initialInterest = new();
    public GoldSectorInterestRequest? InitialWorldInterest => _initialInterest.Request;

    public Task RequestInitialInterestAsync(string installation, CancellationToken token = default) =>
        _initialInterest.RequestAsync(this, _connection, _gate, _stop.Token, token);

    /// <summary>Send the next confirmed neighborhood request for either approved host path.</summary>
    public async Task SendMinimalSectorInterestAsync(GoldSectorInterestRequest request)
    {
        await _gate.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            if (Phase is not (WorldHostInitializationPhase.MinimalUploadApproved or WorldHostInitializationPhase.InitialWorldUploadApproved) || !_connection.HostUploadApproved ||
                !Replicas.SectorInterest.IsConfirmed)
                throw new InvalidOperationException("Host sector interest requires an approved upload and a confirmed previous neighborhood.");
            Replicas.BeginSectorInterest(request);
            await _connection.SendAsync(request.CreateMessage(Admission.PlayerSlot), _stop.Token).ConfigureAwait(false);
            if (Phase == WorldHostInitializationPhase.InitialWorldUploadApproved)
                await RetireDepartedSectorsAsync(request).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task RetireDepartedSectorsAsync(GoldSectorInterestRequest request)
    {
        try
        {
            await WorldHostSectorDeparture.RunAsync(this, _connection, request,
                batch => _observeHostBatch?.Invoke(batch), _log, _stop.Token).ConfigureAwait(false);
        }
        catch
        {
            Startup!.Execution.IsInvalidated = true;
            _connection.Stop();
            throw;
        }
    }
}
