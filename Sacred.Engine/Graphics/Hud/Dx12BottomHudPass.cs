using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Sacred.Engine.Graphics.GameUi;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Inventory.Actors;
using Sacred.UI.Hud;
using Sacred.UI.Inventory;
using Sacred.UI.Textures;
using Vortice.Direct3D12;

namespace Sacred.Engine.Graphics.Hud;

/// <summary>Uploads original HUD atlases and draws Sacred.UI's components at output resolution.</summary>
internal sealed class Dx12BottomHudPass : IDisposable
{
    private readonly Dx12DeviceContext _graphics;
    private readonly Dx12TextureUploader _uploader;
    private readonly Task<BottomHudAssets> _load;
    private readonly Dictionary<string, int> _slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ID3D12Resource> _textures = [];
    private BottomHudAssets? _assets;
    private bool _failed;
    private readonly Dx12EquipmentPreviewPass _previews;
    private readonly Dx12InventoryPanelPass _inventory;
    private readonly Dx12ActorPortraitPass _portraits;
    private readonly Dx12NpcOverheadPass _npcOverheads;
    private readonly Dx12ItemHoverPass _itemHover;
    private readonly bool _showEnemyInfo;
    private static GameUiFont ItemDescriptionFont => GameUiFrame.Current.Item;

    public Dx12BottomHudPass(AssetManager assets, string gameDirectory,
        Dx12DeviceContext graphics, Dx12TextureUploader uploader)
    {
        _graphics = graphics;
        _uploader = uploader;
        _load = BottomHudAssets.LoadAsync(gameDirectory, name => assets.Textures.LoadTextureAsync(name));
        _previews = new(assets, graphics, uploader);
        _inventory = new(assets, gameDirectory, graphics, uploader);
        _portraits = new(assets.Textures, gameDirectory, graphics, uploader);
        _npcOverheads = new(assets.Textures, gameDirectory, graphics, uploader);
        _itemHover = new(assets.Catalog, assets.Resources, assets.Textures, gameDirectory, graphics, uploader);
        _showEnemyInfo = Dx12EnemyHoverPanel.ReadEnabled(gameDirectory);
    }
    public void BuildNpcOverheads(SceneState scene)
    {
        _npcOverheads.Build(scene);
        Dx12CombatTextPass.Build(scene, _graphics.OutputWidth, _graphics.OutputHeight);
        scene.CombatText.DrawnCreatureResistanceIcons = 0;
        if (_showEnemyInfo && scene.Hud is { Visible: true } && scene.EscapeMenu is not { IsOpen: true } &&
            !scene.Minimap.IsVisible)
            _inventory.DrawEnemyHover(scene.CombatText, ItemDescriptionFont, new(_graphics.OutputWidth, _graphics.OutputHeight));
        Dx12NetworkNoticesPass.Build(scene, _graphics.OutputWidth, _graphics.OutputHeight);
    }

    public void Build(SceneState scene)
    {
        if (scene.Hud is not { Visible: true } state || !EnsureTextures()) return;
        var assets = _assets!;
        var layout = assets.Layout;
        state.Layout = layout;
        var viewport = new Vector2(_graphics.OutputWidth, _graphics.OutputHeight);
        // Background draw data is recorded with the output UI, behind any diagnostic windows.
        var draw = GameUiFrame.Current.Background;
        var actor = scene.EquipmentUi.Actor;
        layout.QuickSlots.SetSlots(assets.SlotDefinitions.GetSlotCount(actor?.Progression.Level ?? 0),
            state.SelectedWeaponSlot, state.SelectedCombatArtSlot);
        if (actor is not null)
            _previews.Prepare(actor.EquipmentSlots.Where(s => s.Equipment.HasValue).Select(s => s.Equipment!.Value)
                .Concat(HudWeaponSet.Equipment(state.WeaponSets ?? []))
                .Concat(scene.EquipmentUi.Backpack.Items.Select(item => item.Instance.Definition))
                .Concat(_itemHover.SocketEquipment(actor))
                .Concat(scene.EquipmentUi.Backpack.Items.SelectMany(item => _itemHover.SocketEquipment(item.Instance))));
        foreach (var wing in layout.QuickSlots.Wings)
            DrawRegion(draw, wing.Region, wing.Position, viewport);
        DrawRegion(draw, layout.Panel, layout.PanelPosition, viewport);
        var mainHand = actor?.EquipmentSlots.FirstOrDefault(s => s.Type == EquipmentSlotType.RightHand)?.Equipment;
        var offhand = actor?.EquipmentSlots.FirstOrDefault(s => s.Type == EquipmentSlotType.LeftHand)?.Equipment;
        foreach (var background in layout.QuickSlots.HandBackgrounds)
            DrawRegion(draw, background.Region, background.Position, viewport);
        foreach (var background in layout.QuickSlots.CombatArtBackgrounds)
            DrawRegion(draw, background.Region, background.Position, viewport);
        var scale = BottomHudLayout.GetScale(viewport);
        for (var index = 0; index < layout.QuickSlots.HandSlots.Count; index++)
        {
            var handSlot = layout.QuickSlots.HandSlots[index];
            DrawRegion(draw, handSlot.Region, handSlot.Position, viewport);
            var set = state.WeaponSets is { } sets && index < sets.Count ? sets[index]
                : index == state.SelectedWeaponSlot ? new(mainHand, offhand) : default;
            var origin = BottomHudLayout.ToScreen(handSlot.Position, viewport);
            foreach (var hand in WeaponQuickSlotLayout.Items(set.MainHand, set.Offhand))
                _previews.Draw(draw, hand.Equipment, origin, scale, true, hand.Offset.X);
        }
        foreach (var slot in layout.QuickSlots.CombatArtSlots)
            DrawRegion(draw, slot.Region, slot.Position, viewport);
        _inventory.DrawQuickSlotArts(scene.EquipmentUi.CombatArts, layout.QuickSlots, viewport);
        DrawDial(draw, BottomHudAssets.DayNightDisc, state.DayFraction, viewport);
        DrawDial(draw, BottomHudAssets.DayNightMask, 0, viewport);
        if (scene.MainQuestDirection is { } direction)
            Dx12QuestCompass.Draw(draw, layout.QuestCompass, _slots[layout.QuestCompass.TextureName], direction, viewport);
        foreach (var decoration in layout.Decorations)
            DrawRegion(draw, decoration.Region, decoration.Position, viewport);
        foreach (var button in layout.Buttons)
        {
            var down = state.PressedButton == button.Button && state.HoveredButton == button.Button ||
                button.Button == HudButton.Inventory && scene.EquipmentUi.IsOpen;
            DrawRegion(draw, down ? button.Down : button.Up, button.Position, viewport);
        }
        _inventory.Build(scene.EquipmentUi, _previews, ItemDescriptionFont, viewport);
        _portraits.Build(scene);
        _itemHover.Build(scene, _previews, ItemDescriptionFont, viewport);
    }

    private bool EnsureTextures()
    {
        if (_assets is not null) return true;
        if (_failed || !_load.IsCompleted) return false;
        try
        {
            var assets = _load.GetAwaiter().GetResult();
            if (assets.Textures.Count > Dx12DescriptorLayout.MaximumHudTextures)
                throw new InvalidOperationException("The HUD atlas count exceeds its descriptor reservation.");
            foreach (var (name, texture) in assets.Textures)
            {
                var slot = Dx12DescriptorLayout.FirstHudTexture + _textures.Count;
                var resource = _uploader.UploadRgbaTexture(_graphics.CommandList,
                    texture.Width, texture.Height, texture.Rgba8, _graphics.CurrentFrame.TransientResources);
                _textures.Add(resource);
                _uploader.CreateShaderResourceView(resource, _graphics.SrvCpuHandle(slot));
                _slots.Add(name, slot);
            }
            _assets = assets;
            EngineLog.WriteLine($"Bottom HUD loaded: native executable definitions, {assets.Textures.Count} original atlases; level-based slots, selected/inactive backgrounds, wings and map button ready.");
            return true;
        }
        catch (Exception exception)
        {
            _failed = true;
            EngineLog.WriteLine($"Bottom HUD loading failed: {exception.Message}");
            return false;
        }
    }

    private void DrawRegion(GameUiDrawList draw, UiTextureRegion region, Vector2 position, Vector2 viewport)
    {
        var minimum = BottomHudLayout.ToScreen(position, viewport);
        draw.AddImage((nint)_slots[region.TextureName], minimum,
            minimum + region.Size * BottomHudLayout.GetScale(viewport), region.UvMinimum, region.UvMaximum);
    }

    private void DrawDial(GameUiDrawList draw, string name, float fraction, Vector2 viewport)
    {
        var r = BottomHudLayout.DialRadius;
        Vector2 Corner(float x, float y) => BottomHudLayout.ToScreen(DayNightDial.Transform(new(x, y), fraction), viewport);
        draw.AddImageQuad((nint)_slots[name], Corner(-r, -r), Corner(r, -r), Corner(r, r), Corner(-r, r),
            Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY);
    }

    public void Dispose()
    {
        // Observe faults even if this world was disposed before the asynchronous load completed.
        _ = _load.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        foreach (var texture in _textures) texture.Dispose();
        _inventory.Dispose(); _previews.Dispose();
        _portraits.Dispose();
        _npcOverheads.Dispose();
        _itemHover.Dispose();
    }
}
