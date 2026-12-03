using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Sacred.Engine.Graphics.Frames;
using Vortice.Direct3D12;

namespace Sacred.Engine.Graphics.GameUi;

internal sealed class GameUiFont : IDisposable
{
    private const int AtlasWidth = 1024;
    private const int AtlasHeight = 1024;
    private const int Padding = 3;
    private readonly Dictionary<char, Glyph> _glyphs = [];
    private byte[]? _pixels;
    private ID3D12Resource? _texture;
    public int Slot { get; }
    public float FontSize { get; }
    private readonly float _lineHeight;
    public static Vector2 WhiteUv => new(.5f / AtlasWidth, .5f / AtlasHeight);

    public GameUiFont(string path, float size, int slot)
    {
        Slot = slot;
        FontSize = size;
        using var collection = new PrivateFontCollection();
        if (File.Exists(path)) collection.AddFontFile(path);
        var families = collection.Families;
        using var font = new Font(families.Length > 0 ? families[0] : FontFamily.GenericSerif,
            size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var bitmap = new Bitmap(AtlasWidth, AtlasHeight, PixelFormat.Format32bppArgb);
        using var graphics = System.Drawing.Graphics.FromImage(bitmap);
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        _lineHeight = MathF.Ceiling(font.GetHeight(graphics));
        var cellHeight = (int)_lineHeight + Padding * 2;
        graphics.FillRectangle(Brushes.White, 0, 0, 1, 1);
        var x = 1;
        var y = 1;
        // The installed Latin and Cyrillic localizations and common punctuation.
        AddRange(0x20, 0x17f);
        AddRange(0x400, 0x45f);
        AddRange(0x2010, 0x203a);
        AddRange(0x20ac, 0x20ac);

        var data = bitmap.LockBits(new Rectangle(0, 0, AtlasWidth, AtlasHeight),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            _pixels = new byte[AtlasWidth * AtlasHeight * 4];
            for (var row = 0; row < AtlasHeight; row++)
                Marshal.Copy(data.Scan0 + row * data.Stride, _pixels, row * AtlasWidth * 4, AtlasWidth * 4);
            for (var offset = 0; offset < _pixels.Length; offset += 4)
                _pixels[offset] = _pixels[offset + 1] = _pixels[offset + 2] = 255;
        }
        finally { bitmap.UnlockBits(data); }
        foreach (var family in families) family.Dispose();

        void AddRange(int first, int last)
        {
            for (var value = first; value <= last; value++)
            {
                var character = (char)value;
                if (char.IsControl(character)) continue;
                var text = character.ToString();
                var advance = graphics.MeasureString(text, font, PointF.Empty, format).Width;
                var cellWidth = Math.Max(1, (int)MathF.Ceiling(advance)) + Padding * 2;
                if (x + cellWidth > AtlasWidth) { x = 1; y += cellHeight; }
                if (y + cellHeight > AtlasHeight) throw new InvalidOperationException("Gameplay font atlas is full.");
                graphics.DrawString(text, font, Brushes.White, new PointF(x + Padding, y + Padding), format);
                _glyphs[character] = new(advance, new(cellWidth, cellHeight),
                    new(x / (float)AtlasWidth, y / (float)AtlasHeight),
                    new((x + cellWidth) / (float)AtlasWidth, (y + cellHeight) / (float)AtlasHeight));
                x += cellWidth;
            }
        }
    }

    public void Upload(Dx12DeviceContext graphics, Dx12TextureUploader uploader, Dx12FrameContext frame)
    {
        if (_pixels is not { } pixels) return;
        _texture = uploader.UploadRgbaTexture(graphics.CommandList, AtlasWidth, AtlasHeight, pixels, frame.TransientResources);
        uploader.CreateShaderResourceView(_texture, graphics.SrvCpuHandle(Slot));
        _pixels = null;
    }

    public Vector2 CalcTextSizeA(float size, float maxWidth, float wrapWidth, string text) =>
        Layout(size, maxWidth, wrapWidth, text, null, Vector2.Zero, 0, null);

    public Vector2 Layout(float size, float maxWidth, float wrapWidth, string text, GameUiDrawList? draw,
        Vector2 origin, uint color, Func<Vector2, Vector2>? transform)
    {
        if (size <= 0 || text.Length == 0) return Vector2.Zero;
        var scale = size / FontSize;
        var lineHeight = _lineHeight * scale;
        float x = 0, y = 0, width = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '\r') continue;
            if (wrapWidth > 0 && x > 0 && !char.IsWhiteSpace(character) &&
                (index == 0 || char.IsWhiteSpace(text[index - 1])))
            {
                float wordWidth = 0;
                for (var end = index; end < text.Length && !char.IsWhiteSpace(text[end]); end++)
                    wordWidth += Lookup(text[end]).Advance * scale;
                if (x + wordWidth > wrapWidth) NewLine();
            }
            if (character == '\n') { NewLine(); continue; }
            var glyph = Lookup(character);
            var advance = glyph.Advance * scale;
            if (wrapWidth > 0 && x > 0 && x + advance > wrapWidth)
            {
                NewLine();
                if (char.IsWhiteSpace(character)) continue;
            }
            if (x + advance > maxWidth) break;
            if (draw is not null && !char.IsWhiteSpace(character))
            {
                var a = origin + new Vector2(x, y) - new Vector2(Padding * scale);
                var b = a + glyph.Size * scale;
                if (transform is null) draw.AddImage(Slot, a, b, glyph.UvMinimum, glyph.UvMaximum, color);
                else draw.AddImageQuad(Slot, transform(a), transform(new(b.X, a.Y)), transform(b),
                    transform(new(a.X, b.Y)), glyph.UvMinimum, new(glyph.UvMaximum.X, glyph.UvMinimum.Y),
                    glyph.UvMaximum, new(glyph.UvMinimum.X, glyph.UvMaximum.Y), color);
            }
            x += advance;
        }
        return new(MathF.Max(width, x), y + lineHeight);

        void NewLine() { width = MathF.Max(width, x); x = 0; y += lineHeight; }
    }

    private Glyph Lookup(char character) => _glyphs.GetValueOrDefault(character, _glyphs['?']);
    public void Dispose() => _texture?.Dispose();

    private readonly record struct Glyph(float Advance, Vector2 Size, Vector2 UvMinimum, Vector2 UvMaximum);
}
