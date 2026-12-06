using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Connection;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>One ambient scan on the actual first-instruction lifetime. The
/// preview validates factory placement/reservations without advancing live RNG.</summary>
public sealed class WorldHostAmbientPopulation
{
    private readonly WorldAmbientPopulationScan _scan;
    private readonly WorldHostAmbientCreatureFactory _factory;
    private int _requestedAtIssued = -1;
    public bool IsCompleted { get; private set; }
    public int Created => _factory.Created.Count;
    public IReadOnlyList<uint> References => _factory.Created;
    public IReadOnlyList<GoldMessage> Publications => _factory.Publications;
    public int Planned { get; private set; }

    internal WorldHostAmbientPopulation(WorldScriptExecutionContext context,
        WorldScriptCreatureWorld world, WorldHostStartupState startup)
    {
        _scan = new(startup.AmbientPopulation.Value, startup.SectorIndex, startup.SectorGrid);
        _factory = world.AmbientFactory(context);
    }

    internal async Task<bool> RunAsync(WorldHostInitializationSession session, GoldGameConnection connection,
        WorldScriptExecutionContext context, WorldScriptSectorEnvironment environment, CancellationToken token)
    {
        if (IsCompleted) return true;
        var world = (WorldScriptCreatureWorld)context.CreatureWorld!;
        _factory.BindSectorRuntime(session.Replicas.SectorWork.Runtime);
        var terrain = world.Terrain ?? throw new InvalidOperationException("Ambient scan requires the actual shared terrain.");
        if (context.CurrentSector is not null || context.IsExecutingStartup || context.IsInvalidated || !context.PostStartup.IsCompleted)
            throw new InvalidOperationException("Ambient scan needs valid completed campaign work outside a running callback.");
        var (planned, expectedRandomState) = _scan.Preview(environment, world.Random, Tile, (type, x, y) =>
        {
            token.ThrowIfCancellationRequested();
            _ = _factory.Validate(type, x, y);
        });
        Planned = planned;
        if (session.References.Available < planned)
        {
            if (_requestedAtIssued != session.References.Issued)
            {
                _requestedAtIssued = session.References.Issued;
                await connection.SendAsync(Sacred.Network.Gameplay.GoldReferenceCodec.CreateRequest(1000, session.Admission.PlayerSlot), token).ConfigureAwait(false);
            }
            return false;
        }
        context.CurrentSector = environment; context.IsEnteringSector = true;
        try
        {
            _scan.Execute(environment, world.Random, Tile, _factory.Create);
            if (world.Random.State != expectedRandomState || Created != planned)
                throw new InvalidOperationException("Ambient generation diverged from its validated reservation/RNG plan.");
            await session.SendCallbackPublicationsAsync(Publications, 0, token).ConfigureAwait(false);
            IsCompleted = true;
            return true;
        }
        catch { context.IsInvalidated = true; connection.Stop(); throw; }
        finally { context.CurrentSector = null; context.IsEnteringSector = false; }

        SacredAmbientTile? Tile(int x, int y)
        {
            token.ThrowIfCancellationRequested();
            return terrain.Tiles.GetTile(x, y) is { } tile ? new(tile.Properties,
                new(tile.VisualElevationLeft, tile.VisualElevationTop, tile.VisualElevationRight, tile.VisualElevationBottom)) : null;
        }
    }
}
