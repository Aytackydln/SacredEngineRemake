using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Sacred.Assets.Paks.Texture;
using Sacred.UI.Character;
using Sacred.UI.CombatArts;

namespace Sacred.UI.Inventory;

/// <summary>Composes character-column artwork and the tabbed inventory's combat-art atlases.</summary>
public sealed class InventoryPanelAssets
{
    public EquipmentPanelAssets Equipment { get; }
    public PlayerStatsAssets Stats { get; }
    public CombatArtPanelAssets CombatArts { get; }
    public InventoryPageArtwork Pages { get; }
    public IReadOnlyDictionary<string, TextureAsset> Textures { get; }

    private InventoryPanelAssets(EquipmentPanelAssets equipment, PlayerStatsAssets stats, CombatArtPanelAssets combatArts,
        InventoryPageArtwork pages, IReadOnlyDictionary<string, TextureAsset> pageTextures)
    {
        Equipment = equipment; Stats = stats;
        CombatArts = combatArts;
        Pages = pages;
        Textures = equipment.Textures.Concat(stats.Textures).Concat(combatArts.Textures).Concat(pageTextures)
            .DistinctBy(t => t.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(t => t.Key, t => t.Value, StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<InventoryPanelAssets> LoadAsync(string gameDirectory,
        Func<string, Task<TextureAsset>> loadTexture)
    {
        var equipment = await EquipmentPanelAssets.LoadAsync(gameDirectory, loadTexture).ConfigureAwait(false);
        var stats = await PlayerStatsAssets.LoadAsync(equipment.Definitions, loadTexture).ConfigureAwait(false);
        var executable = Path.Combine(gameDirectory, "Sacred.exe");
        if (!File.Exists(executable)) executable = Path.Combine(gameDirectory, "pureHD.exe");
        var combatArts = await CombatArtPanelAssets.LoadAsync(equipment.Definitions, loadTexture, executable).ConfigureAwait(false);

        var pages = new InventoryPageArtwork(equipment.Definitions);
        var pageTextures = new Dictionary<string, TextureAsset>(StringComparer.OrdinalIgnoreCase);
        var textures = pages.Frame.Select(piece => piece.Art)
            .Concat([pages.BackpackCell, pages.TabLeft, pages.TabMiddle, pages.TabRight, pages.CloseButton])
            .Select(art => art.TextureName).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var name in textures)
        {
            if (equipment.Textures.ContainsKey(name) || stats.Textures.ContainsKey(name)) continue;
            pageTextures.Add(name, await loadTexture(name).ConfigureAwait(false));
        }
        return new(equipment, stats, combatArts, pages, pageTextures);
    }
}
