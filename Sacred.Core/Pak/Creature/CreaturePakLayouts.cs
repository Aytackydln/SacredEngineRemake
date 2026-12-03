using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Sacred.Core.Binary;

namespace Sacred.Core.Pak.Creature;

[InlineArray(8)] public struct CreatureBaseBytes { private byte _first; }
[InlineArray(2)] public struct CreatureStartingSkills { private byte _first; }
[InlineArray(14)] public struct CreatureDemoSkills { private byte _first; }
[InlineArray(16)] public struct CreatureGoldSkills { private byte _first; }
[InlineArray(6)] public struct CreatureBonusCodes { private ushort _first; }
[InlineArray(6)] public struct CreatureBonusBytes { private byte _first; }
[InlineArray(5)] public struct CreatureResistanceFactors { private byte _first; }

/// <summary>CIF header shared by the 2004 Demo and Gold Creature.pak.</summary>
[StructLayout(LayoutKind.Explicit, Pack = 1, Size = Size)]
public readonly struct CreaturePakHeaderLayout
{
    public const int Size = 256;
    [FieldOffset(0)] public readonly uint Signature;
    [FieldOffset(4)] public readonly uint Count;
    [FieldOffset(8), BinaryUnknown] public readonly uint Revision;
}

/// <summary>2004 sHeroEntry, read as 0x40 bytes by Demo 0x4213E0.</summary>
[StructLayout(LayoutKind.Explicit, Pack = 1, Size = Size)]
public readonly struct CreatureDemoRecordLayout
{
    public const int Size = 64;
    [FieldOffset(0)] public readonly uint ItemType;
    [FieldOffset(4)] public readonly SacredCreatureClass Class;
    [FieldOffset(5)] public readonly byte HorseClass;
    [FieldOffset(6)] public readonly ushort Flags;
    [FieldOffset(8)] public readonly ushort ExperienceMinimum;
    /// <summary>Also rescales the creature drop caller's rarity argument in
    /// Gold 0x559FB7: sqrt(value * Balance +0x1318) / that balance value.</summary>
    [FieldOffset(10)] public readonly ushort ExperienceMaximum;
    /// <summary>ST, GS, RP, WI, CH, RM, reserved, remaining attribute points.
    /// Native initialization reorders these into ST, WI, GS, RP, RM, CH.</summary>
    [FieldOffset(12)] public readonly CreatureBaseBytes Base;
    [FieldOffset(12)] public readonly byte Strength;
    [FieldOffset(13)] public readonly byte Dexterity;
    [FieldOffset(14)] public readonly byte PhysicalRegeneration;
    [FieldOffset(15)] public readonly byte Endurance;
    [FieldOffset(16)] public readonly byte Charisma;
    [FieldOffset(17)] public readonly byte MentalRegeneration;
    [FieldOffset(18), BinaryUnknown] public readonly byte ReservedBase;
    [FieldOffset(19)] public readonly byte RemainingAttributePoints;
    [FieldOffset(20)] public readonly CreatureStartingSkills StartingSkills;
    [FieldOffset(22)] public readonly CreatureDemoSkills AvailableSkills;
    [FieldOffset(36)] public readonly ushort WalkSpeed;
    [FieldOffset(38)] public readonly ushort RunSpeed;
    /// <summary>Six native innate BonusAuf selectors, not Weapon.pak bonus codes.</summary>
    [FieldOffset(40)] public readonly CreatureBonusCodes BonusCodes;
    [FieldOffset(52)] public readonly CreatureBonusBytes BonusPercent;
    [FieldOffset(58)] public readonly CreatureBonusBytes BonusClasses;
}

/// <summary>Gold sHeroEntry, read as 0x56 bytes by 0x4371C0.
/// SKILLSX grows to 16 entries; native RF/RM/RG parsing supplies resistance curves.</summary>
[StructLayout(LayoutKind.Explicit, Pack = 1, Size = Size)]
public readonly struct CreatureGoldRecordLayout
{
    public const int Size = 86;
    /// <summary>Gold 0x5409A6 skips the ordinary corpse path for this template flag.</summary>
    public const ushort ImmediateDeathEffectFlag = 0x20;
    [FieldOffset(0)] public readonly uint ItemType;
    [FieldOffset(4)] public readonly SacredCreatureClass Class;
    [FieldOffset(5)] public readonly byte HorseClass;
    /// <summary>Gold 0x52E23B tests bit 0x20 and sets creature behavior +0x1F4 bit 0x01000000.
    /// Character seed 0x586C00 and CalcResults 0x579811 test bit 0x40 and set behavior bit 0x08000000.
    /// SetLevel 0x5654A8 / 0x5654D4 tests bit 1 through 0x426CB0: with actor
    /// behavior 0x80000 or +0x2B8 mask 0x40, this bit exempts the actor from
    /// the corresponding sector cap. Ordinary actors still use their cap.
    /// Gold path speed 0x4F7692 tests bit 1: with actor behavior 0x00200000, force run action/base speed 200.
    /// Other bits and these behaviors' gameplay meanings remain unresolved.</summary>
    [FieldOffset(6)] public readonly ushort Flags;
    [FieldOffset(8)] public readonly ushort ExperienceMinimum;
    /// <summary>Also rescales the creature drop caller's rarity argument in
    /// Gold 0x559FB7; zero bypasses that adjustment.</summary>
    [FieldOffset(10)] public readonly ushort ExperienceMaximum;
    [FieldOffset(12)] public readonly CreatureBaseBytes Base;
    [FieldOffset(12)] public readonly byte Strength;
    [FieldOffset(13)] public readonly byte Dexterity;
    [FieldOffset(14)] public readonly byte PhysicalRegeneration;
    [FieldOffset(15)] public readonly byte Endurance;
    [FieldOffset(16)] public readonly byte Charisma;
    [FieldOffset(17)] public readonly byte MentalRegeneration;
    [FieldOffset(18), BinaryUnknown] public readonly byte ReservedBase;
    [FieldOffset(19)] public readonly byte RemainingAttributePoints;
    [FieldOffset(20)] public readonly CreatureStartingSkills StartingSkills;
    [FieldOffset(22)] public readonly CreatureGoldSkills AvailableSkills;
    [FieldOffset(38)] public readonly ushort WalkSpeed;
    [FieldOffset(40)] public readonly ushort RunSpeed;
    /// <summary>Six BonusAuf words. Low byte: 0 constant, 1..7 attribute/level
    /// percent, 8..14 melee multiplier, 15 ranged all-damage percent,
    /// 16..22 ranged attribute/level multiplier, 23..28 attribute powers,
    /// 29..32 minimum-damage powers, 33..36 protection powers. Attribute
    /// selectors are ST, WI, RP, RM, GS, CH, level. High byte chooses destination;
    /// see SacredCreatureInnateBonuses for the native ordered applications.</summary>
    [FieldOffset(42)] public readonly CreatureBonusCodes BonusCodes;
    /// <summary>Unsigned magnitude: percent scale .01, multiplier scale .0001,
    /// or exponent addition .001, selected by BonusCodes' low byte.</summary>
    [FieldOffset(54)] public readonly CreatureBonusBytes BonusPercent;
    /// <summary>Nonzero excludes the row from the passive CalcResults pass;
    /// retained for the separate conditional/opponent calculation.</summary>
    [FieldOffset(60)] public readonly CreatureBonusBytes BonusClasses;
    [FieldOffset(66)] public readonly CreatureResistanceFactors PhysicalResistanceFactors;
    [FieldOffset(71)] public readonly CreatureResistanceFactors FireResistanceFactors;
    [FieldOffset(76)] public readonly CreatureResistanceFactors MagicResistanceFactors;
    [FieldOffset(81)] public readonly CreatureResistanceFactors PoisonResistanceFactors;
}

public enum SacredCreatureClass : byte
{
    Unknown, Hero, Monster, Npc, Horse, Undead, Animal, Mercenary, Goblin,
    Demon, Dragon, Energy, Elf, AllEnemies, Human, Dryad
}
