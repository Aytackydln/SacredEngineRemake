using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Sacred.Engine.Rendering;

/// <summary>Animates the two shipped menu texture layers with a small height-field ripple grid.</summary>
internal sealed class MainMenuWater : IDisposable
{
    private const int Columns = 64;
    private const int Rows = 64;
    private const float StepSeconds = 1f / 30;
    private readonly Bitmap _image;
    private readonly int[] _basePixels;
    private readonly int[] _distortedPixels;
    private readonly Random _random = new(0x5AC);
    private readonly float[] _height = new float[Columns * Rows];
    private readonly float[] _velocity = new float[Columns * Rows];
    private float _elapsed;
    private float _untilDrop;

    public MainMenuWater(Bitmap source)
    {
        _image = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        _basePixels = new int[source.Width * source.Height];
        _distortedPixels = new int[_basePixels.Length];
        var data = source.LockBits(new Rectangle(0, 0, source.Width, source.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { Marshal.Copy(data.Scan0, _basePixels, 0, _basePixels.Length); }
        finally { source.UnlockBits(data); }
        Resample();
    }

    public Bitmap Image => _image;

    public bool Advance(float seconds)
    {
        _elapsed += Math.Clamp(seconds, 0, .1f);
        if (_elapsed < StepSeconds)
            return false;

        while (_elapsed >= StepSeconds)
        {
            _elapsed -= StepSeconds;
            _untilDrop -= StepSeconds;
            if (_untilDrop <= 0)
                AddDrop();

            for (var y = 1; y < Rows - 1; y++)
            for (var x = 1; x < Columns - 1; x++)
            {
                var cell = y * Columns + x;
                var cardinal = _height[cell - 1] + _height[cell + 1] +
                    _height[cell - Columns] + _height[cell + Columns];
                var diagonal = _height[cell - Columns - 1] + _height[cell - Columns + 1] +
                    _height[cell + Columns - 1] + _height[cell + Columns + 1];
                // Gold 0x75F173–0x75F21E weights the cardinal and diagonal samples separately.
                var velocity = _velocity[cell];
                if (MathF.Abs(velocity) > .003f)
                    velocity *= .99f;
                var neighborMean = cardinal / 6f + diagonal / 12f;
                _velocity[cell] = velocity + .25f * (neighborMean - _height[cell]);
            }
            for (var cell = 0; cell < _height.Length; cell++)
                _height[cell] += _velocity[cell];
        }
        Resample();
        return true;
    }

    private void AddDrop()
    {
        // Gold 0x75EFAC–0x75EFFA selects x in [0.3, 0.7], y = 0.9 and 1.5–4 seconds between drops.
        // The disturbance at 0x75F829 uses a 0.15 center impulse and half-strength neighbors.
        _untilDrop = 1.5f + 2.5f * _random.NextSingle();
        var x = (int)((Columns - 1) * (.3f + .4f * _random.NextSingle()));
        var cell = (int)((Rows - 1) * .9f) * Columns + x;
        _velocity[cell] -= .15f;
        _velocity[cell - 1] -= .075f;
        _velocity[cell + 1] -= .075f;
        _velocity[cell - Columns] -= .075f;
        _velocity[cell + Columns] -= .075f;
    }

    private void Resample()
    {
        var width = _image.Width;
        var height = _image.Height;
        for (var y = 0; y < height; y++)
        {
            var gridY = y * (Rows - 1f) / height;
            var row = (int)gridY * Columns;
            var fractionY = gridY - (int)gridY;
            for (var x = 0; x < width; x++)
            {
                var gridX = x * (Columns - 1f) / width;
                var cell = row + (int)gridX;
                var fractionX = gridX - (int)gridX;
                var topLeft = _height[cell];
                var topRight = _height[cell + 1];
                var bottomLeft = _height[cell + Columns];
                var bottomRight = _height[cell + Columns + 1];
                var slopeX = Lerp(topRight - topLeft, bottomRight - bottomLeft, fractionY);
                var slopeY = Lerp(bottomLeft - topLeft, bottomRight - topRight, fractionX);
                var sourceX = Math.Clamp(x + (int)(slopeX * 100), 0, width - 1);
                var sourceY = Math.Clamp(y + (int)(slopeY * 55), 0, height - 1);
                _distortedPixels[y * width + x] = _basePixels[sourceY * width + sourceX];
            }
        }
        var data = _image.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try { Marshal.Copy(_distortedPixels, 0, data.Scan0, _distortedPixels.Length); }
        finally { _image.UnlockBits(data); }
    }

    private static float Lerp(float start, float end, float amount) => start + (end - start) * amount;

    public void Dispose() => _image.Dispose();
}
