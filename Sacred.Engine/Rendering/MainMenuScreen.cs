using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Sacred.Assets.Paks.Texture;
using DrawingGraphics = System.Drawing.Graphics;

namespace Sacred.Engine.Rendering;

internal sealed class MainMenuScreen : IDisposable
{
    private const int TileSize = 256;
    private const int TileColumns = 4;
    private const int TileRows = 3;
    private const int Width = TileColumns * TileSize;
    private const int Height = TileRows * TileSize;
    private const int FirstButtonY = 280;
    private const int ButtonWidth = 336;
    private const int ButtonHeight = 34;
    private const int ButtonStep = 38;
    private const int WaterTop = 552;
    private const int FullscreenHintSeconds = 5;
    private const double FullscreenHintFadeSeconds = 0.5;
    private const int HintFadeSteps = 16;
    private static readonly string[] Labels = ["Free roam", "Multiplayer lobby", "Tech Lab & Benchmarks", "Quit"];
    internal static int ItemCount => Labels.Length;
    internal static string LabelAt(int index) => Labels[index];

    private readonly Bitmap _foreground;
    private readonly MainMenuWater _water;
    private readonly DebugOverlayFontSet _fonts;
    private readonly MainMenuTextLighting _textLighting;
    private ScreenFrame? _frame;
    private (int Focused, int Pressed, bool Controller, int HintOpacity, long LightingFrame) _lastState;
    private ulong _revision;
    private bool _waterChanged;
    private long _fullscreenHintDeadline;

    public MainMenuScreen(string gameDirectory)
    {
        using var textures = TexturePakArchive.LoadFromDirectory(Path.Combine(gameDirectory, "pak"));
        using var portal = ReadTexture(textures, "UI_UW_MAIN_REF.TGA");
        using var ground = ReadTexture(textures, "UI_UW_MAIN_CENTER.TGA");
        _foreground = CreateForeground(textures);
        using var water = ComposeWater(ground, portal);
        _water = new MainMenuWater(water);
        _fonts = DebugOverlayFontSet.Load(gameDirectory);
        using var labelFont = new Font(_fonts.GetFont(DebugTextFont.CarolingTitle).FontFamily, 30,
            FontStyle.Regular, GraphicsUnit.Pixel);
        using var longLabelFont = new Font(labelFont.FontFamily, 27, FontStyle.Regular, GraphicsUnit.Pixel);
        _textLighting = new MainMenuTextLighting(textures);
        for (var index = 0; index < Labels.Length; index++)
            _textLighting.AddLabel(Labels[index], index == 2 ? longLabelFont : labelFont, ButtonBounds(index));
    }

    internal int HoveredLabel { set => _textLighting.HoveredLabel = value; }

    public void Advance(float seconds)
    {
        _waterChanged |= _water.Advance(seconds);
        _textLighting.Advance(seconds);
    }

    internal void ShowFullscreenHint() =>
        _fullscreenHintDeadline = Stopwatch.GetTimestamp() + FullscreenHintSeconds * Stopwatch.Frequency;

    internal static int HitTest(Vector2 mouse, int viewportWidth, int viewportHeight)
    {
        var scale = Math.Min(viewportWidth / (float)Width, viewportHeight / (float)Height);
        if (scale <= 0)
            return -1;

        var origin = new Vector2((viewportWidth - Width * scale) * .5f, (viewportHeight - Height * scale) * .5f);
        var point = (mouse - origin) / scale;
        for (var index = 0; index < Labels.Length; index++)
            if (((RectangleF)ButtonBounds(index)).Contains(point.X, point.Y))
                return index;
        return -1;
    }

    internal ScreenFrame Draw(int focused, int pressed, bool controller)
    {
        var remaining = _fullscreenHintDeadline - Stopwatch.GetTimestamp();
        var fade = Math.Clamp(remaining / (Stopwatch.Frequency * FullscreenHintFadeSeconds), 0, 1);
        var hintOpacity = (int)Math.Ceiling(fade * HintFadeSteps);
        var lightingFrame = _textLighting.Frame;
        var state = (focused, pressed, controller, hintOpacity, lightingFrame);
        if (_frame is not null && _lastState == state && !_waterChanged)
            return _frame;

        _lastState = state;
        _waterChanged = false;
        using var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (var graphics = DrawingGraphics.FromImage(bitmap))
        {
            graphics.Clear(Color.FromArgb(12, 24, 30));
            graphics.DrawImageUnscaled(_water.Image, 0, WaterTop);
            graphics.DrawImageUnscaled(_foreground, 0, 0);
            if (hintOpacity > 0)
            {
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                DrawFullscreenHint(graphics, hintOpacity);
            }
        }
        _textLighting.Draw(bitmap, lightingFrame);
        return _frame = new ScreenFrame(Width, Height, ReadRgba(bitmap), ++_revision);
    }

    private void DrawFullscreenHint(DrawingGraphics graphics, int opacityStep)
    {
        int Fade(int alpha) => alpha * opacityStep / HintFadeSteps;
        var bounds = new Rectangle(Width - 238, 20, 218, 42);
        var keyBounds = new Rectangle(bounds.X + 9, bounds.Y + 8, 41, 26);
        var captionBounds = Rectangle.FromLTRB(keyBounds.Right + 4, bounds.Top, bounds.Right - 8, bounds.Bottom);

        using var background = new SolidBrush(Color.FromArgb(Fade(224), 17, 22, 24));
        using var outline = new Pen(Color.FromArgb(Fade(168), 177, 142, 83));
        using var key = new SolidBrush(Color.FromArgb(Fade(90), 177, 142, 83));
        using var text = new SolidBrush(Color.FromArgb(Fade(255), 248, 231, 193));
        using var align = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        var font = _fonts.GetFont(DebugTextFont.Default);
        graphics.FillRectangle(background, bounds);
        graphics.DrawRectangle(outline, bounds);
        graphics.FillRectangle(key, keyBounds);
        graphics.DrawString("F10", font, text, keyBounds, align);
        graphics.DrawString("Toggle fullscreen", font, text, captionBounds, align);
    }

    private static Rectangle ButtonBounds(int index) =>
        new((Width - ButtonWidth) / 2, FirstButtonY + index * ButtonStep + (index == 3 ? 18 : 0),
            ButtonWidth, ButtonHeight);

    private static Bitmap CreateForeground(TexturePakArchive textures)
    {
        var result = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using var graphics = DrawingGraphics.FromImage(result);
        // The native builder places twelve 256-pixel textures in row-major order on a 1024x768 canvas.
        // Preserve the textures' alpha so the water pass remains visible below the rocks and steps.
        for (var y = 0; y < TileRows; y++)
        for (var x = 0; x < TileColumns; x++)
        {
            var number = y * TileColumns + x + 1;
            using var tile = ReadTexture(textures, $"GUI_UW_OPTION{number}.TGA");
            graphics.DrawImageUnscaled(tile, x * TileSize, y * TileSize);
        }

        return result;
    }

    private static Bitmap ComposeWater(Bitmap ground, Bitmap portal)
    {
        var result = new Bitmap(Width, Height - WaterTop, PixelFormat.Format32bppArgb);
        using var graphics = DrawingGraphics.FromImage(result);
        var bounds = new Rectangle(0, 0, result.Width, result.Height);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        for (var y = 0; y < result.Height; y++)
        {
            var depth = y / (float)(result.Height - 1);
            var sourceY = ground.Height * (.44f + .47f * depth * depth);
            var span = ground.Width * (.60f + .33f * depth);
            var sourceX = ground.Width * .47f - span * .5f;
            graphics.DrawImage(ground, new Rectangle(0, y, result.Width, 1),
                sourceX, sourceY, span, 1, GraphicsUnit.Pixel);
        }
        using var reflection = new ImageAttributes();
        reflection.SetColorMatrix(new ColorMatrix { Matrix33 = .25f });
        graphics.DrawImage(portal, bounds, 0, portal.Height / 2, portal.Width, portal.Height / 4,
            GraphicsUnit.Pixel, reflection);
        return result;
    }

    private static Bitmap ReadTexture(TexturePakArchive textures, string name)
    {
        var texture = textures.LoadTextureAsync(name).GetAwaiter().GetResult();
        var bitmap = new Bitmap(texture.Width, texture.Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, texture.Width, texture.Height),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bgra = (byte[])texture.Rgba8.Clone();
            for (var pixel = 0; pixel < bgra.Length; pixel += 4)
                (bgra[pixel], bgra[pixel + 2]) = (bgra[pixel + 2], bgra[pixel]);
            Marshal.Copy(bgra, 0, data.Scan0, bgra.Length);
        }
        finally { bitmap.UnlockBits(data); }
        return bitmap;
    }

    private static byte[] ReadRgba(Bitmap bitmap)
    {
        var bounds = new Rectangle(0, 0, Width, Height);
        var data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var rgba = new byte[Width * Height * 4];
            for (var row = 0; row < Height; row++)
                Marshal.Copy(IntPtr.Add(data.Scan0, row * data.Stride), rgba, row * Width * 4, Width * 4);
            for (var pixel = 0; pixel < rgba.Length; pixel += 4)
                (rgba[pixel], rgba[pixel + 2]) = (rgba[pixel + 2], rgba[pixel]);
            return rgba;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    public void Dispose()
    {
        _fonts.Dispose();
        _water.Dispose();
        _foreground.Dispose();
    }
}
