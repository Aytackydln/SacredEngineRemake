using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

public sealed partial class WorldHostInitializationSession
{
    private bool _characterPublicationStarted;
    private bool _characterPublicationSent;

    public async Task<GoldParticipantCharacterUpload> PublishCharacterAsync(CancellationToken cancellationToken = default)
    {
        var character = await PrepareCharacterAsync(cancellationToken).ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancellationToken);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            RequireCurrent();
            var runtime = character.HeroConstruction.RuntimePublication ?? throw new InvalidOperationException("Current native character export is absent.");
            if (_characterPublicationSent) { ActiveHero!.RequireCurrent(); return runtime; }
            if (_minimalUpload is not null) throw new InvalidOperationException("The minimal host upload owns character publication.");
            if (_characterPublicationStarted) throw new InvalidOperationException("A partially sent character cannot be replayed on the same connection.");
            character.HeroConstruction.ValueSnapshots!.RequireMatch(character.HeroConstruction.Actor);
            var messages = runtime.CreateMessages();
            _characterPublicationStarted = true;
            foreach (var message in messages)
            {
                RequireCurrent();
                await _connection.SendAsync(message, linked.Token).ConfigureAwait(false);
            }
            RequireCurrent();
            ActiveHero = new(character);
            _characterPublicationSent = true;
            SetPhase(WorldHostInitializationPhase.WaitingForStartupInputs);
            _log($"Host current publication: sent {messages.Count} current messages once; {runtime.ObjectCount} owned items, hero 0x169, primary/shared 0x122. World approval and actor readiness remain pending.");
            _log($"Host active hero: bound actual factory ref {ActiveHero.Actor.Base.ObjectReference}, level {ActiveHero.Level}, evaluated pose {ActiveHero.Pose.IsEvaluated}, loaded sectors {ActiveHero.Terrain.LoadedSectorCount}; shared counter {ActiveHero.Counter.Value}.");
            return runtime;
        }
        catch
        {
            if (_characterPublicationStarted && !_characterPublicationSent) { _stop.Cancel(); _connection.Stop(); }
            throw;
        }
        finally { _gate.Release(); }
    }

    // Called under the host operation gate after the callback has committed its
    // local effects. An interrupted send leaves the delivery prefix ambiguous.
    internal async Task SendCallbackPublicationsAsync(IReadOnlyList<GoldMessage> messages,
        int start, CancellationToken token)
    {
        try
        {
            if (_initialWorldStaging is { } staged)
            {
                staged.AppendCallbacks(messages, start, token);
                return;
            }
            for (var index = start; index < messages.Count; index++)
                await _connection.SendAsync(messages[index], token).ConfigureAwait(false);
            if (_connection.HostUploadApproved && start < messages.Count)
            {
                var published = messages.Skip(start).ToArray();
                GoldGameDispatcher.Dispatch(published, Replicas.Apply);
                _observeHostBatch?.Invoke(published);
            }
        }
        catch
        {
            Startup!.Execution.IsInvalidated = true;
            _connection.Stop();
            throw;
        }
    }

    internal Task PublishSectorContainersAsync(IReadOnlyList<GoldMessage> messages, CancellationToken token)
    {
        if (_initialWorldStaging is not { } staged) return SendCallbackPublicationsAsync(messages, 0, token);
        staged.AppendContainers(messages, token);
        return Task.CompletedTask;
    }
}
