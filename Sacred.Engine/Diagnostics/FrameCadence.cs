using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Sacred.Engine.Diagnostics;

internal readonly record struct PresentedFrame(long Sequence, long Timestamp, float Milliseconds);

/// <summary>Application presentation cadence on the game thread, measured at DXGI Present entry.</summary>
internal sealed class FrameCadence
{
    public const int BucketsPerSecond = 10;
    public const int MaximumHistorySeconds = 60;
    private static readonly long BucketTicks = Stopwatch.Frequency / BucketsPerSecond;
    private readonly Peak[] _peaks = new Peak[MaximumHistorySeconds * BucketsPerSecond + 1];
    private readonly Queue<long> _recentIntervals = new(1024);
    private long _previousPresent;
    private long _recentTicks;

    public PresentedFrame Latest { get; private set; }
    public double AverageMilliseconds => _recentIntervals.Count == 0
        ? 0
        : _recentTicks * (1000.0 / Stopwatch.Frequency) / _recentIntervals.Count;
    public double FramesPerSecond => _recentTicks == 0
        ? 0
        : _recentIntervals.Count * (double)Stopwatch.Frequency / _recentTicks;

    public bool Record(long timestamp, double activeMilliseconds)
    {
        if (timestamp <= _previousPresent)
            return false;
        var previous = _previousPresent;
        _previousPresent = timestamp;
        if (previous == 0)
            return false;

        var interval = timestamp - previous;
        _recentIntervals.Enqueue(interval);
        _recentTicks += interval;
        // Keep whole intervals, including the one that overlaps the start of the one-second window.
        while (_recentTicks - _recentIntervals.Peek() >= Stopwatch.Frequency)
            _recentTicks -= _recentIntervals.Dequeue();

        Latest = new(Latest.Sequence + 1, timestamp, (float)(interval * (1000.0 / Stopwatch.Frequency)));
        var bucket = timestamp / BucketTicks;
        ref var peak = ref _peaks[(int)(bucket % _peaks.Length)];
        if (peak.Bucket != bucket)
            peak = new(bucket, 0, 0);
        peak = new(bucket, Math.Max(peak.Interval, Latest.Milliseconds), Math.Max(peak.Active, (float)activeMilliseconds));
        return true;
    }

    public void CopyRecentPeaks(Span<float> destination, bool active = false)
    {
        var lastBucket = Latest.Timestamp / BucketTicks;
        var bucket = lastBucket + 1 - destination.Length;
        for (var index = 0; index < destination.Length; index++, bucket++)
        {
            var peak = bucket >= 0 ? _peaks[(int)(bucket % _peaks.Length)] : default;
            destination[index] = bucket >= 0 && peak.Bucket == bucket
                ? (active ? peak.Active : peak.Interval)
                : 0;
        }
    }

    public void Reset()
    {
        _previousPresent = _recentTicks = 0;
        Latest = default;
        _recentIntervals.Clear();
        ClearHistory();
    }

    public void ClearHistory() => Array.Clear(_peaks);

    private readonly record struct Peak(long Bucket, float Interval, float Active);
}
