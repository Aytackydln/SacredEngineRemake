using System;
using System.Numerics;
using Sacred.Assets.Paks.Texture;
using Sacred.Core.Pak.Items;
using Sacred.Engine.Rendering;
using Sacred.Shaders;
using Sacred.World.Geometry;

namespace Sacred.Engine.Graphics.Sprites;

/// <summary>Projects atlas-backed shadows into their own frame-local stream.</summary>
internal unsafe struct Dx12SpriteShadowWriter(Dx12SpriteTextureCache textures, WorldScreenTransform transform,
    int renderWidth, int renderHeight, StaticSpriteShadowInstance* instances)
{
    private const uint DirectionalShadowFlag = 0x00000100;
    private const uint IndoorSurfaceShadowFlag = 0x00000200;
    private StaticSpriteAsset? _atlas;
    private bool _textureReady;
    private bool _previousLegacyInstanceCastsShadow;

    public int Count { get; private set; }
    public uint TextureSlot { get; private set; }
    public Vector2 AtlasTexelSize { get; private set; }
    public int LegacyDrawCallCount { get; private set; }

    public Projection Project(in TerrainStaticSprite sprite)
    {
        if (sprite.Shadow is not { } shadow)
            return default;

        if (_atlas is null)
        {
            _atlas = shadow.Atlas;
            _textureReady = textures.TryGetStaticSlot(_atlas, out var slot);
            TextureSlot = slot;
            if (_textureReady)
                AtlasTexelSize = new(1.0f / Math.Max(1, _atlas.AtlasWidth), 1.0f / Math.Max(1, _atlas.AtlasHeight));
        }

        if (!_textureReady)
            return default;

        var root = transform.ToScreen(sprite.DepthX + shadow.RootOffsetX, sprite.DepthY + shadow.RootOffsetY);
        var contact = transform.Scale(shadow.ContactExtent);
        var length = transform.Scale(shadow.ProjectionExtent);
        var radius = MathF.Abs(contact) + MathF.Abs(length) * 1.75f;
        var visible = radius > 0.0f && SpriteViewport.Intersects(
            root.X - radius, root.Y - radius, radius * 2.0f, radius * 2.0f, renderWidth, renderHeight);
        return new(true, visible, root, contact, length, shadow);
    }

    public void ObservePainterOrder(bool castsShadow)
    {
        // The former shared stream needed a new draw after every interruption by a non-caster.
        if (castsShadow && !_previousLegacyInstanceCastsShadow)
            LegacyDrawCallCount++;
        _previousLegacyInstanceCastsShadow = castsShadow;
    }

    public void Write(in Projection projection, bool indoor)
    {
        var shadow = projection.Shadow;
        var flags = (uint)shadow.AtlasCellIndex;
        if (shadow.Projection == SacredItemStaticShadowProjection.Directional)
            flags |= DirectionalShadowFlag;
        if (indoor)
            flags |= IndoorSurfaceShadowFlag;
        instances[Count++] = new(projection.Root.X, projection.Root.Y, projection.Contact, projection.Length, flags);
    }

    public readonly record struct Projection(bool HasShadow, bool Visible, Vector2 Root, float Contact,
        float Length, TerrainStaticShadow Shadow);
}
