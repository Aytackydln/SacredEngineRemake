using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sacred.Assets.Executable;
using Sacred.Assets.Paks.Models;
using Sacred.Core.Pak.Items;
using Sacred.GameplayHost.Runtime;
using Sacred.GameplayHost.Scripting;
using Sacred.Inventory.Actors;

namespace Sacred.Engine.Assets;

public sealed partial class AssetManager
{
    internal Lazy<SacredEquipmentSlotDefinitions?>? AuthoredNpcEquipmentSlots { get; init; }

    internal async Task<WorldModelAsset?> LoadAuthoredNpcModelAsync(ItemsPakEntry item, IReadOnlyList<uint> equipment)
    {
        var attachments = ResolveAuthoredNpcAttachments(equipment);
        var model = await _modelsPak.LoadCharacterBaseModelAsync(item.ModelName,
            CreateModelAttachmentReferences(attachments)).ConfigureAwait(false);
        if (model.Mesh is null) return null;

        var equipmentModels = await Task.WhenAll(attachments.Select(attachment =>
            _models.LoadAttachmentAsync(attachment.Item.ModelName, default))).ConfigureAwait(false);
        var idle = await _modelsPak.LoadCharacterAnimationAsync(item.ModelName, CharacterMotionKind.Idle,
                CharacterMotionWeaponStyle.BareHanded).ConfigureAwait(false)
            ?? await _modelsPak.LoadDefaultCharacterAnimationAsync(item.ModelName).ConfigureAwait(false);
        if (attachments.Count != 0)
            EngineLog.WriteLine($"Authored NPC appearance: {item.ItemIndex}, {attachments.Count} equipment models.");
        return new(item, model, CreatePlayerCharacterTextureAliases(model, item, attachments, equipmentModels), null, null)
        {
            InitialPose = idle
        };
    }

    private List<PlayerCharacterAttachmentItem> ResolveAuthoredNpcAttachments(IReadOnlyList<uint> equipment)
    {
        var attachments = new List<PlayerCharacterAttachmentItem>();
        if (equipment.Count == 0 || AuthoredNpcEquipmentSlots?.Value is not { } slots) return attachments;
        // Local occupancy scratch for the native NPC slot rule. No object references are allocated.
        Span<uint> occupied = stackalloc uint[(int)SacredCreatureEquipmentSlot.Unavailable];
        occupied.Clear();
        foreach (var type in equipment)
        {
            if (!Catalog.TryGetEquipmentDefinition(type, out var definition) || definition.IsAppearanceFallback) continue;
            var selected = WorldCreatureEquipmentSelection.FindInstallationSlot(definition.Item.ModelDesc.Category,
                definition.UsageIdentifier, slots.ForcesLeftHand(type), 1, 17, occupied);
            if (selected == SacredCreatureEquipmentSlot.Unavailable) continue;
            occupied[(int)selected] = 1;
            if (string.IsNullOrWhiteSpace(definition.Item.ModelName) || !HasWorldModel(definition.Item)) continue;
            var slot = selected switch
            {
                SacredCreatureEquipmentSlot.LeftHand => EquipmentSlotType.LeftHand,
                SacredCreatureEquipmentSlot.RightHand => EquipmentSlotType.RightHand,
                SacredCreatureEquipmentSlot.Head => EquipmentSlotType.Head,
                SacredCreatureEquipmentSlot.Body => EquipmentSlotType.Body,
                SacredCreatureEquipmentSlot.Shoulder => EquipmentSlotType.Shoulder,
                SacredCreatureEquipmentSlot.Arms => EquipmentSlotType.Arms,
                SacredCreatureEquipmentSlot.Gloves => EquipmentSlotType.Hands,
                SacredCreatureEquipmentSlot.Feet => EquipmentSlotType.Feet,
                SacredCreatureEquipmentSlot.Legs => EquipmentSlotType.Legs,
                SacredCreatureEquipmentSlot.Belt => EquipmentSlotType.Belt,
                SacredCreatureEquipmentSlot.Wings => EquipmentSlotType.Wings,
                SacredCreatureEquipmentSlot.Cannon => EquipmentSlotType.Cannon,
                _ => (EquipmentSlotType?)null
            };
            if (slot is { } visualSlot) attachments.Add(new(visualSlot, definition));
        }
        return attachments;
    }
}
