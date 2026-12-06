using System;
using System.Collections.Generic;
using System.Linq;
using Sacred.Core.Pax.Hero.Inventory;
using Sacred.Engine.Assets;
using Sacred.Inventory.Items;
using Sacred.Network.Gameplay;
using Sacred.UI.Inventory;

namespace Sacred.Engine.Multiplayer;

/// <summary>Binds the local saved backpack to the same replica items used for equipped gear.</summary>
internal sealed class NetworkBackpackUiBinding(AssetManager assets, EquipmentUiState state)
{
    private readonly Dictionary<uint, (uint Resource, GoldItemState Source, BackpackItem View)> _items = [];
    private SacredSavedInventory? _inventory;
    private IReadOnlyList<BackpackPlacement> _placements = [];
    private long _revision = -1;

    public void Update(GoldWorldReplica world)
    {
        if (_revision == world.Revision) return;
        _revision = world.Revision;
        var inventory = world.FindInventory(world.LocalPlayerSlot);
        var changed = false;
        if (!ReferenceEquals(_inventory, inventory))
        {
            var placements = inventory is null ? [] : BackpackContents.ReadPlacements(inventory);
            changed = _inventory?.Width != inventory?.Width || _inventory?.Height != inventory?.Height ||
                !_placements.SequenceEqual(placements);
            _inventory = inventory;
            _placements = placements;
            if (changed)
            {
                var references = placements.Select(placement => placement.ObjectReference).ToHashSet();
                foreach (var reference in _items.Keys.Where(reference => !references.Contains(reference)).ToArray())
                    _items.Remove(reference);
            }
        }
        foreach (var placement in _placements)
        {
            var reference = placement.ObjectReference;
            if (!world.Objects.TryGetValue(reference, out var item) || item.Item is not { } source ||
                item.BaseState.Owner != world.LocalPlayerSlot || (item.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0)
            {
                changed |= _items.Remove(reference);
                continue;
            }
            var resource = item.BaseState.ObjectType;
            if (_items.TryGetValue(reference, out var previous) && previous.Resource == resource &&
                (ReferenceEquals(previous.Source, source) ||
                    (previous.Source.ItemData.SequenceEqual(source.ItemData) && previous.Source.Records.SequenceEqual(source.Records))))
            {
                if (previous.View.Placement != placement)
                {
                    _items[reference] = (resource, source, previous.View with { Placement = placement });
                    changed = true;
                }
                else if (!ReferenceEquals(previous.Source, source))
                    _items[reference] = (resource, source, previous.View);
                continue;
            }
            if (!assets.Catalog.TryGetEquipmentDefinition(resource, out var definition))
            {
                changed |= _items.Remove(reference);
                continue;
            }
            var instance = SacredItemInstance.FromNativeObjectRecords(definition, resource, source.ItemData, source.Records);
            _items[reference] = (resource, source, new(placement, instance));
            changed = true;
        }
        if (!changed) return;
        var grid = inventory is { Width: > 0, Height: > 0 } && (uint)inventory.Width * inventory.Height <= SacredSavedInventoryLayout.CellCount
            ? new BackpackContents(inventory.Width, inventory.Height, _placements.Where(placement => _items.ContainsKey(placement.ObjectReference))
                .Select(placement => _items[placement.ObjectReference].View).ToArray())
            : BackpackContents.Empty;
        if (state.Backpack.Items.Count != grid.Items.Count || state.Backpack == BackpackContents.Empty)
            EngineLog.WriteLine($"Network backpack bound: {grid.Width}x{grid.Height}, {grid.Items.Count}/{_placements.Count} items in saved cells.");
        state.SetBackpack(grid);
    }
}
