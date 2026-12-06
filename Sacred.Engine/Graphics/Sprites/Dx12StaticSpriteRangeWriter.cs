using System.Collections.Generic;
using Sacred.Assets.Paks.Texture;

namespace Sacred.Engine.Graphics.Sprites;

/// <summary>Groups consecutive instances that share the same draw state.</summary>
internal struct Dx12StaticSpriteRangeWriter(List<StaticSpriteDrawRange> ranges)
{
    private int _start = -1;
    private StaticSpriteRangeKey _key;

    public void Add(int instance, StaticSpriteRangeKey key)
    {
        if (_start >= 0 && _key == key)
            return;

        Complete(instance);
        _start = instance;
        _key = key;
    }

    public void Complete(int end)
    {
        if (_start < 0)
            return;

        ranges.Add(new(_start, end - _start, _key.IsUnlit, _key.RequiresAlphaBlend,
            _key.IsPostModel, _key.IsFrontLayer, _key.ParticleEncoding) { UsesSpriteDepth = _key.UsesSpriteDepth });
    }
}

internal readonly record struct StaticSpriteRangeKey(bool IsUnlit, bool RequiresAlphaBlend, bool IsPostModel,
    bool IsFrontLayer, bool UsesSpriteDepth, SacredTextureChannelEncoding? ParticleEncoding);
