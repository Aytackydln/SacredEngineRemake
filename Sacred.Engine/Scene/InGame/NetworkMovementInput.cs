using System;
using System.Numerics;
using Sacred.Engine.Multiplayer;
using Sacred.Engine.Platform;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World;
using Sacred.World.Networking;

namespace Sacred.Engine.Scene.InGame;

/// <summary>Uses offline navigation controls with owned native packet publication.</summary>
internal sealed class NetworkMovementInput
{
    private readonly SacredCamera _camera;
    private readonly SacredNetworkWorldBinding _world;
    private readonly WorldCollisionResolver _collision;
    private readonly WorldElevationSampler _elevation;
    private readonly ClickToMoveController _click = new();
    private readonly PostStairsMovementInputGate _gate = new();
    private readonly NetworkMovementPublisher _publisher;
    private readonly NetworkWorldObjectInput _objects;
    private readonly NetworkTraversal _traversal;
    private readonly NetworkMeleeInput _melee;
    private Vector2 _lastReported;
    private uint? _lastFacingBits;
    public string Status => _publisher.Error is { } error ? "movement failed: " + error : $"interactive movement ready; {_publisher.SentCount} owned movement messages sent";

    public NetworkMovementInput(SacredCamera camera, SacredNetworkWorldBinding world, WorldStreamer streamer,
        GameServerClientController client, InputState input, DoorSceneController doors, SacredWorldArchive archive, IndoorSceneState indoors)
    {
        (_camera, _world) = (camera, world);
        _traversal = new(world, streamer, archive, indoors);
        _collision = new(streamer, () => _traversal.ActiveFloor, world.DoorStates.States)
            { VisibleWorldProvider = () => world.VisibleWorld, SectorReadyProvider = world.CanNavigateSector,
                SurfaceLevelProvider = () => _traversal.Surface };
        _elevation = new(streamer) { VisibleWorldProvider = () => world.VisibleWorld, ActiveIndoorGroup = () => _traversal.ActiveFloor };
        _publisher = new(client, world);
        _objects = new(doors, camera, _click, _collision);
        _melee = new(camera, world, _collision, _click, client);
        _lastReported = world.LocalPosition;
        _traversal.Reset(_lastReported);
        _gate.BlockUntilNewInput(input);
    }

    public void NavigateTo(Vector2 target)
    {
        if (_world.Replicas.Session.IsPaused == true) throw new InvalidOperationException("Navigation waits for the server to resume.");
        if (_world.LocalHero.IsDead) throw new InvalidOperationException("Navigation waits for the server to revive the player.");
        if (_world.LocalHero.Creature?.IsSleeping == true) throw new InvalidOperationException("Navigation waits for the native wake state.");
        _melee.CancelApproach(); _objects.CancelApproach(); _click.NavigateTo(_camera, _collision, target, CollisionCheatMode.Walk);
    }
    public void Stop() { _melee.CancelApproach(); _objects.CancelApproach(); _click.StopMoving(); _camera.StopMoving(); }
    internal bool QueueTeleport(Vector2 destination)
    {
        if (_publisher.Error is not null || _world.Replicas.Session.IsPaused == true ||
            _world.LocalHero.IsDead || _world.LocalHero.Creature?.IsSleeping == true || !_traversal.QueueTeleport(destination))
            return false;
        Stop();
        return true;
    }
    public void Suspend() { _melee.CancelApproach(); _objects.ClearHover(); _click.StopMoving(); _camera.StopMoving(); }
    public bool HasObjectHover => _objects.HasHover;
    internal bool HasClearThreatPath(Vector2 source, Vector2 target) => _collision.HasClearFlightPath(source, target);
    public Func<bool>? ControllerInteractionPressed { get; init; }
    public Func<Vector2, int, int, GoldReplicatedObject?>? SelectAttackTarget { get; init; }
    public Func<bool>? HasRangedWeapon { get; init; }
    internal Func<GoldReplicatedObject?>? CurrentAttackTarget { get; init; }
    internal Func<GoldReplicatedObject, NetworkMeleeProfile?>? ResolveMeleeProfile { get; init; }
    internal Func<uint, GoldReplicatedObject?>? ResolveAttackTarget { init => _melee.ResolveTarget = value; }
    internal Func<GoldReplicatedObject, uint, GoldMessage?>? ResolveMeleeDamage
        { init => _melee.ResolveDamage = value; }
    internal void QueueMelee(GoldReplicatedObject target, bool inPlace)
    {
        Stop();
        _melee.Queue(target, inPlace);
    }

    internal bool TryAttackAt(Vector2 pointer, int width, int height, bool inPlace)
    {
        if (SelectAttackTarget?.Invoke(pointer, width, height) is not { } target) return false;
        if (HasRangedWeapon?.Invoke() == true)
        {
            EngineLog.WriteLine("Network attack: the equipped ranged weapon requires the bow action path.");
            return true;
        }
        QueueMelee(target, inPlace);
        EngineLog.WriteLine($"Network attack click: ref {target.BaseState.ObjectReference}, {(inPlace ? "in place" : "approach")}.");
        return true;
    }
    public string InteractionStatus => _objects.Status;
    public float SynchronizeFloor(Vector2 position)
    {
        _traversal.SynchronizeFloor(position);
        return _elevation.SampleHeightOrZero(position);
    }
    public bool Interact(uint reference) => !_world.LocalHero.IsDead && _objects.Request(reference);

    public void Update(InputState input, int width, int height, Func<Vector2, Vector2> outputToViewport,
        float deltaSeconds, bool allowInput = true)
    {
        if (!_world.IsCurrentSession || _publisher.Error is not null || _world.Replicas.Session.IsPaused == true) return;
        var reportedFacing = _world.LocalHero.FacingBits ?? _world.LocalHero.BaseState.Word28;
        if (reportedFacing != _lastFacingBits)
            _camera.RotateToward(SacredNetworkFacing.ToTileDirection(reportedFacing));
        if (_world.LocalPosition != _lastReported || _traversal.ActiveFloor?.SurfaceLevel !=
            (_world.LocalHero.BaseState.Surface == 0 ? (byte?)null : _world.LocalHero.BaseState.Surface))
        {
            var reported = _world.LocalPosition;
            _camera.CenterOnTile(reported.X, reported.Y);
            _click.StopMoving();
            _traversal.Reset(reported);
        }
        _melee.Advance(deltaSeconds);
        if (_world.LocalHero.IsDead)
        {
            Stop(); _objects.ClearHover();
            _lastReported = _world.LocalPosition; _lastFacingBits = reportedFacing;
            return;
        }
        if (_world.LocalHero.Creature?.IsSleeping == true)
        {
            Stop(); _objects.ClearHover();
            _publisher.Update(_camera.WorldCenter, _camera.WorldCenter, _camera.CharacterFacingUnitVector, false, false, deltaSeconds);
            _lastReported = _world.LocalPosition; _lastFacingBits = reportedFacing;
            return;
        }
        var start = _camera.WorldCenter;
        if (_traversal.HasPendingRelocation)
        {
            _traversal.Update(_camera, start, _publisher);
            _lastReported = _world.LocalPosition;
            _lastFacingBits = _world.LocalHero.FacingBits ?? _world.LocalHero.BaseState.Word28;
            _camera.SetSurfaceHeight(_elevation.SampleHeightOrZero(_camera.WorldCenter));
            return;
        }
        var availability = _gate.Update(input);
        if (input.UiWantsKeyboard || !allowInput) availability = availability with { Keyboard = false, Controller = false };
        if (input.UiWantsMouse || !allowInput)
        {
            availability = availability with { Mouse = false };
            input.DiscardUiCapturedPointerEvents();
        }
        if (!allowInput) Suspend();
        var manual = _camera.GetManualDirection(input, availability) != Vector2.Zero;
        var control = input.IsDown(VirtualKey.Control);
        if ((manual && !control) || input.GamepadDefend || input.PendingLeftClickPosition.HasValue) _melee.CancelApproach();
        if (availability.Mouse && !input.UiWantsKeyboard && input.PendingLeftClickPosition is { } attackPointer &&
            !input.GamepadDefend && (control || !manual))
        {
            var pointer = outputToViewport(attackPointer);
            if (TryAttackAt(pointer, width, height, control))
            {
                input.TryConsumeLeftClick(out _);
                if (control) availability = new(false, false, false);
            }
            else if (control)
            {
                input.TryConsumeLeftClick(out _);
                Stop();
                var point = GameActorElevation.ScreenToWorldOnSurface(_camera, _elevation, pointer, width, height);
                _camera.RotateToward(point - _camera.WorldCenter);
                availability = new(false, false, false);
            }
        }
        var meleeTarget = _melee.HasTarget ? CurrentAttackTarget?.Invoke() : null;
        var meleeProfile = meleeTarget is not null ? ResolveMeleeProfile?.Invoke(meleeTarget) : null;
        _melee.Prepare(meleeTarget, meleeProfile);
        if (_melee.Swinging)
        {
            availability = new(false, false, false);
            input.DiscardPointerMovementEvents();
        }
        _objects.Update(input, outputToViewport(input.MousePosition), width, height, availability,
            allowInput && !input.UiWantsKeyboard && !input.UiWantsMouse,
            allowInput && !input.UiWantsKeyboard && ControllerInteractionPressed?.Invoke() == true);
        _click.Update(input, _camera, width, height, outputToViewport, _collision, _elevation,
            CollisionCheatMode.Walk, _ => _objects.Click(), deltaSeconds, availability);
        _camera.UpdateFromInput(input, deltaSeconds, _collision, CollisionCheatMode.Walk, 1, availability);
        if (!_world.TryGetMovementPosition(_camera.WorldCenter, out _))
        {
            _camera.CenterOnTile(start.X, start.Y);
            Stop();
        }
        if (allowInput && _traversal.Update(_camera, start, _publisher))
        {
            if (_traversal.StopsRoute) Stop();
            _lastReported = _world.LocalPosition;
            _lastFacingBits = _world.LocalHero.FacingBits ?? _world.LocalHero.BaseState.Word28;
            _camera.SetSurfaceHeight(_elevation.SampleHeightOrZero(_camera.WorldCenter));
            return;
        }
        var moved = Vector2.DistanceSquared(start, _camera.WorldCenter) > 0.0000001f;
        var target = _camera.NavigationTarget ?? _camera.WorldCenter + _camera.CharacterFacingUnitVector * 2;
        target = _collision.ResolveMovement(_camera.WorldCenter, target);
        if (!_world.TryGetMovementPosition(target, out _)) target = _camera.WorldCenter;
        _publisher.Update(_camera.WorldCenter, target, _camera.CharacterFacingUnitVector, moved,
            input.IsWalkModifierDown, deltaSeconds);
        var position = _camera.WorldCenter;
        var hero = _world.LocalHero;
        var facingBits = _camera.CharacterFacingUnitVector == Vector2.Zero ? hero.FacingBits ?? hero.BaseState.Word28 :
            SacredNetworkFacing.FromTileDirection(_camera.CharacterFacingUnitVector);
        if (!_world.TryGetPosition(position, out var nativePosition))
            throw new InvalidOperationException("Owned hero has no loaded, confirmed terrain.");
        _world.Replicas.PredictLocalPosition(nativePosition, facingBits);
        _melee.Publish(meleeTarget, meleeProfile, _publisher.IsStopped && !moved);
        _lastFacingBits = facingBits;
        _lastReported = _world.LocalPosition;
        _camera.SetSurfaceHeight(_elevation.SampleHeightOrZero(_camera.WorldCenter));
    }
}
