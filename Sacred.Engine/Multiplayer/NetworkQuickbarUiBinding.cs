using System.Collections.Generic;
using System.Linq;
using Sacred.Assets.Executable;
using Sacred.Core.Pax.Hero.Inventory;
using Sacred.Core.Pak.Weapon;
using Sacred.Engine.Assets;
using Sacred.Inventory.Actors;
using Sacred.Network.Gameplay;
using Sacred.UI.Hud;

namespace Sacred.Engine.Multiplayer;

/// <summary>Resolves saved hand pairs through received objects, including late item arrivals.</summary>
internal sealed class NetworkQuickbarUiBinding(AssetManager assets, BottomHudState hud)
{
    private long _revision = -1;
    private SacredGameActor? _actor;
    private SacredSavedInventory? _inventoryAtSelection;
    private readonly Dictionary<int, (uint Offhand, uint MainHand)> _storedHands = new();
    private int? _selectedWeapon;
    private int? _savedCombatSlot;

    public (uint Offhand, uint MainHand)? StoredHands(GoldWorldReplica world, int slot) =>
        ReferenceEquals(_inventoryAtSelection, world.FindInventory(world.LocalPlayerSlot)) &&
        _storedHands.TryGetValue(slot, out var hands) ? hands : null;

    public void SelectWeapon(GoldWorldReplica world, int slot, int previousSlot, (uint Offhand, uint MainHand) previousHands)
    {
        var inventory = world.FindInventory(world.LocalPlayerSlot);
        if (!ReferenceEquals(inventory, _inventoryAtSelection)) _storedHands.Clear();
        _inventoryAtSelection = inventory;
        _storedHands[previousSlot] = previousHands;
        _selectedWeapon = slot;
        _revision = -1;
    }

    public void Update(GoldWorldReplica world, SacredGameActor actor)
    {
        if (_revision == world.Revision && ReferenceEquals(_actor, actor)) return;
        var inventory = world.FindInventory(world.LocalPlayerSlot);
        if (!ReferenceEquals(inventory, _inventoryAtSelection))
        {
            _storedHands.Clear();
            _selectedWeapon = null;
            _inventoryAtSelection = inventory;
        }
        hud.SelectedWeaponSlot = _selectedWeapon ?? inventory?.SelectedWeaponSlot ?? 0;
        var savedCombatSlot = inventory?.SelectedCombatArtSlot ?? 0;
        if (_savedCombatSlot != savedCombatSlot)
        {
            _savedCombatSlot = savedCombatSlot;
            hud.SelectedCombatArtSlot = savedCombatSlot;
        }
        var sets = new HudWeaponSet[SacredQuickSlotDefinitions.MaximumSlots];
        for (var index = 0; index < sets.Length; index++)
        {
            var hands = StoredHands(world, index);
            // The original taskbar synchronizes its selected pair from the creature's actual equipment.
            sets[index] = index == hud.SelectedWeaponSlot
                ? new(actor.EquipmentSlots.FirstOrDefault(s => s.Type == EquipmentSlotType.RightHand)?.Equipment,
                    actor.EquipmentSlots.FirstOrDefault(s => s.Type == EquipmentSlotType.LeftHand)?.Equipment)
                : new(Resolve(hands?.MainHand ?? inventory?.GetWeaponSetReference(index, true) ?? 0),
                    Resolve(hands?.Offhand ?? inventory?.GetWeaponSetReference(index, false) ?? 0));
        }
        hud.WeaponSets = sets;
        _actor = actor;
        _revision = world.Revision;

        SacredEquipment? Resolve(uint reference) => world.Objects.TryGetValue(reference, out var item) &&
            item.Item is not null && (item.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 &&
            assets.Catalog.TryGetEquipmentDefinition(item.BaseState.ObjectType, out var equipment) && !equipment.IsAppearanceFallback
                ? equipment : null;
    }
}
