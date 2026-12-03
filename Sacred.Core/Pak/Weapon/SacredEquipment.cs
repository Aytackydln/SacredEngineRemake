using System.Collections.Frozen;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Sacred.Core.Binary;
using Sacred.Core.Pak.Items;

namespace Sacred.Core.Pak.Weapon;

/// <summary>Fixed-size equipment record stored after the Weapon.pak header.</summary>
[StructLayout(LayoutKind.Explicit, Pack = 1, Size = Size)]
public readonly struct SacredEquipmentLayout
{
    public const int Size = 258;
    public const int NameOffset = 40;
    public const int NameLength = 64;

    /// <summary>Uniform inventory-preview scale; Demo <c>TypeManager::getInventoryWorldMatrix</c> passes this to its scale-matrix helper.</summary>
    [FieldOffset(0)]
    public readonly float PreviewScale;

    /// <summary>Item-preview rotation around the X axis, in radians. Demo composes the preview as scale * Rx * Ry * Rz.</summary>
    [FieldOffset(4)]
    public readonly float PreviewRotationX;

    /// <summary>Item-preview rotation around the Y axis, in radians.</summary>
    [FieldOffset(8)]
    public readonly float PreviewRotationY;

    /// <summary>Item-preview rotation around Z in native radians; negate for System.Numerics.CreateRotationZ.</summary>
    [FieldOffset(12)]
    public readonly float PreviewRotationZ;

    /// <summary>Native preview translation X, added to matrix +0x30 by Demo <c>TypeManager::getInventoryWorldMatrix</c>.</summary>
    [FieldOffset(16)]
    public readonly float PreviewOffsetX;

    /// <summary>sWeaponInfoShared::ty; ignored as a float by the inventory world-matrix function.
    /// Its first two bytes are read as signed taskbar placement offsets.</summary>
    [FieldOffset(20)] public readonly float PreviewOffsetY;

    /// <summary>Signed hand-slot X correction. Demo getTaskbarOffset (0x41F550) and
    /// pureHD (0x4344C5) compute sx * 16 - this byte + 2.</summary>
    [FieldOffset(20)] public readonly sbyte TaskbarOffsetX;

    /// <summary>Signed hand-slot Y correction. Native getTaskbarOffset computes sy * 16 - this byte + 5.</summary>
    [FieldOffset(21)] public readonly sbyte TaskbarOffsetY;

    /// <summary>Native preview translation Z, added to matrix +0x38 by Demo <c>TypeManager::getInventoryWorldMatrix</c>.</summary>
    [FieldOffset(24)]
    public readonly float PreviewOffsetZ;

    /// <summary>Inventory-grid width in cells.</summary>
    [FieldOffset(28)]
    public readonly byte Width;

    /// <summary>Inventory-grid height in cells.</summary>
    [FieldOffset(29)]
    public readonly byte Height;

    /// <summary>Weapon/animation usage code. Gold's hand-slot predicates use 7/13 for bows
    /// and 12/14 for crossbows/muskets (left hand); other weapon usages use the right hand.
    /// Native item descriptions also use this shared byte for Weapon Skill and two-handed text.
    /// Gold 0x427ED0 and 0x54A2A0 use these four codes with category 5 to select ranged attacks.
    /// CreateNPC 0x484C43 first checks actor motion 0x8B for usage 12/14;
    /// 0x484C9C then checks motion 0x72 for all usages 7/12/13/14 before
    /// replacing authored equipment through its actor-resource selector.</summary>
    [FieldOffset(30)]
    public readonly byte UsageIdentifier;

    /// <summary>Native sWeaponInfoShared event-set selectors; names preserved from the demo.</summary>
    [FieldOffset(31)] public readonly byte HitSet;
    [FieldOffset(32)] public readonly byte ParrySet;
    [FieldOffset(33)] public readonly byte MissSet;
    [FieldOffset(34)] public readonly byte LolSet;
    /// <summary>Gold pricing 0x5D4830: zero permits repeated bonus normalization
    /// when generation flags 0x30000000 are present and SpawnLevel is not initialized.
    /// Creature selector-one loot also collects equipped value resources only
    /// when their shared SetType is nonzero (0x55B02D).</summary>
    [FieldOffset(35)] public readonly byte SetType;

    /// <summary>Optional base visual item. Native predicates test this ID after the item's own ID;
    /// 0x425A35 also copies its Items.pak descriptor. Zero means no inherited visual.</summary>
    [FieldOffset(36)]
    public readonly uint BaseItemId;

    /// <summary>Null-terminated equipment name encoded as ISO-8859-1.</summary>
    [FieldOffset(NameOffset)]
    [BinaryString("Name", NameLength, "ISO-8859-1")]
    private readonly byte _name;

    /// <summary>sWeaponInfoShared::slotDefault[6], immediately after Name[64].
    /// These are six 32-bit eItemType IDs, not part of the name string.</summary>
    [FieldOffset(0x68)] public readonly SacredEquipmentDefaultSlots DefaultSlotItems;

    /// <summary>Items.pak identifier for the equipment's visual definition.</summary>
    [FieldOffset(128)]
    public readonly uint ItemId;
    /// <summary>Complete original shared sWeaponInfo block, also returned by
    /// Gold 0x4340B0 using the descriptor's WeaponEntry rather than its type ID.</summary>
    [FieldOffset(128)] public readonly SacredEquipmentInstanceLayout InstanceValues;

    /// <summary>Native <c>sWeaponInfo::Flag</c> word, retaining every authored flag bit.
    /// Unique resource selection 0x53447A requires bits 16..19 all set,
    /// SetType zero, and shared MinimumLevel no higher than the hero's level.</summary>
    [FieldOffset(132)]
    public readonly uint RawFlags;

    /// <summary>Stored character availability bits. Bit 5 denotes day Vampiress and bit 6
    /// denotes night Vampiress on authored fallback items. Underworld class selectors live
    /// in bits 22/23 of RawFlags. Classification exposes the effective eligibility mask.</summary>
    [FieldOffset(132)]
    public readonly SacredCharacterClassMask CharacterClassMask;

    /// <summary>Stored weapon subtype in sWeaponInfo::Flag. Valid as a weapon subtype only
    /// for Items.pak family Weapon; armor and shield roles come from the Items.pak family.
    /// Gold passive weapon predicates 0x54A570/0x54A3B0/0x54A480 read this original
    /// shared byte, independently of the generated subtype in the item's own values.</summary>
    [FieldOffset(133)]
    public readonly SacredEquipmentType EquipmentType;

    /// <summary>Packed rarity-tier and class-specific flags.</summary>
    [FieldOffset(134)]
    public readonly byte RarityAndClassFlags;

    /// <summary>Compatibility view of the generation/difficulty/init flag byte;
    /// bits 5/6 remain unresolved outside this construction path.</summary>
    [FieldOffset(135)] public readonly byte UnknownFlagHighByte;
    /// <summary>Gold 0x5D56A0: low nibble is generation difficulty + 1;
    /// bit 4 marks generation and bit 7 is pricing's initialized-level latch.</summary>
    [FieldOffset(135)] public readonly byte GenerationFlags;
    [FieldOffset(136)] public readonly uint Price;
    /// <summary>Native SlotType[8] bytes.</summary>
    [FieldOffset(140)] public readonly SacredEquipmentSlotTypes SlotTypes;
    [FieldOffset(148)] public readonly byte MinimumLevel;
    [FieldOffset(149)] public readonly byte MinimumStrength;
    [FieldOffset(150)] public readonly byte MinimumDexterity;
    [FieldOffset(151)] public readonly byte MinimumCharisma;
    /// <summary>Native MinWiederstand; description uses the Endurance label (resource 1091).
    /// Original spelling retained in the symbol catalogue.</summary>
    [FieldOffset(152)] public readonly byte MinimumResistance;
    [FieldOffset(153)] public readonly byte SpawnLevel;
    [FieldOffset(154)] public readonly byte MinimumSkill;
    [FieldOffset(155)] public readonly byte MinimumSkillLevel;

    /// <summary>Min & max damage values for each damage type.</summary>
    [FieldOffset(156)]
    public readonly SacredEquipmentDamage EquipmentDamage;

    /// <summary>Native AW, PW, BW values; signed 16-bit fields in sWeaponInfo.</summary>
    [FieldOffset(172)] public readonly short AttackValue;
    [FieldOffset(174)] public readonly short ParryValue;
    [FieldOffset(176)] public readonly short BW;
    [FieldOffset(178)] public readonly short PhysicalResistance;
    [FieldOffset(180)] public readonly short FireResistance;
    [FieldOffset(182)] public readonly short MagicResistance;
    [FieldOffset(184)] public readonly short PoisonResistance;
    /// <summary>Native BonusT[8]: low byte is the opponent selector (0x80 ranged fighters,
    /// 0x81 mounted opponents; 13 suppresses the target prefix); bits 8–11 restrict the hero class;
    /// 0x8000 selects resistance, 0x4000 weapon damage, 0x2000 spell damage for damage bonuses.</summary>
    [FieldOffset(186)] public readonly SacredEquipmentBonusTypes BonusTypes;
    /// <summary>Native BonusG[8]: low word is the bonus/skill/combat-art code;
    /// bits 16–23 select an attribute qualifier (1 strength, 2 dexterity, 3 endurance,
    /// 4 physical regeneration, 5 mental regeneration, 6 charisma in Gold).</summary>
    [FieldOffset(202)] public readonly SacredEquipmentBonusGroups BonusGroups;
    /// <summary>Native BonusP[8]: signed base bonus magnitudes; units depend on the bonus code.</summary>
    [FieldOffset(234)] public readonly SacredEquipmentBonusValues BonusValues;
    /// <summary>Native minOld[7], legacy requirement bytes; not current minimum requirements.</summary>
    [FieldOffset(250)] public readonly SacredEquipmentLegacyRequirements LegacyRequirements;
    [FieldOffset(257)] public readonly byte BlacksmithLevel;
}

// each entry is 258 bytes, with some fields at fixed offsets
// debug view with ItemId, Name, Width, Height, TypeIdentifier
[DebuggerDisplay("{IdemId}: {Name}, Class = {EffectiveCharacterClassMask}, Type = {EquipmentType}, RarityTier = {RarityTier}")]
public readonly record struct SacredEquipment(
    ItemsPakEntry Item, // legacy upper half of PreviewScale
    Vector3 PreviewRotation, // radians at offsets 4, 8, and 12
    byte Width, // offset 28
    byte Height, // offset 29
    byte UsageIdentifier, // legacy high byte of BaseItemId
    string Name, // null-terminated 64-byte field at offset 40
    uint IdemId, // 4 bytes at offset 128
    SacredEquipmentClassification Classification,
    SacredEquipmentDamage Damage
)
{
    public float PreviewScale { get; init; }
    public Vector3 PreviewOffset { get; init; }
    public sbyte TaskbarOffsetX { get; init; }
    public sbyte TaskbarOffsetY { get; init; }
    public uint BaseItemId { get; init; }
    public uint Price { get; init; }
    public byte SpawnLevel { get; init; }
    public byte SetType { get; init; }
    public byte BlacksmithLevel { get; init; }
    public SacredEquipmentRequirements Requirements { get; init; }
    public SacredEquipmentBaseStats BaseStats { get; init; }
    public SacredEquipmentSlotTypes SlotTypes { get; init; }
    public SacredEquipmentDefaultSlots DefaultSlotItems { get; init; }
    public SacredEquipmentBonusTypes BonusTypes { get; init; }
    public SacredEquipmentBonusGroups BonusGroups { get; init; }
    public SacredEquipmentBonusValues BonusValues { get; init; }

    // iso 8859-1 encoding for german text
    private static readonly Encoding SacredEncoding = Encoding.GetEncoding("iso-8859-1");

    public SacredCharacterClassMask EffectiveCharacterClassMask => Classification.EffectiveCharacterClassMask;
    public SacredEquipmentType EquipmentType => Classification.ResolveEquipmentType(Item.ModelDesc.Category);
    public SacredEquipmentRarityTier RarityTier => Classification.RarityTier;
    /// <summary>Authored fallback definition. Ordinary items may inherit the same visual
    /// descriptor through BaseItemId; that does not make them actor defaults.</summary>
    public bool IsAppearanceFallback => BaseItemId == 0 && Item.ModelDesc.IsEquipmentFallback;
    public SacredEquipmentHandedness InferredHandedness => Classification.InferHandedness(UsageIdentifier, Height);
    public bool IsRangedAttackWeapon => Item.ModelDesc.Category == SacredItemCategory.Weapon &&
        UsageIdentifier is 7 or 12 or 13 or 14;

    public bool? InferredTwoHanded => InferredHandedness switch
    {
        SacredEquipmentHandedness.TwoHanded => true,
        SacredEquipmentHandedness.OneHanded or SacredEquipmentHandedness.NotApplicable => false,
        _ => null
    };

    public static SacredEquipment FromBytes(
        BinaryReader br,
        FrozenDictionary<ushort, ItemsPakEntry> items
    )
    {
        Span<byte> bytes = stackalloc byte[SacredEquipmentLayout.Size];
        br.BaseStream.ReadExactly(bytes);

        var layout = MemoryMarshal.Cast<byte, SacredEquipmentLayout>(bytes)[0];
        var name = ReadName(bytes);

        var itemId = layout.ItemId;
        var item = items[checked((ushort)itemId)];
        var classification = SacredEquipmentClassification.FromBytes(
            characterClassMaskCode: (byte)layout.CharacterClassMask,
            equipmentTypeCode: (byte)layout.EquipmentType,
            rarityAndClassFlags: layout.RarityAndClassFlags
        );

        return new SacredEquipment(Item: item,
            PreviewRotation: new Vector3(
                layout.PreviewRotationX,
                layout.PreviewRotationY,
                layout.PreviewRotationZ
            ),
            Width: layout.Width,
            Height: layout.Height,
            UsageIdentifier: layout.UsageIdentifier,
            Name: name,
            IdemId: itemId,
            Classification: classification,
            Damage: layout.EquipmentDamage
        )
        {
            PreviewScale = layout.PreviewScale,
            TaskbarOffsetX = layout.TaskbarOffsetX,
            TaskbarOffsetY = layout.TaskbarOffsetY,
            PreviewOffset = new Vector3(
                layout.PreviewOffsetX,
                layout.PreviewOffsetY,
                layout.PreviewOffsetZ),
            BaseItemId = layout.BaseItemId,
            Price = layout.Price,
            SpawnLevel = layout.SpawnLevel,
            SetType = layout.SetType,
            BlacksmithLevel = layout.BlacksmithLevel,
            Requirements = new(layout.MinimumLevel, layout.MinimumStrength, layout.MinimumDexterity,
                layout.MinimumCharisma, layout.MinimumResistance, layout.MinimumSkill,
                layout.MinimumSkillLevel),
            BaseStats = new(layout.AttackValue, layout.ParryValue, layout.BW, layout.PhysicalResistance,
                layout.FireResistance, layout.MagicResistance, layout.PoisonResistance),
            SlotTypes = layout.SlotTypes,
            DefaultSlotItems = layout.DefaultSlotItems,
            BonusTypes = layout.BonusTypes,
            BonusGroups = layout.BonusGroups,
            BonusValues = layout.BonusValues
        };
    }

    private static string ReadName(ReadOnlySpan<byte> bytes)
    {
        var nameBytes = bytes.Slice(SacredEquipmentLayout.NameOffset, SacredEquipmentLayout.NameLength);
        var nullIndex = nameBytes.IndexOf((byte)0);
        return SacredEncoding.GetString(nullIndex < 0 ? nameBytes : nameBytes[..nullIndex]);
    }
}
