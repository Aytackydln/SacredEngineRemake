using System;
using System.Collections.Generic;
using System.Numerics;
using Sacred.Engine.Diagnostics;
using Sacred.Engine.Scene.InGame;

namespace Sacred.Engine.Scene;

internal enum LabBenchmarkKind
{
    ParticleQuality,
    CrowdedTown,
    WorldStreaming,
    EquipmentSwap,
    Teleport
}

internal sealed record LabBenchmark(
    LabBenchmarkKind Kind,
    Vector2[]? Waypoints = null,
    int AdditionalActors = 0,
    uint[]? AlternateEquipment = null,
    string? Transition = null,
    string? Campaign = null);

internal sealed class LabBenchmarkRun(LabScene scene)
{
    private const float TimeoutSeconds = 120;
    private readonly LabBenchmark _workload = scene.Benchmark ?? throw new ArgumentException("A benchmark is required.");
    private readonly Queue<LabFrameMarker> _markers = new();
    private readonly List<PresentedFrame> _frameTimes = new(4096);
    private Vector2? _lastSector;
    private uint[]? _initialEquipment;
    private int _step;
    private float _elapsed;
    private float _sinceStep;
    private float _transitionObservedAt;
    private bool _started;
    private bool _sectorLoading;
    private bool _stepPending;
    private bool _equipmentObserved;
    private long _lastSample;
    private long? _finalSample;

    public string Status { get; private set; } = "Preparing scene";
    public bool IsFinished { get; private set; }
    public long FirstSample { get; private set; }
    public IReadOnlyCollection<LabFrameMarker> Markers => _markers;
    public IReadOnlyList<PresentedFrame> FrameTimes => _frameTimes;

    public PresentedFrame? FrameFor(LabFrameMarker marker)
    {
        var low = 0;
        var high = _frameTimes.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var frame = _frameTimes[middle];
            if (frame.Sequence == marker.Sample)
                return frame;
            if (frame.Sequence < marker.Sample)
                low = middle + 1;
            else
                high = middle - 1;
        }
        return null;
    }

    public void CaptureFrameTime()
    {
        var sample = FrameProfiler.Cadence.Latest;
        if (FirstSample == 0 || sample.Sequence < FirstSample || sample.Sequence <= _lastSample ||
            sample.Sequence > _finalSample)
            return;

        _frameTimes.Add(sample);
        _lastSample = sample.Sequence;
    }

    public void Update(InGameScene world, float deltaSeconds)
    {
        if (IsFinished)
            return;

        _elapsed += deltaSeconds;
        if (_elapsed >= TimeoutSeconds)
        {
            Stop(world, "Timed out");
            return;
        }

        if (!_started)
        {
            if (!world.LabReady)
            {
                var pending = world.LabReadiness;
                if (Status != pending)
                    EngineLog.WriteLine($"Benchmark {scene.Name}: {pending}.");
                Status = pending;
                return;
            }
            if (_elapsed < 1)
                return;
            _started = true;
            _elapsed = 0;
            Status = "Running";
            FirstSample = FrameProfiler.Cadence.Latest.Sequence + 1;
            Mark("Start");
            if (_workload.AdditionalActors > 0)
                Mark($"{_workload.AdditionalActors} additional animated actors");
        }

        _sinceStep += deltaSeconds;
        switch (_workload.Kind)
        {
            case LabBenchmarkKind.ParticleQuality:
                UpdateParticles(world);
                break;
            case LabBenchmarkKind.CrowdedTown:
            case LabBenchmarkKind.WorldStreaming:
                UpdateRoute(world);
                break;
            case LabBenchmarkKind.EquipmentSwap:
                UpdateSwaps(world);
                break;
            case LabBenchmarkKind.Teleport:
                UpdateTeleport(world);
                break;
        }
    }

    public void Stop(InGameScene world, string status = "Stopped")
    {
        world.StopBenchmarkMovement();
        IsFinished = true;
        _finalSample = FrameProfiler.Cadence.Latest.Sequence + 1;
        Status = status;
        Mark(status);
    }

    private void UpdateParticles(InGameScene world)
    {
        if (!_stepPending)
        {
            if (scene.CombatArt is not { } art || !world.TryCastBenchmarkArt(art))
                return;
            Mark($"Cast requested ({world.ParticleQuality})");
            _stepPending = true;
            _sinceStep = 0;
            return;
        }

        if (_step == 0 && world.LabCombatEffectReleased)
        {
            Mark("Effect released");
            _step++;
        }
        if (_sinceStep >= 12)
            Stop(world, _step == 0 ? "Effect unavailable" : "Complete");
    }

    private void UpdateRoute(InGameScene world)
    {
        if (_workload.Kind == LabBenchmarkKind.WorldStreaming)
        {
            var sector = world.LabCenterSector;
            if (_lastSector != sector)
            {
                Mark($"Center sector {sector.X:0},{sector.Y:0}");
                _lastSector = sector;
                _sectorLoading = true;
            }
            else if (_sectorLoading && world.LabSectorsLoaded)
            {
                Mark("Visible sectors ready");
                _sectorLoading = false;
            }
        }

        var points = _workload.Waypoints!;
        if (_step == points.Length)
        {
            var minimumTimeMet = _workload.Kind == LabBenchmarkKind.CrowdedTown ? _elapsed >= 20 : _sinceStep >= 2;
            if (world.LabSectorsLoaded && minimumTimeMet)
                Stop(world, "Complete");
            return;
        }
        if (!_stepPending)
        {
            world.NavigateBenchmark(points[_step]);
            _stepPending = true;
            _sinceStep = 0;
            return;
        }

        if (Vector2.DistanceSquared(world.PlayerWorldPosition, points[_step]) <= 2.25f)
        {
            _step++;
            _stepPending = false;
            _sinceStep = 0;
            Mark(_workload.Kind == LabBenchmarkKind.CrowdedTown && _step == 2 ? "Crowd waypoint" : $"Waypoint {_step}");
        }
        else if (_sinceStep >= 20)
            Stop(world, $"Waypoint {_step + 1} unreachable");
    }

    private void UpdateSwaps(InGameScene world)
    {
        if (_stepPending)
        {
            if (!world.LabEquipmentReady)
                return;
            if (!_equipmentObserved)
            {
                _equipmentObserved = true;
                return;
            }
            if (!world.Renderer.LastWorldPreparationStatus.ModelGeometryPrepared)
                return;
            Mark("Equipment ready");
            _stepPending = false;
            _equipmentObserved = false;
            _sinceStep = 0;
            if (_step == 6)
                Stop(world, "Complete");
            return;
        }

        if (_sinceStep < 1)
            return;
        _initialEquipment ??= world.CaptureBenchmarkEquipment();
        world.SwapBenchmarkEquipment(_step % 2 == 0 ? _workload.AlternateEquipment! : _initialEquipment);
        _step++;
        _stepPending = true;
        Mark($"Swap {_step} requested");
    }

    private void UpdateTeleport(InGameScene world)
    {
        if (!_stepPending)
        {
            if (!world.NavigateBenchmarkTransition(_workload.Transition!))
            {
                Stop(world, "Authored transition unavailable");
                return;
            }
            Mark("Approach trigger");
            _stepPending = true;
            return;
        }
        if (_step == 0 && world.LabTransition == _workload.Transition)
        {
            Mark("Trigger crossed and relocated");
            _step++;
            _transitionObservedAt = _sinceStep;
        }
        if (_step == 1 && world.LabSectorsLoaded && _sinceStep > _transitionObservedAt)
        {
            Mark("Destination sectors loaded");
            _step++;
            _sinceStep = 0;
        }
        if (_step == 2 && _sinceStep > 0 && world.Renderer.LastWorldPreparationStatus is
            { SectorsLoaded: true, SectorImagesBuilt: true, SectorImagesUploaded: true })
        {
            Mark("Destination sector textures resident");
            _step++;
        }
        if (_step >= 2 && _sinceStep >= 5)
            Stop(world, "Complete");
    }

    private void Mark(string label)
    {
        while (_markers.Count >= FrameProfiler.HistoryLength)
            _markers.Dequeue();
        _markers.Enqueue(new(FrameProfiler.Cadence.Latest.Sequence + 1, label));
        EngineLog.WriteLine($"Benchmark {scene.Name}: {label}.");
    }
}

internal readonly record struct LabFrameMarker(long Sample, string Label);
