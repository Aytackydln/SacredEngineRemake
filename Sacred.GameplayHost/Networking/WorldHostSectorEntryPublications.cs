using Sacred.GameplayHost.Scripting;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>Capture the publication sources before Enter and merge newly created groups in script order.</summary>
internal sealed class WorldHostSectorEntryPublications
{
    private readonly IReadOnlyList<WorldScriptCreaturePreparation>? _creatures;
    private readonly IReadOnlyList<WorldScriptCreatedEffect>? _effects;
    private readonly IReadOnlyList<WorldScriptCreatedObject>? _objects;
    private readonly int _firstCreature;
    private readonly int _firstEffect;
    private readonly int _firstObject;

    public WorldHostSectorEntryPublications(WorldScriptExecutionContext context)
    {
        var creatures = context.CreatureWorld as WorldScriptCreatureWorld;
        _creatures = creatures?.Prepared;
        _effects = creatures?.Effects?.Created;
        _objects = (context.ObjectWorld as WorldScriptObjectWorld)?.Objects;
        _firstCreature = _creatures?.Count ?? 0;
        _firstEffect = _effects?.Count ?? 0;
        _firstObject = _objects?.Count ?? 0;
    }

    public IReadOnlyList<GoldMessage> Collect(IReadOnlyList<(int Offset, IReadOnlyList<GoldMessage> Messages)> fills)
    {
        var creatures = _creatures?.Skip(_firstCreature)
            .Select(value => (Offset: value.Blueprint.SourceOffset, Messages: value.Publications)) ?? [];
        var effects = _effects?.Skip(_firstEffect)
            .Select(value => (Offset: value.SourceOffset, Messages: (IReadOnlyList<GoldMessage>)[value.Publication])) ?? [];
        var objects = _objects?.Skip(_firstObject)
            .Select(value => (Offset: value.SourceOffset, Messages: value.EnteredPublications)) ?? [];
        return creatures.Concat(effects).Concat(objects).Concat(fills)
            .OrderBy(value => value.Offset)
            .SelectMany(value => value.Messages)
            .ToArray();
    }
}
