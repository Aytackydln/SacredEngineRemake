using System;
using System.Numerics;
using Sacred.Engine.Platform;
using Sacred.World;
using Sacred.World.Geometry;

namespace Sacred.Engine.Scene.InGame;

public sealed partial class SacredCamera
{
    public const float WalkingBaseSpeed = 2.0f;
    public const float RunningBaseSpeed = 5.0f;
    private const float JoystickDeadzone = 0.1f;
    private const float JoystickAntiDeadzone = 0.2f;
    private const float JoystickMaximumMovementInput = 0.8f;
    private const float JoystickRotationDeadzone = 0.075f;

    private static readonly Matrix3x2 IsometricRotation = Matrix3x2.CreateRotation(-MathF.PI / 4);

    public Vector2 WorldCenter { get; private set; }
    public float SurfaceHeight { get; private set; }
    /// <summary>Render center following the actor's surface, while WorldCenter remains the movement anchor.</summary>
    public Vector2 ViewCenter => WorldCenter + _shakeWorldOffset - new Vector2(
        TerrainElevationProjection.ScreenHeight(SurfaceHeight) / IsometricProjection.StepHeight);
    public float Zoom { get; private set; } = 1.0f;
    public float ViewportZoom => _viewportZoom;
    public Vector3 EyePosition { get; private set; }
    public Matrix4x4 View { get; private set; }
    public Matrix4x4 Projection { get; private set; }

    private int _viewportWidth;
    private int _viewportHeight;
    private readonly float _worldViewHeight;
    private readonly DirectionalPathfindingController _gamepadPathfinding = new();
    private float _viewportZoom;
    private Vector2? _movementTarget;
    private float? _walkingTargetSpeed;
    internal Vector2? NavigationTarget => _movementTarget;

    internal Action<Vector2, Vector2>? ManualMovementSegment { get; set; }
    internal Func<Vector2, Vector2?>? ManualMovementAssist { get; set; }

    public Vector2 CameraSpeedUnitVector { get; private set; } = Vector2.Zero;
    public Vector2 CharacterFacingUnitVector { get; private set; } = Vector2.Zero;
    public float CurrentMovementSpeed { get; private set; }
    public float LocomotionAnimationSpeed { get; private set; } = 1.0f;
    internal bool IsWalking { get; private set; }
    public float WalkingSpeed { get; set; } = WalkingBaseSpeed;
    public float RunningSpeed { get; set; } = RunningBaseSpeed;

    private SacredCamera(int width, int height)
    {
        _viewportWidth = Math.Max(1, width);
        _viewportHeight = Math.Max(1, height);
        _worldViewHeight = _viewportHeight;
        RebuildMatrices();
    }

    public static SacredCamera CreateDefault(int width, int height) => new(width, height);

    public float GetViewportZoom(int viewportHeight) =>
        Zoom * Math.Max(1, viewportHeight) / _worldViewHeight;

    /// <summary>
    /// Updates the aspect ratio used by the 3D projection. The vertical game-world span remains fixed,
    /// so resizing changes only the horizontal extent of the 3D camera.
    /// </summary>
    public void SetViewportSize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == _viewportWidth && height == _viewportHeight)
            return;

        _viewportWidth = width;
        _viewportHeight = height;
        RebuildMatrices();
    }

    public void CenterOnTile(float x, float y, float? zoom = null)
    {
        WorldCenter = new Vector2(x, y);
        if (zoom is { } value)
            Zoom = Math.Clamp(value, 0.25f, 3.0f);
        RebuildMatrices();
    }

    /// <summary>Sets an export view without the interactive camera's zoom limits.</summary>
    public void SetExportView(float x, float y, float zoom)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(zoom) || zoom <= 0)
            throw new ArgumentOutOfRangeException(nameof(zoom));
        WorldCenter = new Vector2(x, y);
        Zoom = zoom;
        RebuildMatrices();
    }

    public Vector2 ScreenToWorld(Vector2 screenPosition, int viewportWidth, int viewportHeight) =>
        IsometricProjection.ScreenToWorld(screenPosition, ViewCenter, GetViewportZoom(viewportHeight), viewportWidth, viewportHeight);

    public void SetSurfaceHeight(float height)
    {
        if (SurfaceHeight == height) return;
        SurfaceHeight = height;
        RebuildMatrices();
    }

    public void MoveTo(Vector2 worldTarget)
    {
        _movementTarget = worldTarget;
        _walkingTargetSpeed = null;
    }

    internal void WalkTo(Vector2 worldTarget, float tilesPerSecond)
    {
        _movementTarget = worldTarget;
        _walkingTargetSpeed = tilesPerSecond;
    }

    public void RotateToward(Vector2 direction)
    {
        if (direction.LengthSquared() > float.Epsilon)
            CharacterFacingUnitVector = Vector2.Normalize(direction);
    }

    public void StopMoving()
    {
        _movementTarget = null;
        _walkingTargetSpeed = null;
        _gamepadPathfinding.Reset();
        CameraSpeedUnitVector = Vector2.Zero;
        CurrentMovementSpeed = 0.0f;
    }

    public void UpdateFromInput(
        InputState input,
        float dt,
        WorldCollisionResolver collision,
        CollisionCheatMode collisionMode = CollisionCheatMode.Walk,
        float movementSpeedMultiplier = 1.0f) =>
        UpdateFromInput(
            input,
            dt,
            collision,
            collisionMode,
            movementSpeedMultiplier,
            MovementInputAvailability.All);

    internal void UpdateFromInput(
        InputState input,
        float dt,
        WorldCollisionResolver collision,
        CollisionCheatMode collisionMode,
        float movementSpeedMultiplier,
        MovementInputAvailability movementInput)
    {
        var previousWorldCenter = WorldCenter;
        var previousZoom = Zoom;
        movementSpeedMultiplier = float.IsFinite(movementSpeedMultiplier)
            ? Math.Clamp(movementSpeedMultiplier, 0.25f, 4.0f)
            : 1.0f;
        IsWalking = input.IsWalkModifierDown;
        var baseSpeed = (IsWalking ? WalkingSpeed : RunningSpeed) * movementSpeedMultiplier;
        var delta = MovementDirection(
            input,
            movementInput,
            out var joystickMovementScale,
            out var joystickRotationOnly);
        ApplyConsoleMovement(ref delta, ref joystickMovementScale, ref joystickRotationOnly);
        CurrentMovementSpeed = 0.0f;
        LocomotionAnimationSpeed = 1.0f;

        if (input.IsDefendDown)
        {
            _movementTarget = null;
            CameraSpeedUnitVector = Vector2.Zero;
            if (delta.LengthSquared() > 0.0f)
                RotateToward(delta);
            else if (joystickRotationOnly.LengthSquared() > 0.0f)
                RotateToward(joystickRotationOnly);
        }
        else if (joystickRotationOnly.LengthSquared() > 0.0f)
        {
            _movementTarget = null;
            RotateToward(joystickRotationOnly);
        }

        if (input.IsDefendDown)
        {
            // Movement input is consumed as facing input while guarding.
        }
        else if (delta.LengthSquared() > 0)
        {
            _movementTarget = null;
            if (ManualMovementAssist?.Invoke(delta) is { } assistedDirection)
            {
                _gamepadPathfinding.Reset();
                MoveInDirection(assistedDirection, baseSpeed * (joystickMovementScale > 0 ? joystickMovementScale : 1),
                    dt, collision, collisionMode);
            }
            else if (joystickMovementScale > 0.0f)
            {
                var speed = baseSpeed * joystickMovementScale;
                if (collisionMode is CollisionCheatMode.Fly or CollisionCheatMode.NoClip)
                {
                    _gamepadPathfinding.Reset();
                    MoveInDirection(delta, speed, dt, collision, collisionMode);
                }
                else if (_gamepadPathfinding.TryGetWaypoint(WorldCenter, delta, collision, out var waypoint))
                    MoveInDirection(waypoint - WorldCenter, speed, dt, collision, CollisionCheatMode.Walk);
                else
                    RotateToward(delta);
            }
            else
            {
                _gamepadPathfinding.Reset();
                MoveInDirection(delta, baseSpeed, dt, collision, collisionMode);
            }
        }
        else if (_movementTarget is { } target)
        {
            _gamepadPathfinding.Reset();
            IsWalking |= _walkingTargetSpeed.HasValue;
            MoveTowardTarget(target, _walkingTargetSpeed ?? baseSpeed, dt, collision, collisionMode);
        }
        else
        {
            _gamepadPathfinding.Reset();
            CameraSpeedUnitVector = Vector2.Zero;
        }

        if (CurrentMovementSpeed > 0.0f)
            LocomotionAnimationSpeed = CurrentMovementSpeed / (IsWalking ? WalkingSpeed : RunningSpeed);

        if (input.IsDown(VirtualKey.Q)) Zoom *= MathF.Pow(0.985f, dt * 60f);
        if (input.IsDown(VirtualKey.E)) Zoom *= MathF.Pow(1.015f, dt * 60f);

        var rightStickZoom = ApplyDeadzone((float)input.RightJoystickY);
        if (rightStickZoom != 0.0f)
            Zoom *= MathF.Pow(1.015f, rightStickZoom * dt * 60f);

        var mouseWheelDelta = input.ConsumeMouseWheelDelta();
        if (mouseWheelDelta != 0)
            Zoom *= MathF.Pow(1.12f, mouseWheelDelta / 120.0f);

        Zoom = Math.Clamp(Zoom, 0.25f, 3.0f);

        if (WorldCenter != previousWorldCenter || Zoom != previousZoom)
            RebuildMatrices();
    }

    private void MoveInDirection(
        Vector2 direction,
        float speed,
        float dt,
        WorldCollisionResolver collision,
        CollisionCheatMode collisionMode)
    {
        if (direction.LengthSquared() <= float.Epsilon)
            return;

        ApplyMovement(
            WorldCenter + Vector2.Normalize(direction) * speed * dt,
            collision,
            speed,
            dt,
            collisionMode);
    }

    private void MoveTowardTarget(
        Vector2 target,
        float speed,
        float dt,
        WorldCollisionResolver collision,
        CollisionCheatMode collisionMode)
    {
        var delta = target - WorldCenter;
        var distance = delta.Length();
        if (distance <= float.Epsilon)
        {
            _movementTarget = null;
            CameraSpeedUnitVector = Vector2.Zero;
            return;
        }

        var step = speed * dt;
        if (step >= distance)
        {
            var movement = ApplyMovement(target, collision, speed, dt, collisionMode);
            if (movement.ReachedIntendedEnd || !movement.Moved)
                _movementTarget = null;
            return;
        }

        var stepMovement = ApplyMovement(
            WorldCenter + delta / distance * step,
            collision,
            speed,
            dt,
            collisionMode);
        if (!stepMovement.Moved)
            _movementTarget = null;
    }

    private MovementResult ApplyMovement(
        Vector2 intendedEnd,
        WorldCollisionResolver collision,
        float requestedSpeed,
        float dt,
        CollisionCheatMode collisionMode)
    {
        var start = WorldCenter;
        var resolved = collisionMode switch
        {
            CollisionCheatMode.NoClip => intendedEnd,
            CollisionCheatMode.Fly => collision.ResolveFlightMovement(start, intendedEnd),
            _ when _movementTarget is null && ManualMovementSegment is { } onSegment =>
                collision.ResolveMovement(start, intendedEnd, onSegment),
            _ => collision.ResolveMovement(start, intendedEnd)
        };
        var actualDelta = resolved - start;
        WorldCenter = resolved;
        var actualDistance = actualDelta.Length();
        if (actualDistance > float.Epsilon)
        {
            CameraSpeedUnitVector = actualDelta / actualDistance;
            CharacterFacingUnitVector = CameraSpeedUnitVector;
            CurrentMovementSpeed = dt > float.Epsilon
                ? MathF.Min(requestedSpeed, actualDistance / dt)
                : requestedSpeed;
        }
        else
        {
            CameraSpeedUnitVector = Vector2.Zero;
        }

        return new MovementResult(
            actualDistance > float.Epsilon,
            Vector2.DistanceSquared(resolved, intendedEnd) <= 0.000001f);
    }

    private static Vector2 MovementDirection(
        InputState input,
        MovementInputAvailability movementInput,
        out float joystickMovementScale,
        out Vector2 joystickRotationOnly)
    {
        joystickMovementScale = 0.0f;
        joystickRotationOnly = Vector2.Zero;
        var joystick = new Vector2((float)input.LeftJoystickX, -(float)input.LeftJoystickY);
        var joystickLengthSquared = joystick.LengthSquared();
        if (movementInput.Controller && joystickLengthSquared > JoystickDeadzone * JoystickDeadzone)
        {
            var joystickLength = MathF.Min(MathF.Sqrt(joystickLengthSquared), 1.0f);
            joystickMovementScale = ApplyMovementStickResponse(joystickLength);
            return Vector2.Transform(joystick / MathF.Sqrt(joystickLengthSquared), IsometricRotation);
        }
        if (movementInput.Controller && joystickLengthSquared >= JoystickRotationDeadzone * JoystickRotationDeadzone)
            joystickRotationOnly = Vector2.Transform(joystick, IsometricRotation);

        var delta = Vector2.Zero;

        if (!movementInput.Keyboard)
            return delta;

        if (input.IsDown(VirtualKey.Left) || input.IsDown(VirtualKey.A))
        {
            delta.X -= 1;
            delta.Y += 1;
        }

        if (input.IsDown(VirtualKey.Right) || input.IsDown(VirtualKey.D))
        {
            delta.X += 1;
            delta.Y -= 1;
        }

        if (input.IsDown(VirtualKey.Up) || input.IsDown(VirtualKey.W))
        {
            delta.X -= 1;
            delta.Y -= 1;
        }

        if (input.IsDown(VirtualKey.Down) || input.IsDown(VirtualKey.S))
        {
            delta.X += 1;
            delta.Y += 1;
        }

        return delta;
    }

    private static float ApplyDeadzone(float value) =>
        MathF.Abs(value) < JoystickDeadzone ? 0.0f : value;

    private static float ApplyMovementStickResponse(float inputMagnitude)
    {
        var normalizedInput = Math.Clamp(
            (inputMagnitude - JoystickDeadzone) /
            (JoystickMaximumMovementInput - JoystickDeadzone),
            0.0f,
            1.0f);
        return JoystickAntiDeadzone + normalizedInput * (1.0f - JoystickAntiDeadzone);
    }

    private readonly record struct MovementResult(bool Moved, bool ReachedIntendedEnd);

    private void RebuildMatrices()
    {
        _viewportZoom = Zoom * _viewportHeight / _worldViewHeight;
        // Original Sacred style: no map rotation; pre-rendered terrain determines the perspective.
        // Terrain renders in absolute isometric pixels. Models must use that same
        // space or every model becomes camera-relative to the player tile grid.
        var center = IsometricProjection.WorldToModel(WorldCenter + _shakeWorldOffset);
        var target = new Vector3(center, TerrainElevationProjection.ModelVerticalWorldOffset(SurfaceHeight));
        var eye = target + new Vector3(0f, -650f, 650f);
        EyePosition = eye;
        View = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitZ);

        // Preserve the original vertical game-world span. Deriving only the width from the current aspect
        // ratio prevents both stretching and vertical camera zoom when the window is resized.
        var halfH = _worldViewHeight * 0.5f / Zoom;
        var halfW = halfH * _viewportWidth / _viewportHeight;
        // Direct3D's viewport already maps positive clip-space Y toward the top of the screen.
        // Reversing the orthographic top and bottom here inverted all Z-up model geometry.
        Projection = Matrix4x4.CreateOrthographicOffCenter(-halfW, halfW, -halfH, halfH, 0.1f, 5000f);
    }
}
