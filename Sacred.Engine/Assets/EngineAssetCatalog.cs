using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Sacred.Assets.CombatArts;
using Sacred.Assets.Paks.Tiles;
using Sacred.Core.GameBin.Sets;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Weapon;
using Sacred.GameplayHost.World;
using Sacred.Inventory.Actors;
using Sacred.Inventory.Items;

namespace Sacred.Engine.Assets;

/// <summary>Indexes installation item, tile, equipment and item-set definitions.</summary>
internal sealed class EngineAssetCatalog : IGameplayResourceCatalog
{
    private readonly TilesPakArchive _tilesPak;
    private readonly FrozenDictionary<ushort, ItemsPakEntry> _itemsByModelId;
    private readonly FrozenDictionary<uint, ItemsPakEntry[]> _itemsByItemId;
    private readonly FrozenDictionary<ushort, SacredEquipment> _equipmentByModelId;
    private readonly SacredCombatArtCatalog _combatArts;
    private readonly IReadOnlyList<SacredEquipment>[] _itemSetEquipment;

    public EngineAssetCatalog(TilesPakArchive tilesPak, IReadOnlyList<ItemsPakEntry> items,
        IReadOnlyList<SacredEquipment> equipment, IReadOnlyList<SacredSetEntry> itemSets)
    {
        _tilesPak = tilesPak;
        _itemsByModelId = items.ToFrozenDictionary(static item => item.ItemIndex);
        PlayableCharacterLightRadius = FindLargestAuthoredLightRadius(items);
        ItemSets = itemSets;
        _equipmentByModelId = SacredEquipmentVisualResolver.Resolve(_itemsByModelId, equipment)
            .ToFrozenDictionary(static item => checked((ushort)item.IdemId));
        _combatArts = new(items, equipment);
        _itemsByModelId = items.Select(item => _equipmentByModelId.TryGetValue(item.ItemIndex, out var entry)
                ? entry.Item : item).ToFrozenDictionary(static item => item.ItemIndex);
        _itemsByItemId = _itemsByModelId.Values
            .GroupBy(static item => item.ModelDesc.ItemId)
            .ToFrozenDictionary(static group => group.Key, static group => group.ToArray());
        _itemSetEquipment = BuildItemSetEquipment(itemSets);
    }

    public float PlayableCharacterLightRadius { get; }
    public IReadOnlyList<SacredSetEntry> ItemSets { get; }

    public void ConfigureAppearance(SacredGameActor actor)
    {
        SacredActorAppearance.Configure(actor, _equipmentByModelId.Values);
        actor.Progression.ConfigureCombatArts(_combatArts.Entries);
    }

    public TileDefinition? GetTileDefinition(uint tileId) => _tilesPak.Get(tileId);

    public ItemsPakEntry? GetItem(uint typeId)
    {
        if (typeId > ushort.MaxValue)
            return null;

        return _itemsByModelId.TryGetValue((ushort)typeId, out var item) ? item : null;
    }

    /// <summary>Looks up equipment by the original Items.pak model row.</summary>
    public bool TryGetEquipmentDefinition(uint modelId, out SacredEquipment equipment)
    {
        equipment = default;
        return modelId <= ushort.MaxValue && _equipmentByModelId.TryGetValue((ushort)modelId, out equipment);
    }

    public bool TryGetEquipmentResource(uint itemId, out SacredEquipment equipment)
    {
        equipment = default;
        if (_itemsByItemId.TryGetValue(itemId, out var items))
        {
            foreach (var item in items)
            {
                if (_equipmentByModelId.TryGetValue(item.ItemIndex, out equipment))
                    return true;
            }
        }

        return itemId <= ushort.MaxValue &&
               _equipmentByModelId.TryGetValue((ushort)itemId, out equipment);
    }

    private IReadOnlyList<SacredEquipment>[] BuildItemSetEquipment(IReadOnlyList<SacredSetEntry> sets)
    {
        var result = new IReadOnlyList<SacredEquipment>[sets.Count];
        for (var setIndex = 0; setIndex < sets.Count; setIndex++)
        {
            var equipment = new List<SacredEquipment>(sets[setIndex].ItemIds.Count);
            foreach (var itemId in sets[setIndex].ItemIds)
            {
                if (TryGetEquipmentResource(itemId, out var entry))
                    equipment.Add(entry);
            }

            result[setIndex] = equipment;
        }

        return result;
    }

    public IReadOnlyList<SacredEquipment> ResolveItemSetEquipment(int setIndex)
    {
        if ((uint)setIndex >= (uint)ItemSets.Count)
            return [];

        return _itemSetEquipment[setIndex];
    }

    public bool CanEquipItemSet(int setIndex, SacredCharacterClass characterClass)
    {
        if ((uint)setIndex >= (uint)ItemSets.Count)
            return false;

        var equipment = ResolveItemSetEquipment(setIndex);
        return equipment.Count == ItemSets[setIndex].ItemIds.Count &&
               equipment.Count > 0 &&
               equipment.All(item => EquipmentSlotRules.CanEquip(characterClass, item));
    }

    private static float FindLargestAuthoredLightRadius(IEnumerable<ItemsPakEntry> items) =>
        items.Where(static item => item.ModelDesc.IsWorldLightMarker)
            .Select(static item => (float)item.ModelDesc.Radius)
            .DefaultIfEmpty()
            .Max();
}
