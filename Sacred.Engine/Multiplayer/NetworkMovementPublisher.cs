using System;
using System.Numerics;
using System.Threading.Tasks;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

/// <summary>Publishes owned routes, stops and stationary facing, preserving the peer's animation clock on route refreshes.</summary>
internal sealed class NetworkMovementPublisher(GameServerClientController client, SacredNetworkWorldBinding world)
{
    private const float RouteRefreshSeconds = 0.1f;
    private Task? _send;
    private bool _started;
    private uint _lastAction;
    private float _elapsed;
    private uint _lastFacing = world.LocalHero.FacingBits ?? world.LocalHero.BaseState.Word28;
    public string? Error { get; private set; }
    public int SentCount { get; private set; }
    internal bool IsStopped => Error is null && !_started && (_send is null || _send.IsCompletedSuccessfully);
    private bool CanPublish => Error is null && world.IsCurrentSession && client.IsWorldApproved &&
        world.Replicas.Session.IsPaused != true;

    public bool TryRelocate(GoldObjectPosition destination, Vector2 facing)
    {
        if (!CanPublish || _send is { IsCompleted: false }) return false;
        try
        {
            _send?.GetAwaiter().GetResult();
            var facingBits = ResolveFacing(world.LocalHero, facing);
            var message = GoldObjectPositionCodec.Create(world.PlayerSlot, world.PlayerSlot, destination, facingBits);
            PublishMovement(message, moving: false, facingBits);
            return true;
        }
        catch (Exception error)
        {
            Error = error.Message;
            EngineLog.WriteLine("Network relocation failed: " + Error);
            return false;
        }
    }

    public void Update(Vector2 position, Vector2 target, Vector2 facing, bool moving, bool walking, float deltaSeconds)
    {
        if (!CanPublish) return;
        try
        {
            _elapsed += deltaSeconds;
            if (_send is { IsCompleted: false }) return;
            _send?.GetAwaiter().GetResult();
            _send = null;
            var actor = world.LocalHero;
            if (actor.Creature?.IsSleeping == true)
            {
                _started = false; _elapsed = 0; _lastFacing = actor.FacingBits ?? actor.BaseState.Word28;
                return;
            }
            if (!world.TryGetPosition(position, out var location))
                throw new InvalidOperationException("Movement left loaded, confirmed terrain.");
            var facingBits = ResolveFacing(actor, facing);
            GoldMessage? message = null;
            if (moving)
            {
                var action = walking ? 1u : 2u;
                var starting = !_started || action != _lastAction;
                if (starting || _elapsed >= RouteRefreshSeconds)
                {
                    var current = new GoldMovementPoint(location.X, location.Y);
                    var end = Native(target);
                    message = GoldMovementPacketCodec.CreateMovement(world.PlayerSlot, world.PlayerSlot, client.LocalMovementControl,
                        location, GoldMovementPacketCodec.CreatePath(action, actor.Creature!.Word200, 0, [current, end], 0));
                    if (starting)
                        EngineLog.WriteLine($"Network input: {(walking ? "walk" : "run")} started for owned ref {world.PlayerSlot}, target {target.X:0.###}/{target.Y:0.###}.");
                }
                _lastAction = action;
            }
            else if (_started || facingBits != _lastFacing)
            {
                message = GoldMovementPacketCodec.CreateEnd(world.PlayerSlot, world.PlayerSlot, location, facingBits, 0);
                EngineLog.WriteLine($"Network input: owned ref {world.PlayerSlot} {(_started ? "stopped" : "turned in place")} at {position.X:0.###}/{position.Y:0.###}, facing {BitConverter.UInt32BitsToSingle(facingBits):0.###} degrees.");
            }
            if (message is null) return;
            PublishMovement(message, moving, facingBits);
        }
        catch (Exception error) { Error = error.Message; EngineLog.WriteLine("Network movement failed: " + Error); }
    }

    private void PublishMovement(GoldMessage message, bool moving, uint facingBits)
    {
        _send = client.SendOwnedMovementAsync(message);
        world.Replicas.Apply(GoldGameEventDecoder.Decode(message));
        _started = moving;
        _lastFacing = facingBits;
        _elapsed = 0;
        SentCount++;
    }

    private static uint ResolveFacing(GoldReplicatedObject actor, Vector2 facing) =>
        facing == Vector2.Zero ? actor.FacingBits ?? actor.BaseState.Word28 : SacredNetworkFacing.FromTileDirection(facing);

    private static GoldMovementPoint Native(Vector2 point) => new((int)MathF.Round(point.X * SacredNetworkPosition.NativeUnitsPerTile),
        (int)MathF.Round(point.Y * SacredNetworkPosition.NativeUnitsPerTile));
}
