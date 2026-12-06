using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Scripting;
using Sacred.GameplayHost.World;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.GameplayHost.Networking;

/// <summary>Loads the native scan's border, reserves real references and waits
/// for ordered creation sends. The callback and RNG are never repeated while waiting.</summary>
public sealed class WorldParticipantAmbientPopulation
{
    private readonly GoldObjectReferencePool _references;
    private readonly GoldWorldReplica _replicas;
    private readonly SacredRandomSequence _random;
    private readonly WorldAmbientPopulationScan _scan;
    private readonly SacredNetworkWorldBinding _world;
    private readonly WorldParticipantPublications _publications;
    internal WorldParticipantPublications Publications => _publications;
    internal WorldObjectAllocationCounter AllocationCounter => _factory.AllocationCounter;
    private readonly WorldAmbientCreatureFactory _factory;
    private readonly WorldParticipantDeferredContainers _containers;
    internal WorldParticipantEnteredEffects EnteredEffects { get; }
    private WorldParticipantSectorPopulation? _request;
    private Task<IReadOnlyDictionary<SectorCoord, Sector>>? _load;
    private IReadOnlyDictionary<SectorCoord, Sector>? _terrain;
    private bool _generated;
    private int _requestedAtIssued = -1;
    public WorldParticipantAmbientPopulation(WorldCreatureConstructionAssets assets, GoldObjectReferencePool references,
        GoldWorldReplica replicas, SacredSectorIndex index, SacredRandomSequence random, SacredNetworkWorldBinding world,
        IGameplayNetworkTransport transport)
    {
        (_references, _replicas, _random, _world) = (references, replicas, random, world);
        var grid = index.CreateGrid();
        _scan = new(assets.Ambient, index, grid);
        _publications = new(transport, replicas);
        _factory = new(assets, references, replicas, grid, random, _publications);
        _containers = new(assets, references, replicas, world, _publications, _factory);
        EnteredEffects = new(assets, references, world, _publications, _factory);
    }
    public bool Execute(WorldParticipantSectorPopulation request)
    {
        if (!_world.IsCurrentSession) throw new InvalidOperationException("Population belongs to a retired world session.");
        if (!ReferenceEquals(_request, request))
        {
            if (_request is not null && !_publications.IsComplete) throw new InvalidOperationException("Population cannot overtake preceding sends.");
            _request = request; _generated = false; _terrain = null;
            _load = _world.LoadPopulationTerrainAsync(request.Sector);
        }
        if (!_load!.IsCompleted) return false;
        _terrain ??= _load.GetAwaiter().GetResult();
        var environment = request.Environment ?? throw new InvalidDataException("Population requires its executed sector environment.");
        if (!_generated)
        {
            var containers = _containers.Prepare(request);
            if (containers is null) return false;
            // Preflight uses a private RNG copy. It validates every constructor and
            // counts the exact reservations before the live sequence changes.
            var (ambientCount, _) = _scan.Preview(environment, _random, Tile, (type, _, _) => _factory.Validate(type));
            var planned = EnteredEffects.Count + ambientCount + containers.Count;
            if (_references.Available < planned)
            {
                if (_requestedAtIssued != _references.Issued)
                {
                    _requestedAtIssued = _references.Issued;
                    _publications.Send(GoldReferenceCodec.CreateRequest(1000, _replicas.LocalPlayerSlot));
                }
                _ = _publications.IsComplete; // Observe send failures while grants are pending.
                return false;
            }
            if (planned > 0 && _references.Available < 500 && _requestedAtIssued != _references.Issued)
            {
                _requestedAtIssued = _references.Issued;
                _publications.Send(GoldReferenceCodec.CreateRequest(1000, _replicas.LocalPlayerSlot));
            }
            var enteredEffects = EnteredEffects.Count;
            EnteredEffects.Publish();
            _scan.Execute(environment, _random, Tile, _factory.Create);
            _containers.Publish(containers);
            _generated = true;
            Console.WriteLine($"Network sector population: sector {request.Sector}, {enteredEffects} entered effects, {ambientCount} creatures and {containers.Count} restored containers. Waiting for publication.");
        }
        return _publications.IsComplete;
    }
    private SacredAmbientTile? Tile(int x, int y)
    {
        if (x < 0 || y < 0 || !_terrain!.TryGetValue(new(x / Sector.TileCount, y / Sector.TileCount), out var sector)) return null;
        var localX = x % Sector.TileCount;
        var localY = y % Sector.TileCount;
        return new(sector.Pathing[localX, localY].Properties, sector.VisualElevation[localX, localY]);
    }
}
