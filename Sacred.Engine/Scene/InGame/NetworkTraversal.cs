using System.Numerics;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.Engine.Multiplayer;
using Sacred.Network.Gameplay;
using Sacred.World;
using Sacred.World.Networking;

namespace Sacred.Engine.Scene.InGame;

/// <summary>Resolves authored transitions against the attached session and serializes them with owned movement.</summary>
internal sealed class NetworkTraversal(SacredNetworkWorldBinding world, WorldStreamer streamer,
    SacredWorldArchive archive, IndoorSceneState state)
{
    private readonly IndoorTraversalController _indoors = new(streamer, state) { VisibleWorldProvider = () => world.VisibleWorld };
    private readonly IndoorStairsTraversalController _indoorStairs = new(streamer) { VisibleWorldProvider = () => world.VisibleWorld };
    private readonly StairsTraversalController _stairs = new(archive.StairsMap);
    private readonly PortalTraversalController _portals = new(archive.Portals) { UseNativeTileCenters = true };
    private GoldObjectPosition? _pending;
    public bool StopsRoute { get; private set; }
    public bool HasPendingRelocation => _pending.HasValue;

    public IndoorTileGroup? ActiveFloor => state.ActiveGroup;
    public byte Surface => world.LocalHero.BaseState.Surface;

    public void Reset(Vector2 position)
    {
        _pending = null;
        StopsRoute = false;
        _stairs.Reset(position, Surface);
        _indoorStairs.Reset();
        _portals.Reset(position);
        SynchronizeFloor(position);
    }

    public void SynchronizeFloor(Vector2 position) => state.ActiveGroup = _indoors.ResolveFloor(position, Surface);

    public bool QueueTeleport(Vector2 destination)
    {
        if (!world.TryGetTraversalPosition(destination, 0, out var target)) return false;
        _pending = target;
        StopsRoute = true;
        _stairs.Reset(destination, 0);
        _indoorStairs.Reset();
        _portals.Reset(destination);
        return true;
    }

    public bool Update(SacredCamera camera, Vector2 start, NetworkMovementPublisher publisher)
    {
        var surface = Surface;
        if (_pending is null)
        {
            var end = camera.WorldCenter;
            if (start == end) return false;
            byte destination = surface;
            // Minimal hosts derive default-open callbacks from their own selected campaign.
            // Participants receive script-dependent relocations from the active world owner.
            var portal = world.IsMinimalHostApproved?.Invoke() == true && ObservePortal(camera, start, end, surface, out destination);
            if (!portal) _stairs.ObserveMovement(start, end, surface);
            var linkedStairs = !portal && _stairs.Update(camera, surface, out destination);
            if (portal || linkedStairs || _indoorStairs.Update(camera, ActiveFloor, out destination))
            {
                var arrival = camera.WorldCenter;
                if (!world.TryGetTraversalPosition(arrival, destination, out var target))
                {
                    camera.CenterOnTile(start.X, start.Y);
                    Reset(start);
                    StopsRoute = true;
                    return true;
                }
                if (portal)
                {
                    target = target with { X = SacredWorldCoordinates.TileCenterToWorldStartup((int)arrival.X),
                        Y = SacredWorldCoordinates.TileCenterToWorldStartup((int)arrival.Y) };
                    _stairs.Reset(arrival, destination);
                }
                else _portals.Reset(arrival);
                if (portal || linkedStairs) _indoorStairs.Reset();
                StopsRoute = true;
                _pending = target;
            }
            else if (surface <= 1)
            {
                StopsRoute = false;
                destination = _indoors.ResolveFloor(end, 1) is null ? (byte)0 : (byte)1;
                if (destination != surface && world.TryGetMovementPosition(end, out var target))
                    _pending = target with { Surface = destination };
            }
            if (_pending is null) return false;
        }
        if (publisher.TryRelocate(_pending.Value, camera.CharacterFacingUnitVector))
        {
            var position = world.LocalPosition;
            camera.CenterOnTile(position.X, position.Y);
            SynchronizeFloor(position);
            EngineLog.WriteLine($"Network traversal: sector {world.LocalHero.BaseState.Sector}, surface {Surface}, position {position}.");
            _pending = null;
        }
        else camera.CenterOnTile(start.X, start.Y);
        if (StopsRoute) camera.StopMoving();
        return true;
    }

    private bool ObservePortal(SacredCamera camera, Vector2 start, Vector2 end, byte surface, out byte destination)
    {
        _portals.ObserveMovement(start, end, surface);
        return _portals.Update(camera, surface, out destination);
    }
}
