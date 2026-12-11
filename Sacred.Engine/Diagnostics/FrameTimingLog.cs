using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Sacred.Engine.Diagnostics;

/// <summary>Reports frame throughput and where the frame loop spends time.</summary>
internal sealed class FrameTimingLog
{
    public AnimationPerformanceLog Animation { get; } = new();
    private long _start;
    private int _count;
    private double _wait;
    private double _update;
    private double _present;
    private double _intervalTotal;
    private bool _enabled;
    private readonly List<double> _activeTimes = [];
    private readonly List<double> _frameTimes = [];
    private double _maximumWait;
    private double _maximumDispatch;
    private double _cpuWait;
    private double _driverWait;
    private double _slotWait;
    private double _fenceWait;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            _start = 0;
            _activeTimes.Clear();
            _frameTimes.Clear();
            _maximumWait = 0;
            _maximumDispatch = 0;
            _count = 0;
            _wait = _update = _present = 0;
            _intervalTotal = 0;
            _cpuWait = _driverWait = _slotWait = _fenceWait = 0;
        }
    }

    public void Record(double wait, double update, double present, string context, double streamingDispatch = 0,
        double cpuWait = 0, double driverWait = 0, double slotWait = 0, double fenceWait = 0)
    {
        Animation.RecordFrame();
        if (!Enabled)
        {
            _start = 0;
            _activeTimes.Clear();
            _count = 0;
            _wait = _update = _present = 0;
            _intervalTotal = 0;
            _cpuWait = _driverWait = _slotWait = _fenceWait = 0;
            return;
        }

        if (_start == 0)
            _start = Stopwatch.GetTimestamp();
        _count++;
        _wait += wait;
        _update += update;
        _present += present;
        _cpuWait += cpuWait;
        _driverWait += driverWait;
        _slotWait += slotWait;
        _fenceWait += fenceWait;
        _activeTimes.Add(update + present);
        var interval = FrameProfiler.Cadence.Latest.Milliseconds;
        _frameTimes.Add(interval);
        _intervalTotal += interval;
        _maximumWait = Math.Max(_maximumWait, wait);
        _maximumDispatch = Math.Max(_maximumDispatch, streamingDispatch);
        var elapsed = Stopwatch.GetElapsedTime(_start).TotalSeconds;
        if (elapsed < 2)
            return;

        _activeTimes.Sort();
        _frameTimes.Sort();
        var median = (_activeTimes[(_count - 1) / 2] + _activeTimes[_count / 2]) * 0.5;
        var tail = _activeTimes[(95 * _count - 1) / 100];
        EngineLog.WriteLine($"Frame timing: {_count * 1000.0 / _intervalTotal:0.0} app FPS; frame time {_intervalTotal / _count:0.00} ms avg; wait {_wait / _count:0.00} ms; update/render {_update / _count:0.00} ms; present {_present / _count:0.00} ms; active median {median:0.000} ms; p95 {tail:0.000} ms; {context}");
        EngineLog.WriteLine($"Frame waits: CPU {_cpuWait / _count:0.000} ms; driver {_driverWait / _count:0.000} ms; DXGI slot {_slotWait / _count:0.000} ms; GPU fence {_fenceWait / _count:0.000} ms (averages per frame).");
        EngineLog.WriteLine($"Frame stalls: frame time p99 {_frameTimes[(99 * _count - 1) / 100]:0.000} ms; max {_frameTimes[^1]:0.000} ms; active max {_activeTimes[^1]:0.000} ms; wait max {_maximumWait:0.000} ms; streaming dispatch max {_maximumDispatch:0.000} ms (included in active work).");
        _activeTimes.Clear();
        _frameTimes.Clear();
        _maximumWait = 0;
        _maximumDispatch = 0;
        _start = 0;
        _count = 0;
        _wait = _update = _present = 0;
        _intervalTotal = 0;
        _cpuWait = _driverWait = _slotWait = _fenceWait = 0;
    }
}
