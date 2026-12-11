using System;
using System.Numerics;

namespace Sacred.Engine.Scene.InGame;

internal sealed class LabResolutionTour
{
    public const float MinimumSpeed = 0.5f;
    public const float MaximumSpeed = 3.0f;
    public const float DefaultSpeed = 1.5f;

    private const float WideZoom = 0.5f;
    private const float CloseZoom = 1.5f;
    private const float ZoomCycleSeconds = 12f;
    private readonly Vector2 _center;
    private readonly float _radius;
    private float _elapsed;

    public LabResolutionTour(Vector2 start, Vector2 center)
    {
        Start = start;
        _center = center;
        _radius = Vector2.Distance(start, center);
    }

    public Vector2 Start { get; }
    public float Speed { get; set; } = DefaultSpeed;
    public bool IsPlaying { get; private set; } = true;
    public bool HasStarted { get; private set; }
    public float Zoom
    {
        get
        {
            var blend = 0.5f - 0.5f * MathF.Cos(MathF.Tau * _elapsed / ZoomCycleSeconds);
            return float.Lerp(WideZoom, CloseZoom, blend);
        }
    }

    public Vector2 Advance(Vector2 position, float deltaSeconds)
    {
        HasStarted = true;
        _elapsed = (_elapsed + deltaSeconds) % ZoomCycleSeconds;
        // Continue from the actor's current heading around the circle if movement was interrupted.
        var offset = position - _center;
        var angle = MathF.Atan2(offset.Y, offset.X) + Speed * deltaSeconds / _radius;
        var (sin, cos) = MathF.SinCos(angle);
        return _center + new Vector2(cos, sin) * _radius;
    }

    public void SetPlaying(bool playing)
    {
        IsPlaying = playing;
        if (playing)
        {
            HasStarted = false;
            _elapsed = 0;
        }
    }
}
