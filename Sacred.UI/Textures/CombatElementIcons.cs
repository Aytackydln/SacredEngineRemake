using System.Collections.Generic;
using Sacred.Assets.Executable;
using Sacred.Core.UI;

namespace Sacred.UI.Textures;

/// <summary>Original GUI_main_06 crops in physical, fire, magic and poison order.</summary>
public static class CombatElementIcons
{
    public const int Count = 4;
    public static int Damage(int element) => 205 + element;
    public static int Resistance(int element) => 209 + element;

    public static IReadOnlyDictionary<int, UiTextureRegion> Read(IReadOnlyList<SacredExecutableUiTextureDefinitionLayout> table)
    {
        // Gold's statistics renderer uses two authored rows. Demo uses the first row.
        var hasResistanceRow = SacredUiTextureTable.GetTextureName(table[Resistance(0)]) ==
            SacredUiTextureTable.GetTextureName(table[Damage(0)]);
        var icons = new Dictionary<int, UiTextureRegion>();
        for (var element = 0; element < Count; element++)
        {
            var damage = Damage(element);
            var resistance = Resistance(element);
            icons.Add(damage, new(table[damage]));
            icons.Add(resistance, hasResistanceRow ? new(table[resistance]) : icons[damage]);
        }
        return icons;
    }
}
