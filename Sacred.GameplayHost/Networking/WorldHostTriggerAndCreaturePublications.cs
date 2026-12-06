using Sacred.GameplayHost.Scripting;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>Collect trigger messages and complete creature publications after each Init command.</summary>
internal sealed class WorldHostTriggerAndCreaturePublications
{
    private readonly IReadOnlyList<GoldMessage> _triggers;
    private readonly IReadOnlyList<WorldScriptCreaturePreparation>? _creatures;
    private int _nextTrigger;
    private int _nextCreature;

    public WorldHostTriggerAndCreaturePublications(WorldHostStartupState startup)
    {
        _triggers = startup.Triggers.Publications;
        _creatures = startup.Objects.Creatures?.Prepared;
        _nextTrigger = _triggers.Count;
        _nextCreature = _creatures?.Count ?? 0;
    }

    public void AppendTo(List<GoldMessage> publications)
    {
        while (_nextTrigger < _triggers.Count)
            publications.Add(_triggers[_nextTrigger++]);
        if (_creatures is not null)
            while (_nextCreature < _creatures.Count)
                publications.AddRange(_creatures[_nextCreature++].Publications);
    }
}
