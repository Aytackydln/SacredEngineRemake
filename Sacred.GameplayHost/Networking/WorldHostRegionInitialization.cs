using Sacred.Assets.Executable;
using Sacred.Assets.GameBin;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>Private host region initialization on loaded sectors, with actual
/// entered-hero demand loading after the campaign callback. The
/// constructor baseline is established; visited flags are not final world globals.
/// Effectful callbacks remain pending until their caller services bind.</summary>
public sealed class WorldHostRegionInitialization
{
    private readonly WorldHostStartupState _startup;
    private readonly SacredSectorIndex _index;
    private readonly SacredRegionDefinitions _mapping;
    private readonly WorldScriptRegionFunctionBindings _bindings;
    private readonly byte _owner;
    private readonly List<GoldMessage> _publications = [];
    private uint? _pendingSector;
    private int? _livePublicationStart;
    public WorldScriptRegionInitialization Lifecycle { get; } = new();
    public GoldWorldRegionTable Regions { get; private set; } = GoldWorldRegionTable.CreateInitial();
    public IReadOnlyList<GoldMessage> Publications => _publications.AsReadOnly();
    public string? Blocker { get; private set; }
    public WorldHostSectorInitialization? InitialSector { get; internal set; }
    internal Dictionary<ushort, WorldScriptSectorEnvironment> SectorEnvironments { get; } = [];
    internal string? SectorEntryBlocker { get; set; }
    internal uint? FindSectorFunction(string name) => _bindings.Find(name);
    public WorldScriptRegionEntry? Entry { get; internal set; }
    internal ushort ScriptRegion(uint sector) => _index.TryGetSector(sector,out var source)
        ? _mapping.ScriptRegion(source.Environment.Region) : throw new InvalidDataException("Region entry has no original sector.");
    internal int FindEntryFunction(string name)=>FindFunction(name);

    internal WorldHostRegionInitialization(string installation, WorldHostStartupState startup, byte owner)
    {
        (_startup, _owner) = (startup, owner);
        _index = startup.SectorIndex;
        _mapping = SacredRegionDefinitions.Load(installation);
        _bindings = new(startup.Execution.Functions.Select(function => function.Name).ToArray(), SacredRegionFunctionBindingDefinitions.Load(installation));
    }

    public bool? TryInitialize(uint sector, CancellationToken token) => TryInitialize(sector, token, publishLive: false);

    internal async Task<bool?> InitializeLiveAsync(WorldHostInitializationSession session, uint sector, CancellationToken token)
    {
        _livePublicationStart ??= _publications.Count;
        var result = TryInitialize(sector, token, publishLive: true);
        if (result is null) return null;
        await session.SendCallbackPublicationsAsync(_publications, _livePublicationStart.Value, token).ConfigureAwait(false);
        _livePublicationStart = null;
        return result;
    }

    private bool? TryInitialize(uint sector, CancellationToken token, bool publishLive)
    {
        token.ThrowIfCancellationRequested();
        if (_startup.Execution.IsInvalidated || !_startup.Execution.StartupCompleted)
            throw new InvalidOperationException("Region initialization needs completed valid startup.");
        if (_pendingSector is { } pending && pending != sector)
            throw new InvalidOperationException($"Region callback for sector {pending} is still pending.");
        var services = new WorldScriptRegionInitializationServices(ReadRegion, _mapping.ScriptRegion,
            raw => Regions.GetFlags(raw), (raw, mask) =>
            {
                Regions = Regions.WithFlags(raw, mask, true);
                _publications.Add(GoldWorldRegionFlagsCodec.Create(_owner, raw, mask, true));
            }, _bindings.Find, FindFunction, index => Invoke(index, token, publishLive));
        Blocker = null;
        var result = Lifecycle.HasPendingCallback ? Lifecycle.Continue(services) : Lifecycle.TryInitialize(sector, true, true, services);
        _pendingSector = result is null ? sector : null;
        return result;
    }
    private byte ReadRegion(uint sector)
    {
        if (!_index.TryGetSector(sector, out var source)) throw new InvalidDataException("Region sector is absent from original KEYX.");
        var creatures = _startup.Objects.Creatures;
        if (creatures?.Terrain?.Tiles.IsLoaded(sector) != true)
        {
            if (creatures?.Terrain is not { } terrain || !_startup.Execution.PostStartup.IsCompleted ||
                !creatures.IsEnteredHeroReference(_owner) || !creatures.Factory.Actors.TryGetValue(_owner,out var hero) || hero.Base.Sector != sector)
                throw new NotSupportedException("Region initialization first requires the reached sector demand-load/patch effects.");
            _ = terrain.Tiles.GetTile(SacredWorldCoordinates.WorldToTile(hero.Base.X), SacredWorldCoordinates.WorldToTile(hero.Base.Y))
                ?? throw new InvalidDataException("Initial host sector has no original destination tile.");
        }
        return source.Environment.Region;
    }
    private int FindFunction(string name)
    {
        for (var index = 0; index < _startup.Execution.Functions.Count; index++)
            if (WorldScriptNameComparer.Instance.Equals(_startup.Execution.Functions[index].Name, name)) return index;
        return -1;
    }
    private bool Invoke(ushort index, CancellationToken token, bool publishLive)
    {
        var triggers = _startup.Triggers.Publications;
        var creatures = _startup.Objects.Creatures?.Prepared;
        var quests = _startup.Execution.Quests?.ActivationPublications;
        var scriptMessages = _startup.Execution.RegionScriptPublications;
        var triggerIndex = triggers.Count;
        var actorIndex = creatures?.Count ?? 0;
        var questIndex = quests?.Count ?? 0;
        var scriptIndex = scriptMessages.Count;
        var completed = WorldScriptRegionCallbackProfile.TryInvoke(_startup.Execution, index, token, out var blocker,
            publishLive ? AppendCommandPublications : null);
        Blocker = blocker;
        return completed;

        void AppendCommandPublications()
        {
            while (triggerIndex < triggers.Count) _publications.Add(triggers[triggerIndex++]);
            if (creatures is not null)
                while (actorIndex < creatures.Count) _publications.AddRange(creatures[actorIndex++].Publications);
            if (quests is not null)
                while (questIndex < quests.Count) _publications.Add(quests[questIndex++]);
            while (scriptIndex < scriptMessages.Count) _publications.Add(scriptMessages[scriptIndex++]);
        }
    }
}
