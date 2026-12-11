using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Weapon;
using Sacred.Core.Runtime;
using Sacred.Engine.Assets;
using Sacred.GameplayHost.Runtime;
using Sacred.GameplayHost.Scripting;
using Sacred.GameplayHost.World;
using Sacred.Inventory.Actors;
using Sacred.Inventory.Items;
using Sacred.Inventory.Stats;

namespace Sacred.Engine.Scene.InGame;

internal sealed class OfflineCreatureFightStats(AssetManager assets, uint difficulty)
{
    public SacredAttackValues? Hero(PlayerCombatContext context)
    {
        var actor = context.Actor;
        if (actor.Progression.Template is not { } template || assets.OfflineCombatResults?.Value is not { } results)
            return null;
        var level = actor.Progression.Level;
        var inputs = Seed(template, level);
        for (var index = 0; index < SacredActorValuesLayout.BaseAttributeCount; index++)
        {
            if (actor.Progression.NativeValues is not null)
                BinaryPrimitives.WriteUInt16LittleEndian(inputs.AsSpan(SacredActorValuesLayout.BaseAttributesOffset + index * 2),
                    actor.BaseStats[(SacredActorStat)index]);
            inputs[20 + index] = (byte)actor.Progression.GetAllocatedAttribute((SacredActorStat)index);
        }
        inputs.AsSpan(28, 16).Clear();
        var skillSlot = 0;
        foreach (var (skill, rank) in actor.InherentStats.Skills)
        {
            inputs[28 + skillSlot] = skill;
            inputs[36 + skillSlot++] = (byte)rank;
        }
        var left = actor.EquipmentSlots.FirstOrDefault(slot => slot.Type == EquipmentSlotType.LeftHand)?.Equipment;
        var right = actor.EquipmentSlots.FirstOrDefault(slot => slot.Type == EquipmentSlotType.RightHand)?.Equipment;
        return results.CalculateOrdinaryCombat(inputs, template, context.IsVampire ? Weapon(null, null) : Weapon(left, right),
            Records(actor.Inventory.EquippedItems), difficulty).Fight;
    }

    public (SacredAttackValues Fight, int Health, ushort Level, Vector4 Resistance, bool Special)? Creature(
        GameplayWorldObject creature, SacredCreatureTemplate template,
        WorldCreatureAutomaticLevelInputs? automaticLevel, Func<int>? levelRandom)
    {
        if (assets.OfflineCombatResults?.Value is not { } results) return null;
        var requested = creature.Placement.ScriptCreatureLevel;
        var assigned = creature.Placement.ScriptCreatureAssignedLevel;
        var special = requested == WorldCreatureScriptLevel.SpecialHealthRequestLevel;
        var selected = requested is not null || assigned is not null
            ? results.ResolveOfflineScriptLevel(template, creature.Reference, difficulty,
                special ? (ushort)1 : (requested ?? assigned)!.Value, requested is null, special)
            : automaticLevel is not null && levelRandom is not null
                ? results.ResolveOfflineAutomaticLevel(template, creature.Reference, difficulty, automaticLevel, levelRandom)
                : (WorldCreatureLevelSelection?)null;
        var level = selected?.Level ?? (ushort)1;
        var equipment = new List<SacredItemInstance>();
        SacredEquipment? left = null, right = null;
        foreach (var type in creature.Placement.ScriptEquipmentTypes ?? [])
        {
            if (!assets.Catalog.TryGetEquipmentDefinition(type, out var item)) continue;
            equipment.Add(SacredItemInstance.FromDefinition(item));
            if (item.EquipmentType == SacredEquipmentType.Shield || item.IsRangedAttackWeapon)
                left ??= item;
            else if (item.Item.ModelDesc.Category == SacredItemCategory.Weapon)
            {
                if (right is null) right = item;
                else left ??= item;
            }
        }
        var inputs = Seed(template, level);
        if (selected is { } selection)
        {
            inputs.AsSpan(36, 8).Clear();
            for (var slot = 0; slot < selection.ActiveSkillCount; slot++)
                if (inputs[28 + slot] != 0) inputs[36 + slot] = selection.SkillRank;
        }
        var (fight, health) = results.CalculateOrdinaryCombat(inputs, template, Weapon(left, right),
            Records(equipment), difficulty, special);
        return (fight, health, level, template.ResistanceForDifficulty(difficulty), special);
    }

    private static byte[] Seed(SacredCreatureTemplate template, ushort level)
    {
        var values = WorldCreatureComponentSeed.Create(template.ItemType, template);
        BinaryPrimitives.WriteUInt16LittleEndian(values.AsSpan(78), level);
        return values;
    }

    private List<(byte[] Values, SacredItemCategory Category, bool Merged)> Records(IEnumerable<SacredItemInstance> items)
    {
        var records = new List<(byte[], SacredItemCategory, bool)>();
        foreach (var item in items)
        {
            var category = item.Definition.Item.ModelDesc.Category;
            if (item.NativeValues is { } native)
            {
                records.Add((Bytes(native), category, false));
                for (var index = 0; index < Math.Min(item.SocketRecords.Count, 8); index++)
                    if (native.SlotTypes[index] is >= 1 and <= 4)
                        records.Add((Bytes(item.SocketRecords[index]), category, true));
            }
            else if (assets.OfflineEquipmentRecords?.Value is { } archive &&
                     archive.Equipment.ContainsKey(item.Definition.IdemId))
                records.Add((archive.GetInstance(item.Definition.IdemId), category, false));
        }
        return records;

        static byte[] Bytes(SacredEquipmentInstanceLayout layout)
        {
            var bytes = new byte[SacredEquipmentInstanceLayout.Size];
            MemoryMarshal.Write(bytes, in layout);
            return bytes;
        }
    }

    private static SacredCreatureSkillContext Weapon(SacredEquipment? left, SacredEquipment? right)
    {
        var stance = SacredAttackSpeedCalculator.WeaponStance(left, right);
        return new(Matches(21, 23, 24), Matches(0, 1, 2, 3, 4, 10), Matches(5, 6, 22), stance == 8,
            left?.IsRangedAttackWeapon == true || right?.IsRangedAttackWeapon == true, false, stance,
            left is not null, left?.EquipmentType == (SacredEquipmentType)10);

        bool Matches(params byte[] types) =>
            left is { } l && types.Contains((byte)l.EquipmentType) ||
            right is { } r && types.Contains((byte)r.EquipmentType);
    }
}
