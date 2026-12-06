using System.Numerics;
using Sacred.Assets.Paks.Texture;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.World.Geometry;

namespace Sacred.World.Rendering;

internal sealed class SoftwareStaticSpritePass(ITextureSource textures, WorldStaticSpriteProvider staticSprites)
{
    private const float ObjectShiftX = 47.8f;
    private const float ObjectShiftY = -0.3f;

    public async Task<StaticRenderResult> RenderAsync(
        RgbaCanvas canvas,
        IReadOnlyList<Sector> sectors,
        Vector2 centerIso,
        int width,
        int height,
        float zoom,
        IndoorTileGroup? activeIndoorGroup,
        CancellationToken cancellationToken)
    {
        var draws = new List<StaticDraw>();
        var candidates = 0;
        foreach (var sector in sectors)
        foreach (var staticObject in sector.StaticObjects.Objects)
        {
            candidates++;
            if (staticObject.IsExcludedFromNormalRender ||
                !WorldObjectSurfaceVisibility.TryResolveStatic(staticObject, activeIndoorGroup, out _))
                continue;
            var itemNullable = staticSprites.GetItem(staticObject.TypeId);
            if (itemNullable is null)
                continue;
            
            var item = itemNullable.Value;
            if (staticObject.Flags.HasFlag(StaticObjectFlags.NightOnly) &&
                item.ModelDesc.StaticSpriteFrameCount <= 1)
                continue;

            var footX = staticObject.ProjectedX + ObjectShiftX;
            var footY = staticObject.ProjectedY + ObjectShiftY;
            var screenFootX = width * 0.5f + (footX - centerIso.X) * zoom;
            var screenFootY = height * 0.5f + (footY - centerIso.Y) * zoom;
            if (screenFootX < -512 || screenFootX > width + 512 || screenFootY < -512 || screenFootY > height + 512)
                continue;
            draws.Add(new StaticDraw(
                WorldStaticDrawOrder.QueueIndex(item.ModelDesc, staticObject),
                item,
                staticObject,
                footX,
                footY,
                staticSprites.LoadAsync(staticObject)));
        }

        draws.Sort(CompareStaticDraws);
        await Task.WhenAll(draws.Select(static draw => draw.SpriteLoad)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var shadowAtlas = await TryLoadShadowAtlasAsync().ConfigureAwait(false);
        if (shadowAtlas is not null)
        {
            var shadowMask = new byte[checked(width * height)];
            foreach (var draw in draws)
            {
                var sprite = await draw.SpriteLoad.ConfigureAwait(false);
                var descriptor = draw.Item.ModelDesc;
                if (sprite is null || !descriptor.CastsStaticShadow)
                    continue;

                var geometry = StaticShadowGeometry.Create(
                    descriptor.StaticShadowAnchorX,
                    descriptor.StaticShadowAnchorY,
                    descriptor.StaticShadowContactExtent,
                    descriptor.StaticShadowProjection);
                var root = new Vector2(
                    width * 0.5f + (draw.FootX + geometry.RootOffset.X - centerIso.X) * zoom,
                    height * 0.5f + (draw.FootY + geometry.RootOffset.Y - centerIso.Y) * zoom);
                canvas.RasterizeShadow(
                    shadowMask,
                    shadowAtlas,
                    descriptor.StaticShadowAtlasCellIndex,
                    root,
                    geometry.ContactExtent * zoom,
                    geometry.Projection * zoom,
                    0.75f);
            }
            canvas.ApplyShadowMask(shadowMask);
        }

        var rendered = 0;
        var missing = 0;
        foreach (var draw in draws)
        {
            var sprite = await draw.SpriteLoad.ConfigureAwait(false);
            if (sprite is null)
            {
                missing++;
                continue;
            }
            var left = width * 0.5f + (draw.FootX - sprite.AnchorX - centerIso.X) * zoom;
            var top = height * 0.5f + (draw.FootY - sprite.AnchorY - centerIso.Y) * zoom;
            canvas.DrawTexture(
                new TextureAsset($"static-{sprite.GroupId}", sprite.Width, sprite.Height, sprite.Rgba),
                left,
                top,
                sprite.Width * zoom,
                sprite.Height * zoom);
            rendered++;
        }
        return new StaticRenderResult(candidates, rendered, missing);
    }

    private async Task<TextureAsset?> TryLoadShadowAtlasAsync()
    {
        try
        {
            var atlas = await textures.LoadTextureAsync("SHADOW_TREE00.TGA").ConfigureAwait(false);
            return atlas.Width % StaticShadowGeometry.AtlasColumns == 0 &&
                   atlas.Height % StaticShadowGeometry.AtlasRows == 0
                ? atlas
                : null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    private static int CompareStaticDraws(StaticDraw left, StaticDraw right)
    {
        var queue = left.QueueIndex.CompareTo(right.QueueIndex);
        if (queue != 0)
            return queue;
        return WorldStaticDrawOrder.Compare(left.Object, right.Object);
    }

    private readonly record struct StaticDraw(
        int QueueIndex,
        ItemsPakEntry Item,
        StaticWorldObject Object,
        float FootX,
        float FootY,
        Task<WorldStaticSprite?> SpriteLoad);
    public readonly record struct StaticRenderResult(int Candidates, int Rendered, int Missing);
}
