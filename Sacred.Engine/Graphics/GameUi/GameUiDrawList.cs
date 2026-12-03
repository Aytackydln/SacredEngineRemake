using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Sacred.Engine.Graphics.GameUi;

internal sealed class GameUiDrawList(GameUiFont defaultFont)
{
    internal readonly record struct Vertex(Vector2 Position, Vector2 Uv, uint Color);
    internal readonly record struct Batch(int Texture, Vector4 Clip, int Start, int Count);

    private readonly List<Vertex> _vertices = new(4096);
    private readonly List<uint> _indices = new(6144);
    private readonly List<Batch> _batches = new(128);
    private readonly Stack<Vector4> _clips = new();
    private Vector4 _clip;

    public ReadOnlySpan<Vertex> Vertices => CollectionsMarshal.AsSpan(_vertices);
    public ReadOnlySpan<uint> Indices => CollectionsMarshal.AsSpan(_indices);
    public ReadOnlySpan<Batch> Batches => CollectionsMarshal.AsSpan(_batches);

    public void Reset(int width, int height)
    {
        _vertices.Clear(); _indices.Clear(); _batches.Clear(); _clips.Clear();
        _clip = new(0, 0, width, height);
    }

    public void PushClipRect(Vector2 min, Vector2 max, bool intersect)
    {
        _clips.Push(_clip);
        if (intersect)
        {
            min = Vector2.Max(min, new(_clip.X, _clip.Y));
            max = Vector2.Min(max, new(_clip.Z, _clip.W));
        }
        _clip = new(min.X, min.Y, max.X, max.Y);
    }

    public void PopClipRect() => _clip = _clips.Pop();

    public void AddText(Vector2 position, uint color, string text) =>
        AddText(defaultFont, defaultFont.FontSize, position, color, text);

    public void AddText(GameUiFont font, float size, Vector2 position, uint color, string text, float wrap = 0) =>
        font.Layout(size, float.PositiveInfinity, wrap, text, this, position, color, null);

    public void AddImage(nint texture, Vector2 a, Vector2 b, Vector2 uvA, Vector2 uvB, uint color = 0xFFFFFFFF)
    {
        if (b.X <= _clip.X || b.Y <= _clip.Y || a.X >= _clip.Z || a.Y >= _clip.W) return;
        AddImageQuad(texture, a, new(b.X, a.Y), b, new(a.X, b.Y), uvA, new(uvB.X, uvA.Y), uvB,
            new(uvA.X, uvB.Y), color);
    }

    public void AddImageRounded(nint texture, Vector2 a, Vector2 b, Vector2 uvA, Vector2 uvB, uint color, float radius)
    {
        if (b.X <= a.X || b.Y <= a.Y || b.X <= _clip.X || b.Y <= _clip.Y ||
            a.X >= _clip.Z || a.Y >= _clip.W) return;
        Span<Vector2> points = stackalloc Vector2[20];
        var count = RoundRect(a, b, radius, points);
        var start = (uint)_vertices.Count;
        BeginBatch((int)texture, (count - 2) * 3);
        foreach (var point in points[..count])
            _vertices.Add(new(point, uvA + (point - a) * (uvB - uvA) / (b - a), color));
        Fan(start, count);
    }

    public void AddImageQuad(nint texture, Vector2 a, Vector2 b, Vector2 c, Vector2 d,
        Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD, uint color = 0xFFFFFFFF) =>
        Quad((int)texture, new(a, uvA, color), new(b, uvB, color), new(c, uvC, color), new(d, uvD, color));

    public void AddRectFilled(Vector2 a, Vector2 b, uint color, float radius = 0)
    {
        if (radius <= 0) { AddRectFilledMultiColor(a, b, color, color, color, color); return; }
        Span<Vector2> points = stackalloc Vector2[20];
        Fill(points[..RoundRect(a, b, radius, points)], color);
    }

    public void AddRectFilledMultiColor(Vector2 a, Vector2 b, uint topLeft, uint topRight, uint bottomRight, uint bottomLeft)
    {
        if (a.X >= b.X || a.Y >= b.Y) return;
        var uv = GameUiFont.WhiteUv;
        Quad(defaultFont.Slot, new(a, uv, topLeft), new(new(b.X, a.Y), uv, topRight),
            new(b, uv, bottomRight), new(new(a.X, b.Y), uv, bottomLeft));
    }

    public void AddRect(Vector2 a, Vector2 b, uint color, float radius = 0, float thickness = 1)
    {
        Span<Vector2> points = stackalloc Vector2[20];
        var count = RoundRect(a, b, radius, points);
        for (var index = 0; index < count; index++)
            AddLine(points[index], points[(index + 1) % count], color, thickness);
    }

    public void AddLine(Vector2 a, Vector2 b, uint color, float thickness = 1)
    {
        var direction = b - a;
        if (direction == Vector2.Zero) return;
        var offset = Vector2.Normalize(new Vector2(-direction.Y, direction.X)) * (thickness / 2);
        var uv = GameUiFont.WhiteUv;
        Quad(defaultFont.Slot, new(a - offset, uv, color), new(b - offset, uv, color),
            new(b + offset, uv, color), new(a + offset, uv, color));
    }

    public void AddCircleFilled(Vector2 center, float radius, uint color)
    {
        Span<Vector2> points = stackalloc Vector2[16];
        for (var index = 0; index < points.Length; index++)
        {
            var (sin, cos) = MathF.SinCos(index * (MathF.Tau / points.Length));
            points[index] = center + new Vector2(cos, sin) * radius;
        }
        Fill(points, color);
    }

    private void Fill(ReadOnlySpan<Vector2> points, uint color)
    {
        var start = (uint)_vertices.Count;
        BeginBatch(defaultFont.Slot, (points.Length - 2) * 3);
        foreach (var point in points) _vertices.Add(new(point, GameUiFont.WhiteUv, color));
        Fan(start, points.Length);
    }

    private static int RoundRect(Vector2 a, Vector2 b, float radius, Span<Vector2> points)
    {
        radius = MathF.Min(radius, MathF.Min(b.X - a.X, b.Y - a.Y) / 2);
        points[0] = a; points[1] = new(b.X, a.Y); points[2] = b; points[3] = new(a.X, b.Y);
        if (radius <= 0) return 4;
        for (var corner = 3; corner >= 0; corner--)
        {
            var center = points[corner] + new Vector2(corner is 0 or 3 ? radius : -radius,
                corner < 2 ? radius : -radius);
            for (var step = 0; step < 5; step++)
            {
                var (sin, cos) = MathF.SinCos((corner * 4 + step + 8) * (MathF.PI / 8));
                points[corner * 5 + step] = center + new Vector2(cos, sin) * radius;
            }
        }
        return 20;
    }

    private void Quad(int texture, Vertex a, Vertex b, Vertex c, Vertex d)
    {
        var start = (uint)_vertices.Count;
        BeginBatch(texture, 6);
        _vertices.Add(a); _vertices.Add(b); _vertices.Add(c); _vertices.Add(d);
        Fan(start, 4);
    }

    private void Fan(uint start, int count)
    {
        for (uint index = 1; index < count - 1; index++)
        {
            _indices.Add(start); _indices.Add(start + index); _indices.Add(start + index + 1);
        }
    }

    private void BeginBatch(int texture, int count)
    {
        if (_batches.Count > 0 && _batches[^1] is var previous && previous.Texture == texture && previous.Clip == _clip)
            _batches[^1] = previous with { Count = previous.Count + count };
        else _batches.Add(new(texture, _clip, _indices.Count, count));
    }
}
