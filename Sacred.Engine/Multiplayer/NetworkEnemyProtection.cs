using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;
using Sacred.Engine.Assets;
using Sacred.GameplayHost.Runtime;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkEnemyProtection
{
    private GoldReplicatedObject? _actor;
    private long _revision;
    private Vector4 _compactProtection;

    public Vector4 Resolve(AssetManager assets, GoldWorldReplica world, GoldReplicatedObject actor,
        GoldCreatureValuesState values, SacredCreatureTemplate? template)
    {
        if (values.IsFull)
            return SacredCreatureProtection.Effective(MemoryMarshal.Read<SacredActorValuesLayout>(values.FullBlock08));

        if (!ReferenceEquals(_actor, actor) || _revision != world.Revision)
        {
            _compactProtection = template is null ? Vector4.Zero : Calculate(assets, world, actor, values, template);
            _actor = actor;
            _revision = world.Revision;
        }
        return _compactProtection;
    }

    private static Vector4 Calculate(AssetManager assets, GoldWorldReplica world, GoldReplicatedObject actor,
        GoldCreatureValuesState values, SacredCreatureTemplate template)
    {
        // The shared calculator covers ordinary on-foot results. Mounted and
        // modified compact states need their own result inputs.
        return values.Count22 == 0 && values.Count38 == 0
            ? CalculateCompactFight(assets, world, actor, values, template)?.Protection ?? Vector4.Zero
            : Vector4.Zero;
    }

    internal static SacredAttackValues? CalculateCompactFight(AssetManager assets, GoldWorldReplica world, GoldReplicatedObject actor,
        GoldCreatureValuesState values, SacredCreatureTemplate template)
    {
        var localHero = actor.BaseState.ObjectReference == world.LocalPlayerSlot;
        // The local compact block also carries acquired arts and combos. Their
        // timers and ability sequences are separate from ordinary attack inputs.
        if (actor.Creature is not { } creature || (actor.BaseState.Flags & 2) != 0 ||
            values.Level == 0 || !localHero && (values.Count22 != 0 || values.Count38 != 0) ||
            assets.OfflineCombatResults?.Value is not { } results)
            return null;

        var records = new List<(byte[] Values, SacredItemCategory Category, bool Merged)>();
        var seen = new HashSet<uint>();
        SacredCreatureHandEquipment? left = null, right = null;
        var references = creature.EquipmentReferences;
        for (var index = 0; index < references.Length; index++)
        {
            var reference = references[index];
            if (reference == 0) continue;
            if (!world.Objects.TryGetValue(reference, out var item) || item.Item is not { } state ||
                (item.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0 ||
                assets.Catalog.GetItem(item.BaseState.ObjectType) is not { } itemDefinition)
                return null;

            var category = itemDefinition.ModelDesc.Category;
            if (seen.Add(reference))
            {
                records.Add((state.ItemData.ToArray(), category, false));
                for (var socket = 0; socket < Math.Min((int)state.Count, 8); socket++)
                    if (state.Instance.SlotTypes[socket] is >= 1 and <= 4)
                        records.Add((state.GetRecord(socket).ToArray(), category, true));
            }

            if (category is not (SacredItemCategory.Weapon or SacredItemCategory.Shield) ||
                !NetworkActorAppearance.IsHandIndex(index)) continue;
            if (!assets.Catalog.TryGetEquipmentDefinition(item.BaseState.ObjectType, out var equipment) ||
                equipment.IsAppearanceFallback) return null;
            var hand = new SacredCreatureHandEquipment(category, equipment.UsageIdentifier,
                (byte)equipment.EquipmentType, state.Instance.EquipmentTypeCode);
            if (index == GoldCreatureStateLayout.LeftHandEquipmentIndex) left = hand;
            else right = hand;
        }
        if (references[GoldCreatureStateLayout.LeftHandEquipmentIndex] == references[GoldCreatureStateLayout.RightHandEquipmentIndex])
            left = null;

        var inputs = WorldCreatureComponentSeed.Create(template.ItemType, template);
        if (localHero && world.LocalCharacterValues is { } saved)
        {
            const int start = SacredActorValuesLayout.BaseAttributesOffset;
            const int bytes = SacredActorValuesLayout.BaseAttributeCount * sizeof(ushort);
            saved.Block08.Slice(start, bytes).CopyTo(inputs.AsSpan(start, bytes));
        }
        values.Block1C.CopyTo(inputs.AsSpan(20, 8));
        values.Block24.CopyTo(inputs.AsSpan(28, 8));
        values.Block2C.CopyTo(inputs.AsSpan(36, 8));
        BinaryPrimitives.WriteUInt16LittleEndian(inputs.AsSpan(78), values.Level);
        var hands = SacredCreatureHandSkills.Resolve(left, right);
        return results.CalculateOrdinaryCombat(inputs, template, hands, records, world.Session.Difficulty).Fight;
    }
}
