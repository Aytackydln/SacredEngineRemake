using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sacred.Core.GameBin.Sets;
using Sacred.Core.GameRes;
using Sacred.Core.Pak.Weapon.Bonuses;
using Sacred.Inventory.Actors;
using Sacred.Core.Runtime;

namespace Sacred.UI.Inventory;

public sealed class EquippedBonusContent(GameResStore resources, IReadOnlyList<SacredSetEntry> sets)
{
    public bool HasBonuses(SacredGameActor actor) =>
        actor.ResistanceBonus.ActiveMask != 0 || EquippedResources(actor).Any(id =>
            sets.Any(set => !set.IsEmpty && set.ItemIds.Contains(id)));

    public IReadOnlyList<ItemDescriptionLine> Build(SacredGameActor actor)
    {
        var lines = new List<ItemDescriptionLine>();
        for (var index = 0; index < 4; index++)
        {
            var element = (SacredEquipmentElement)index;
            if (!actor.ResistanceBonus.IsActive(element)) continue;
            var name = resources.GetString($"INVENTAR_RES_{element.ToString().ToUpperInvariant()}", $"{element} Resistance");
            lines.Add(new($"{name} +{SacredResistanceBonus.Percentage}%",
                ItemDescriptionColors.Modifier((ushort)(801 + index))));
        }

        var equipped = EquippedResources(actor).ToHashSet();
        foreach (var set in sets)
        {
            if (set.IsEmpty || !set.ItemIds.Any(equipped.Contains)) continue;
            var title = resources.Strings.GetValueOrDefault(set.NameResourceId,
                resources.GetString($"SetName{set.SetIndex}", $"Set {set.SetIndex}"));
            lines.Add(new(title, 0xFFFFD070) { IsHeading = true });
            // Gold's set popup lists the entire set in archive order, with equipped
            // names in green and missing names in red (pureHD 0x571B25..0x571B98).
            foreach (var id in set.ItemIds)
            {
                var name = resources.GetString(id.ToString(CultureInfo.InvariantCulture), "");
                if (name.Length != 0)
                    lines.Add(new(name, equipped.Contains(id) ? ItemDescriptionColors.Set : 0xFFFF0000));
            }
        }
        return lines;
    }

    private static IEnumerable<uint> EquippedResources(SacredGameActor actor)
    {
        foreach (var item in actor.Inventory.EquippedItems)
        {
            yield return item.Definition.IdemId;
            for (var index = 0; index < item.SocketRecords.Count && index < 8; index++)
                if (item.SlotTypes[index] is >= 1 and <= 4 && item.SocketRecords[index].ItemType != 0)
                    yield return item.SocketRecords[index].ItemType;
        }
    }
}
