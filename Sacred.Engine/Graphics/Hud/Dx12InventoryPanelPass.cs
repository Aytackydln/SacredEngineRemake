using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Sacred.Engine.Graphics.GameUi;
using Sacred.Core.GameRes;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.UI.Character;
using Sacred.UI.CombatArts;
using Sacred.UI.Hud;
using Sacred.UI.Inventory;
using Vortice.Direct3D12;

namespace Sacred.Engine.Graphics.Hud;

/// <summary>Hosts the right-hand character column and independent lower-left inventory pages.</summary>
internal sealed class Dx12InventoryPanelPass : IDisposable
{
    private readonly Dx12DeviceContext _graphics;
    private readonly Dx12TextureUploader _uploader;
    private readonly Task<InventoryPanelAssets> _loading;
    private readonly Dictionary<string, int> _slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ID3D12Resource> _textures = [];
    private InventoryPanelAssets? _assets;
    private bool _failed;
    private readonly GameResStore _resources;
    private readonly CharacterStatLabels _statLabels;
    private readonly EquippedBonusContent _bonuses;
    private readonly bool _gold;

    public Dx12InventoryPanelPass(AssetManager assets, string gameDirectory,
        Dx12DeviceContext graphics, Dx12TextureUploader uploader)
    {
        _graphics = graphics; _uploader = uploader;
        _resources = assets.Resources;
        _statLabels = new(_resources);
        _bonuses = new(_resources, assets.ItemSets);
        _gold = assets.CreatureTemplates?.Entries.FirstOrDefault()?.RecordSize == 86;
        _loading = InventoryPanelAssets.LoadAsync(gameDirectory, name => assets.Textures.LoadTextureAsync(name));
    }

    public void Build(EquipmentUiState state, Dx12EquipmentPreviewPass previews, GameUiFont font, Vector2 viewport)
    {
        if (state.Actor is not { } actor || !EnsureAssets()) return;
        state.Layout ??= new(actor, _assets!.Equipment) { StatsCloseBounds = _assets.Stats.Layout.CloseBounds };
        if (!state.IsOpen) return;
        var origin = InventoryPanelLayout.Origin(viewport);
        var scale = BottomHudLayout.GetScale(viewport);
        var draw = GameUiFrame.Current.Background;
        Dx12PlayerStatsPanel.Build(_assets!.Stats.Layout, actor, _statLabels, draw, font, _slots,
            origin + InventoryPanelLayout.StatsOrigin * scale, scale, state.ReportedAttackSpeedPercent ?? actor.AttackSpeedPercent);
        Dx12EquipmentSlotsPanel.Build(_assets.Equipment, state.Layout.Equipment, actor, state.SelectedSlot,
            previews, draw, _slots, origin + InventoryPanelLayout.EquipmentOrigin * scale, scale);
        Dx12EquippedBonusBadge.Build(_assets.Equipment, state.Layout.Equipment, _bonuses, actor, state.ItemHover.DebugEquipmentBonuses, font, _slots,
            origin + InventoryPanelLayout.EquipmentOrigin * scale, scale, viewport);
        var tabsOrigin = InventoryTabsLayout.Origin(viewport);
        var contentOrigin = InventoryTabsLayout.ContentToScreen(Vector2.Zero, viewport);
        var artwork = new Dx12UiArtwork(draw, _slots, contentOrigin, scale);
        var maximum = contentOrigin + new Vector2(InventoryTabsLayout.Width, InventoryTabsLayout.ContentHeight) * scale;
        draw.AddRectFilled(contentOrigin, maximum, ItemDescriptionFrame.BackgroundArgb);
        draw.PushClipRect(contentOrigin, maximum, true);
        if (state.ActiveTab == InventoryTab.CombatArts)
            Dx12CombatArtPanel.Build(state.CombatArts, actor, _assets!, _resources, _gold, draw, _slots, contentOrigin, scale);
        else DrawBackpack(state, previews, draw, contentOrigin, scale);
        draw.PopClipRect();
        DrawTabs(state, draw, font, tabsOrigin, scale);
        var close = InventoryTabsLayout.CloseBounds;
        var tabArtwork = new Dx12UiArtwork(draw, _slots, tabsOrigin, scale);
        var closeHovered = close.Contains((GameUiFrame.Current.Pointer - tabsOrigin) / scale);
        tabArtwork.Draw(_assets.Pages.CloseButton, close.Position, closeHovered ? 0xFFFFFFFF : 0xFFE0E0E0, close.Size);
        foreach (var piece in _assets!.Pages.Frame) artwork.Draw(piece.Art, piece.Position);
    }

    private void DrawBackpack(EquipmentUiState state, Dx12EquipmentPreviewPass previews, GameUiDrawList draw, Vector2 origin, float scale)
    {
        var artwork = new Dx12UiArtwork(draw, _slots, origin, scale);
        var grid = state.Backpack;
        var cellSize = grid.CellSize;
        for (var y = 0; y < grid.Height; y++)
        for (var x = 0; x < grid.Width; x++)
            artwork.Draw(_assets!.Pages.BackpackCell, new Vector2(x, y) * cellSize, size: new Vector2(cellSize));
        foreach (var item in grid.Items)
        {
            var bounds = grid.GetItemBounds(item);
            var minimum = origin + bounds.Position * scale;
            var maximum = origin + bounds.Maximum * scale;
            var hovered = ReferenceEquals(state.ItemHover.BackpackItem, item);
            if (hovered) draw.AddRectFilled(minimum, maximum, 0x506093BB);
            var definition = item.Instance.Definition;
            var centerOffset = (bounds.Size - new Vector2(definition.Width, definition.Height) * cellSize) * (scale / 2);
            previews.Draw(draw, definition, minimum + centerOffset, scale * cellSize / BackpackContents.NativeCellSize, hand: false);
        }
    }

    public void DrawQuickSlotArts(CombatArtPanelState state, BottomHudQuickSlotLayout layout, Vector2 viewport)
    {
        if (!EnsureAssets()) return;
        var draw = GameUiFrame.Current.Background;
        for (var index = 0; index < layout.CombatArtSlots.Count; index++)
        {
            if (state.QuickSlots[index] is not { } code || !state.CanAssign(code)) continue;
            var bounds = BottomHudQuickSlotLayout.GetBounds(layout.CombatArtSlots[index], viewport);
            var inset = new Vector2(6) * BottomHudLayout.GetScale(viewport);
            var position = bounds.Position + inset;
            var size = bounds.Size - inset * 2;
            if (_assets!.CombatArts.GetIcon(code, learned: true) is { } icon)
                new Dx12UiArtwork(draw, _slots, position, 1).Draw(icon, Vector2.Zero, size: size);
            else
                Dx12CombatArtPanel.DrawIcon(code, _gold, draw, _slots, position, size);
        }
    }

    public void DrawEnemyHover(CombatTextSceneState state, GameUiFont font, Vector2 viewport)
    {
        if (state.HoveredCreature is not { } target || !EnsureAssets()) return;
        state.DrawnCreatureResistanceIcons = Dx12EnemyHoverPanel.Draw(target, viewport, font,
            _assets!.Stats.Layout.ElementIcons, _slots, _statLabels.Text(1070, "Level"));
    }

    private void DrawTabs(EquipmentUiState state, GameUiDrawList draw, GameUiFont font, Vector2 origin, float scale)
    {
        var pages = _assets!.Pages;
        var artwork = new Dx12UiArtwork(draw, _slots, origin, scale);
        foreach (var tab in new[] { InventoryTab.Inventory, InventoryTab.CombatArts })
        {
            var bounds = InventoryTabsLayout.TabBounds(tab);
            var minimum = origin + bounds.Position * scale;
            var selected = state.ActiveTab == tab;
            var color = selected ? 0xFFFFFFFF : 0xFFB6B6B6;
            artwork.Draw(pages.TabLeft, bounds.Position, color);
            artwork.Draw(pages.TabMiddle, bounds.Position + new Vector2(pages.TabLeft.Size.X, 0), color,
                new Vector2(bounds.Size.X - pages.TabLeft.Size.X - pages.TabRight.Size.X, pages.TabMiddle.Size.Y));
            artwork.Draw(pages.TabRight, bounds.Position + new Vector2(bounds.Size.X - pages.TabRight.Size.X, 0), color);
            var label = tab == InventoryTab.Inventory ? _resources.Strings.GetValueOrDefault(0x483u, "Inventory")
                : _resources.Strings.GetValueOrDefault(0x484u, "Combat Arts");
            var fontSize = 16 * scale;
            var textSize = font.CalcTextSizeA(fontSize, float.MaxValue, 0, label);
            draw.AddText(font, fontSize, minimum + (bounds.Size * scale - textSize) / 2,
                selected ? 0xFFFFFFFF : 0xFFAAD6E6, label);
        }
    }

    private bool EnsureAssets()
    {
        if (_assets is not null) return true;
        if (_failed || !_loading.IsCompleted) return false;
        try
        {
            var assets = _loading.GetAwaiter().GetResult();
            if (assets.Textures.Count > Dx12DescriptorLayout.MaximumEquipmentAtlases)
                throw new InvalidOperationException("Equipment artwork exceeds its atlas reservation.");
            foreach (var (name, texture) in assets.Textures)
            {
                var slot = Dx12DescriptorLayout.FirstEquipmentArt + _textures.Count;
                var resource = _uploader.UploadRgbaTexture(_graphics.CommandList, texture.Width, texture.Height,
                    texture.Rgba8, _graphics.CurrentFrame.TransientResources);
                _textures.Add(resource); _slots.Add(name, slot);
                _uploader.CreateShaderResourceView(resource, _graphics.SrvCpuHandle(slot));
            }
            _assets = assets;
            EngineLog.WriteLine($"Inventory artwork loaded: {assets.Textures.Count} original atlases; Inventory and character Combat Arts tabs ready.");
            return true;
        }
        catch (Exception error)
        {
            _failed = true; EngineLog.WriteLine($"Inventory artwork unavailable: {error.Message}"); return false;
        }
    }

    public void Dispose()
    {
        _ = _loading.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        foreach (var texture in _textures) texture.Dispose();
    }
}
