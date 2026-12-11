using System;
using System.Numerics;
using ImGuiNET;
using Sacred.Engine.Diagnostics;
using DearImGui = ImGuiNET.ImGui;

namespace Sacred.Engine.Graphics.ImGui;

internal static class ImGuiFrameTimeGraph
{
    private static readonly float[] LivePeaks = new float[FrameCadence.MaximumHistorySeconds * FrameCadence.BucketsPerSecond];
    private static int _historySeconds = 30;

    public static void DrawRangeControl()
    {
        DearImGui.SetNextItemWidth(70);
        if (!DearImGui.BeginCombo("History", $"{_historySeconds} s"))
            return;
        ReadOnlySpan<int> ranges = [10, 30, 60];
        foreach (var seconds in ranges)
            if (DearImGui.Selectable($"{seconds} s", _historySeconds == seconds))
                _historySeconds = seconds;
        DearImGui.EndCombo();
    }

    public static void DrawLive(string id, float height, bool active = false)
    {
        var peaks = LivePeaks.AsSpan(0, _historySeconds * FrameCadence.BucketsPerSecond);
        FrameProfiler.Cadence.CopyRecentPeaks(peaks, active);
        Draw(id, peaks, height);
        if (DearImGui.IsItemHovered())
        {
            var left = DearImGui.GetItemRectMin().X;
            var width = DearImGui.GetItemRectSize().X;
            var index = Math.Clamp((int)((DearImGui.GetMousePos().X - left) / width * peaks.Length), 0, peaks.Length - 1);
            if (peaks[index] > 0)
                DearImGui.SetTooltip($"{(_historySeconds - (index + 0.5f) / FrameCadence.BucketsPerSecond):0.0} s ago   {peaks[index]:0.00} ms peak");
        }
        DrawAxis($"{_historySeconds} s ago", "Now");
    }

    public static void Draw(string id, ReadOnlySpan<float> peaks, float height, bool connectGaps = false)
    {
        DearImGui.InvisibleButton(id, new(Math.Max(1, DearImGui.GetContentRegionAvail().X), height));
        var left = DearImGui.GetItemRectMin();
        var right = DearImGui.GetItemRectMax();
        var draw = DearImGui.GetWindowDrawList();
        draw.AddRectFilled(left, right, DearImGui.GetColorU32(ImGuiCol.FrameBg));

        var maximum = 0f;
        foreach (var peak in peaks)
            maximum = Math.Max(maximum, peak);
        var scale = Math.Max(1f, maximum);
        var color = DearImGui.GetColorU32(ImGuiCol.PlotLines);
        var top = left.Y + 4 + DearImGui.GetTextLineHeight();
        var bottom = right.Y - 4;
        Span<Vector2> points = stackalloc Vector2[peaks.Length];
        var pointCount = 0;
        for (var index = 0; index < peaks.Length; index++)
        {
            if (peaks[index] <= 0)
            {
                if (!connectGaps && pointCount > 0)
                {
                    DrawSegment(draw, points[..pointCount], color);
                    pointCount = 0;
                }
                continue;
            }

            var x = left.X + (right.X - left.X) * (index + 0.5f) / peaks.Length;
            points[pointCount++] = new Vector2(x, bottom - (bottom - top) * peaks[index] / scale);
        }
        DrawSegment(draw, points[..pointCount], color);
        if (maximum > 0)
            draw.AddText(new(left.X + 4, left.Y + 3), DearImGui.GetColorU32(ImGuiCol.Text), $"{maximum:0.00} ms peak");
    }

    private static void DrawSegment(ImDrawListPtr draw, Span<Vector2> points, uint color)
    {
        if (points.Length > 1)
            draw.AddPolyline(ref points[0], points.Length, color, ImDrawFlags.None, 1);
        else if (points.Length == 1)
            draw.AddLine(points[0] - Vector2.UnitX, points[0] + Vector2.UnitX, color);
    }

    public static void DrawAxis(string left, string right)
    {
        var rightPosition = DearImGui.GetCursorPosX() + DearImGui.GetContentRegionAvail().X - DearImGui.CalcTextSize(right).X;
        DearImGui.TextDisabled(left);
        DearImGui.SameLine();
        DearImGui.SetCursorPosX(Math.Max(DearImGui.GetCursorPosX(), rightPosition));
        DearImGui.TextDisabled(right);
    }
}
