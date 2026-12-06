using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>Collects initial-sector publications under the host operation gate.</summary>
internal sealed class WorldHostInitialWorldStaging
{
    private readonly List<GoldMessage> _callbacks = [];
    private readonly List<GoldMessage> _containers = [];

    public void AppendCallbacks(IReadOnlyList<GoldMessage> messages, int start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        for (var index = start; index < messages.Count; index++)
            _callbacks.Add(messages[index]);
    }

    public void AppendContainers(IReadOnlyList<GoldMessage> messages, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _containers.AddRange(messages);
    }

    public (GoldMessage[] Callbacks, GoldMessage[] Containers) Capture() =>
        (_callbacks.ToArray(), _containers.ToArray());
}
