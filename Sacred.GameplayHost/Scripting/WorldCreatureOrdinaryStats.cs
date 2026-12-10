using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Sacred.Core.GameBin.Balance;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Weapon;
using Sacred.Core.Pak.Weapon.Bonuses;
using Sacred.Core.Runtime;
using Sacred.GameplayHost.Runtime;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Private on-foot fighting stats for the offline scene's actors and authored placements.</summary>
internal static class WorldCreatureOrdinaryStats
{
    public static (SacredAttackValues Fight, int Health) Calculate(SacredX87Precision precision, byte[] inputs,
        SacredCreatureTemplate template, SacredCreatureSkillContext weapon,
        IReadOnlyList<(byte[] Values, SacredItemCategory Category, bool Merged)> equipment,
        uint difficulty, SacredCreatureCombatProfileLayout profile, SacredCreatureResultBalanceLayout balance,
        SacredCreatureSkillBalanceLayout skills, SacredCreatureBalance health, float healthFactor)
    {
        var values = (byte[])inputs.Clone();
        SacredCreatureResultInitialization.Apply(values, false, 0, difficulty, false, template.Endurance);
        var attributes = new int[6];
        var unarmed = weapon.MainUsage == 0 && !weapon.OffhandPresent;
        var resistance = default(SacredResistanceBonus);
        foreach (var item in equipment)
        {
            SacredCreatureEquipmentContributions.Apply(precision, values, attributes, item.Values, item.Category,
                new(template.ItemType, unarmed, item.Merged, 0, profile));
            if (!item.Merged && template.Class == SacredCreatureClass.Hero)
            {
                var record = MemoryMarshal.Read<SacredEquipmentInstanceLayout>(item.Values);
                resistance = resistance.Count(new(record.Attack, record.Defense, record.BW, record.PhysicalProtection,
                    record.FireProtection, record.MagicProtection, record.PoisonProtection), record.Damage);
            }
        }
        for (var index = 0; index < 4; index++)
        {
            if (!resistance.IsActive((SacredEquipmentElement)index)) continue;
            var multiplier = values.AsSpan(206 + index * sizeof(float), sizeof(float));
            BinaryPrimitives.WriteSingleLittleEndian(multiplier,
                BinaryPrimitives.ReadSingleLittleEndian(multiplier) + SacredResistanceBonus.FactorIncrease);
        }
        SacredCreatureBaseResults.Apply(precision, values, attributes, weapon.Skill7Weapon, profile, balance);
        SacredCreatureInnateBonuses.Apply(precision, values, template.InnateBonuses, unarmed, weapon.Skill7Weapon);
        SacredCreatureCombatAdjustments.ApplyUnarmedFallback(precision, values, unarmed);
        SacredCreaturePassiveSkills.Apply(precision, values, 0, 0, weapon, skills);
        SacredCreatureResultFinalization.Apply(precision, values, 0, 0, false, false, false, 1);
        var actor = MemoryMarshal.Read<SacredActorValuesLayout>(values);
        var minimum = new Vector4(actor.PhysicalDamageMinimum, actor.FireDamageMinimum, actor.MagicDamageMinimum, actor.PoisonDamageMinimum);
        var maximum = new Vector4(actor.PhysicalDamageMaximum, actor.FireDamageMaximum, actor.MagicDamageMaximum, actor.PoisonDamageMaximum);
        var damageFactor = new Vector4(actor.BonusPh + actor.BonusWPh, actor.BonusFe + actor.BonusWFe,
            actor.BonusMa + actor.BonusWMa, actor.BonusGi + actor.BonusWGi);
        var protection = SacredCreatureProtection.Effective(actor);
        var attack = actor.BonusAttack == 1 ? actor.Attack : (int)(actor.Attack * actor.BonusAttack);
        var defense = actor.BonusDefense == 1 ? actor.Defense : (int)(actor.Defense * actor.BonusDefense);
        byte vitality = 0;
        for (var slot = 0; slot < 8; slot++)
            if (actor.SkillIds[slot] == 10)
            { vitality = (byte)Math.Min(255, actor.SkillLevels[slot] + actor.SkillBonuses[slot]); break; }
        var maximumHealth = SacredCreatureHealth.Calculate(precision, actor.Level,
            BinaryPrimitives.ReadUInt16LittleEndian(values.AsSpan(66)), BinaryPrimitives.ReadUInt16LittleEndian(values.AsSpan(72)),
            actor.Strength, actor.PhysicalRegeneration, vitality, health, difficulty, template.Class == SacredCreatureClass.Hero,
            bossFactor: healthFactor);
        return (new(attack, defense, minimum * damageFactor, maximum * damageFactor, protection), maximumHealth);
    }
}
