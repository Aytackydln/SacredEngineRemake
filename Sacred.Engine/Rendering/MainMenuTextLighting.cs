using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Numerics;
using Sacred.Assets.Paks.Texture;
using DrawingGraphics = System.Drawing.Graphics;

namespace Sacred.Engine.Rendering;

internal sealed class MainMenuTextLighting(TexturePakArchive textures)
{
    private const float TexturePixels = 512;
    private const int UpdatesPerSecond = 30;
    private const int HoverRadius = 5;
    private readonly TextureAsset _gold = textures.LoadTextureAsync("fx_multiTexBase06.tga").GetAwaiter().GetResult();
    private readonly TextureAsset _glow = textures.LoadTextureAsync("fx_multiTexGlow01.tga").GetAwaiter().GetResult();
    private readonly TextureAsset _hover = textures.LoadTextureAsync("fx_multiTexGlow02.tga").GetAwaiter().GetResult();
    private readonly List<Label> _labels = [];

    public int HoveredLabel { get; set; } = -1;
    public long Frame => (long)(Stopwatch.GetTimestamp() * (UpdatesPerSecond / (double)Stopwatch.Frequency));

    public unsafe void AddLabel(string text, Font font, Rectangle bounds)
    {
        using var mask = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var graphics = DrawingGraphics.FromImage(mask))
        using (var align = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        })
        {
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.DrawString(text, font, Brushes.White, new Rectangle(0, 0, bounds.Width, bounds.Height), align);
        }

        var glyph = new List<Pixel>();
        var data = mask.LockBits(new Rectangle(0, 0, mask.Width, mask.Height),
            ImageLockMode.ReadOnly, mask.PixelFormat);
        try
        {
            for (var y = 0; y < mask.Height; y++)
            {
                var row = (byte*)data.Scan0 + y * data.Stride;
                for (var x = 0; x < mask.Width; x++)
                {
                    var alpha = row[x * 4 + 3];
                    if (alpha != 0)
                        glyph.Add(new(bounds.X + x, bounds.Y + y, alpha / 255f));
                }
            }
        }
        finally { mask.UnlockBits(data); }
        _labels.Add(new Label(glyph.ToArray(), MakeHoverMask(glyph, bounds)));
    }

    public void Advance(float seconds)
    {
        for (var index = 0; index < _labels.Count; index++)
        {
            var label = _labels[index];
            label.Hover = index == HoveredLabel ? 1f : Math.Max(0, label.Hover - 2 * seconds);
        }
    }

    public unsafe void Draw(Bitmap screen, long frame)
    {
        // Sacred Gold 0x754a68 and 0x754af8 use absolute QPC seconds for the two UV offsets.
        var time = frame / (double)UpdatesPerSecond;
        var goldOffset = Offset(time, 0.024, 0.032);
        var glowOffset = Offset(time, 0.033, 0.058);
        var data = screen.LockBits(new Rectangle(0, 0, screen.Width, screen.Height),
            ImageLockMode.ReadWrite, screen.PixelFormat);
        try
        {
            foreach (var label in _labels)
            {
                foreach (var pixel in label.Glyph)
                {
                    var target = (byte*)data.Scan0 + (pixel.Y + 2) * data.Stride + (pixel.X + 4) * 4;
                    var remaining = 1 - pixel.Coverage * (160f / 255f);
                    Write(target, new Vector3(target[2], target[1], target[0]) * remaining);
                }

                foreach (var pixel in label.Glyph)
                {
                    var target = (byte*)data.Scan0 + pixel.Y * data.Stride + pixel.X * 4;
                    var uv = new Vector2(pixel.X, pixel.Y) / TexturePixels;
                    var baseColor = Sample(_gold, uv + goldOffset);
                    var glowColor = Sample(_glow, uv + glowOffset);
                    var baseAlpha = pixel.Coverage * (baseColor.W / 255f);
                    var glowAlpha = pixel.Coverage * (glowColor.W / 255f);
                    var background = new Vector3(target[2], target[1], target[0]);
                    Write(target, Vector3.Lerp(background, new(baseColor.X, baseColor.Y, baseColor.Z), baseAlpha) +
                        new Vector3(glowColor.X, glowColor.Y, glowColor.Z) * glowAlpha);
                }

                if (label.Hover > 0)
                {
                    // 0x754c45 applies a 0..16 diffuse intensity to each of the 36 offset glyph draws.
                    var intensity = MathF.Round(16 * label.Hover) / 255f;
                    foreach (var pixel in label.HoverGlyph)
                    {
                        var target = (byte*)data.Scan0 + pixel.Y * data.Stride + pixel.X * 4;
                        var uv = new Vector2(pixel.X, pixel.Y) / TexturePixels;
                        var glow = Sample(_hover, uv + glowOffset);
                        var strength = intensity * pixel.Coverage * (glow.W / 255f);
                        Write(target, new Vector3(target[2], target[1], target[0]) +
                            new Vector3(glow.X, glow.Y, glow.Z) * strength);
                    }
                }
            }
        }
        finally { screen.UnlockBits(data); }
    }

    private static Vector2 Offset(double time, double u, double v) =>
        new((float)Math.Sin(u * time), (float)Math.Sin(v * time));

    private static unsafe void Write(byte* target, Vector3 color)
    {
        target[0] = (byte)Math.Clamp((int)(color.Z + .5f), 0, 255);
        target[1] = (byte)Math.Clamp((int)(color.Y + .5f), 0, 255);
        target[2] = (byte)Math.Clamp((int)(color.X + .5f), 0, 255);
    }

    private static Vector4 Sample(TextureAsset texture, Vector2 uv)
    {
        var x = (uv.X - MathF.Floor(uv.X)) * texture.Width - 0.5f;
        var y = (uv.Y - MathF.Floor(uv.Y)) * texture.Height - 0.5f;
        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var left = (x0 + texture.Width) % texture.Width;
        var top = (y0 + texture.Height) % texture.Height;
        var right = (left + 1) % texture.Width;
        var bottom = (top + 1) % texture.Height;
        return Vector4.Lerp(
            Vector4.Lerp(Read(texture, left, top), Read(texture, right, top), x - x0),
            Vector4.Lerp(Read(texture, left, bottom), Read(texture, right, bottom), x - x0), y - y0);
    }

    private static Vector4 Read(TextureAsset texture, int x, int y)
    {
        var offset = (y * texture.Width + x) * 4;
        var rgba = texture.Rgba8;
        return new(rgba[offset], rgba[offset + 1], rgba[offset + 2], rgba[offset + 3]);
    }

    private static Pixel[] MakeHoverMask(List<Pixel> glyph, Rectangle bounds)
    {
        bounds.Inflate(HoverRadius, HoverRadius);
        var coverage = new float[bounds.Width * bounds.Height];
        foreach (var pixel in glyph)
        for (var y = -HoverRadius; y <= HoverRadius; y += 2)
        for (var x = -HoverRadius; x <= HoverRadius; x += 2)
            coverage[(pixel.Y + y - bounds.Y) * bounds.Width + pixel.X + x - bounds.X] += pixel.Coverage;

        var pixels = new List<Pixel>();
        for (var y = 0; y < bounds.Height; y++)
        for (var x = 0; x < bounds.Width; x++)
        {
            var alpha = coverage[y * bounds.Width + x];
            if (alpha > 0)
                pixels.Add(new(bounds.X + x, bounds.Y + y, alpha));
        }
        return pixels.ToArray();
    }

    private readonly record struct Pixel(int X, int Y, float Coverage);

    private sealed record Label(Pixel[] Glyph, Pixel[] HoverGlyph)
    {
        public float Hover { get; set; }
    }
}
