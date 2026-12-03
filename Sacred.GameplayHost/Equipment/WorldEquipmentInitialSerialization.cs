using System.Buffers.Binary;
using Sacred.Core.Pak.Items;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Equipment;

/// <summary>Installed, unplaced item 0x16E stream. Native receive discards the
/// zero-handle bone cache under base flag 2. Weapons append their extension.</summary>
public static class WorldEquipmentInitialSerialization
{
    public static GoldItemState Write(WorldEquipmentInitialItem item, ItemsPakEntry descriptor)
    {
        var physical = item.Physical;
        if (descriptor.ItemIndex != physical.Base.ObjectType || item.ResourceCategory != descriptor.ModelDesc.Category ||
            !WorldEquipmentInitialFactory.Supports(descriptor.ModelDesc.Category) ||
            !item.InitialValuesPrepared || !physical.Item || !physical.Physical || physical.AttachmentParent <= 16 ||
            (physical.Base.Flags & (2 | GoldPhysicalStateLayout.ModelLoadedFlag | GoldPhysicalStateLayout.VectorCCFlag)) != 2)
            throw new NotSupportedException($"Initial equipment {descriptor.ItemIndex} ({descriptor.ModelDesc.Category}) requires prepared unloaded unplaced values and a registered NPC attachment.");
        var bytes = GoldPhysicalConstructionWriter.Write(physical.Base, physical.Direction).ToPayload();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(GoldPhysicalStateLayout.WordB0Offset), physical.PhysicalFlags);
        var extension = descriptor.ModelDesc.Category == SacredItemCategory.Weapon ? new byte[GoldItemStateLayout.WeaponExtensionSize] : [];
        if (extension.Length != 0) BinaryPrimitives.WriteUInt32LittleEndian(extension, GoldItemStateLayout.WeaponMarker);
        return GoldItemState.Create(GoldPhysicalState.FromPayload(bytes), [], item.Values, item.InventoryId, extension);
    }
}
