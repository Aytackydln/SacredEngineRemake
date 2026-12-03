using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Sacred.Assets.Executable;
using Sacred.Assets.Paks.Texture;
using Sacred.Core.UI;
using Sacred.Inventory.Actors;
using Sacred.UI.Textures;

namespace Sacred.UI.CombatArts;

/// <summary>Loads the combat-art atlases named by the installed executable's UI table.</summary>
public sealed class CombatArtPanelAssets
{
    public IReadOnlyDictionary<string, TextureAsset> Textures { get; }
    public IReadOnlyDictionary<SacredCharacterClass, IReadOnlyList<UiTextureRegion>> Backgrounds { get; }
    private readonly IReadOnlyDictionary<ushort, (UiTextureRegion Disabled, UiTextureRegion Enabled)> _icons;

    private CombatArtPanelAssets(Dictionary<string, TextureAsset> textures,
        IReadOnlyList<SacredExecutableUiTextureDefinitionLayout> definitions,
        IReadOnlyDictionary<ushort, (UiTextureRegion Disabled, UiTextureRegion Enabled)> icons)
    {
        Textures = textures;
        _icons = icons;
        Backgrounds = Enum.GetValues<SacredCharacterClass>().ToDictionary(character => character,
            character => (IReadOnlyList<UiTextureRegion>)definitions
                .Where(record => SacredUiTextureTable.GetTextureName(record)
                    .StartsWith($"GUI_HERO_{Suffix(character)}", StringComparison.OrdinalIgnoreCase))
                .Select(record => new UiTextureRegion(record)).OrderBy(art => art.TextureName).ToArray());
    }

    public UiTextureRegion? GetIcon(ushort code, bool learned) =>
        _icons.TryGetValue(code, out var icons) ? (learned ? icons.Enabled : icons.Disabled) : null;

    private static string Suffix(SacredCharacterClass character) => character switch
    {
        SacredCharacterClass.Seraphim => "SERA",
        SacredCharacterClass.Gladiator => "GLAD",
        SacredCharacterClass.BattleMage => "MAGE",
        SacredCharacterClass.DarkElf => "DELF",
        SacredCharacterClass.WoodElf => "WELF",
        SacredCharacterClass.Vampiress => "VAMP",
        SacredCharacterClass.Dwarf => "DWA",
        SacredCharacterClass.Daemon => "DAE",
        _ => throw new ArgumentOutOfRangeException(nameof(character))
    };

    public static async Task<CombatArtPanelAssets> LoadAsync(
        IReadOnlyList<SacredExecutableUiTextureDefinitionLayout> definitions,
        Func<string, Task<TextureAsset>> loadTexture, string? executable = null)
    {
        var textures = new Dictionary<string, TextureAsset>(StringComparer.OrdinalIgnoreCase);
        var names = definitions.Select(SacredUiTextureTable.GetTextureName)
            .Where(name => name.StartsWith("GUI_spell", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("GUI_HERO_", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names) textures.Add(name, await loadTexture(name).ConfigureAwait(false));
        var icons = new Dictionary<ushort, (UiTextureRegion Disabled, UiTextureRegion Enabled)>();
        if (executable is not null)
        {
            var image = await File.ReadAllBytesAsync(executable).ConfigureAwait(false);
            foreach (var (code, art) in SacredCombatArtIconDefinitions.Read(image))
            {
                if (art.Disabled == 0 || art.Enabled == 0 ||
                    art.Disabled >= definitions.Count || art.Enabled >= definitions.Count) continue;
                var disabled = new UiTextureRegion(definitions[(int)art.Disabled]);
                var enabled = new UiTextureRegion(definitions[(int)art.Enabled]);
                if (!textures.ContainsKey(disabled.TextureName) || !textures.ContainsKey(enabled.TextureName)) continue;
                icons.Add(code, (disabled, enabled));
            }
        }
        return new(textures, definitions, icons);
    }
}
