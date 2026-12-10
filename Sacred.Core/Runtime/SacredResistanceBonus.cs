using Sacred.Core.Pak.Weapon;
using Sacred.Core.Pak.Weapon.Bonuses;

namespace Sacred.Core.Runtime;

/// <summary>Gold's equipment resistance point totals in physical, fire, magic and poison order.</summary>
public readonly record struct SacredResistanceBonus(int Physical, int Fire, int Magic, int Poison)
{
    public const int Percentage = 15;
    public const float FactorIncrease = 0.15f;

    // Gold CheckSets 0x571512..0x5715E6 (pureHD).
    public int ActiveMask =>
        (Physical >= 8 ? 1 : 0) | (Fire >= 6 ? 2 : 0) |
        (Magic >= 6 ? 4 : 0) | (Poison >= 6 ? 8 : 0);

    public bool IsActive(SacredEquipmentElement element) => (ActiveMask & (1 << (int)element)) != 0;

    // Gold CalcResults 0x57A44C..0x57A573: each parent record contributes a point for
    // a strictly dominant damage maximum and another for strictly dominant protection.
    // The enabled merged socket records enter the modifier loop after these tests.
    public SacredResistanceBonus Count(SacredEquipmentBaseStats armor, SacredEquipmentDamage damage) =>
        CountDominant(armor.PhysicalProtection, armor.FireProtection, armor.MagicProtection, armor.PoisonProtection)
            .CountDominant(unchecked((short)damage.PhysicalDamageMaximum), unchecked((short)damage.FireDamageMaximum),
                unchecked((short)damage.MagicDamageMaximum), unchecked((short)damage.PoisonDamageMaximum));

    private SacredResistanceBonus CountDominant(short physical, short fire, short magic, short poison)
    {
        if (physical != 0 && physical > fire && physical > magic && physical > poison)
            return this with { Physical = Physical + 1 };
        if (fire != 0 && fire > physical && fire > magic && fire > poison)
            return this with { Fire = Fire + 1 };
        if (magic != 0 && magic > physical && magic > fire && magic > poison)
            return this with { Magic = Magic + 1 };
        if (poison != 0 && poison > physical && poison > fire && poison > magic)
            return this with { Poison = Poison + 1 };
        return this;
    }
}
