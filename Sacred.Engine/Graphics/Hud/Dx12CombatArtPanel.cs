using System.Collections.Generic;
using System.Numerics;
using Sacred.Engine.Graphics.GameUi;
using Sacred.Core.GameRes;
using Sacred.Inventory.Actors;
using Sacred.UI.CombatArts;
using Sacred.UI.Inventory;

namespace Sacred.Engine.Graphics.Hud;

/// <summary>Draws the bound character's rune pool with acquired ranks and native atlas icons.</summary>
internal static class Dx12CombatArtPanel
{
    public static void Build(CombatArtPanelState state, SacredGameActor actor, InventoryPanelAssets assets,
        GameResStore resources, bool gold, GameUiDrawList draw, IReadOnlyDictionary<string, int> textures,
        Vector2 origin, float scale)
    {
        var artwork = new Dx12UiArtwork(draw, textures, origin, scale);
        var x = 0f;
        foreach (var background in assets.CombatArts.Backgrounds[actor.CharacterClass])
        {
            artwork.Draw(background, new(x, 0), actor.CharacterClass == SacredCharacterClass.WoodElf ? 0xCFFFFFFF : 0xAFFFFFFF);
            x += background.Size.X;
        }
        var localMouse = (GameUiFrame.Current.Pointer - origin) / scale;
        var hoveredCode = CombatArtPanelLayout.HitTest(actor, localMouse);
        foreach (var slot in CombatArtPanelLayout.GetSlots(actor))
        {
            var rank = state.Rank(slot.Code);
            var cell = slot.Bounds;
            var minimum = origin + cell.Position * scale;
            if (assets.CombatArts.GetIcon(slot.Code, rank > 0) is { } icon)
                artwork.Draw(icon, cell.Position, size: cell.Size);
            else
                DrawIcon(slot.Code, gold, draw, textures, minimum, cell.Size * scale,
                    rank > 0 ? 0xFFFFFFFF : 0xAA999999);
            if (state.SelectedCode == slot.Code)
                draw.AddRect(minimum, origin + cell.Maximum * scale, 0xFF6093BB, 0, 2 * scale);
            if (hoveredCode == slot.Code)
            {
                var nameId = Sacred.Core.CombatArts.SacredCombatArtDefinition.GetNameResource(slot.Code) ?? 0;
                var name = resources.Strings.GetValueOrDefault(nameId, $"Combat art {slot.Code}");
                GameUiFrame.Current.Tooltip($"{name}\n{(rank > 0 ? $"Level {rank}" : "Not learned.")}");
            }
        }
    }

    public static void DrawIcon(ushort code, bool gold, GameUiDrawList draw,
        IReadOnlyDictionary<string, int> textures, Vector2 minimum, Vector2 size, uint tint = 0xFFFFFFFF)
    {
        if (CharacterCombatArtIconSelectors.Resolve(code, gold) is { } icon &&
            textures.TryGetValue(icon.TextureName, out var texture))
            draw.AddImage(texture, minimum, minimum + size,
                new Vector2(icon.X, icon.Y) / 256, new Vector2(icon.X + 64, icon.Y + 64) / 256, tint);
        else
            Text(draw, minimum + new Vector2(4), 1, code.ToString(), tint);
    }

    private static void Text(GameUiDrawList draw, Vector2 position, float scale, string text, uint color = 0xFFE6DFCE) =>
        draw.AddText(GameUiFrame.Current.Body, 14 * scale, position, color, text);
}
