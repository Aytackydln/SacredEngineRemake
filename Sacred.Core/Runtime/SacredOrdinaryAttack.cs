using System.Numerics;

namespace Sacred.Core.Runtime;

/// <summary>Gold's ordinary offline hero-to-creature hit and damage path (0x568D70, 0x56B130).</summary>
public static class SacredOrdinaryAttack
{
    public static SacredOrdinaryAttackResult Resolve(SacredAttackValues attacker, SacredAttackValues defender,
        SacredOrdinaryAttackTuning tuning, Vector4 resistancePercent, SacredRandomSequence random)
    {
        // CalcFightValues runs for the defender first, even on a miss.
        Roll(defender, random);
        var amounts = Roll(attacker, random);
        var defense = defender.Defense * tuning.LevelDefenseScale * tuning.SpecialDefenseScale * tuning.DefenseScale;
        var chance = OrdinaryCurve(attacker.Attack, defense);
        var roll = random.Next() % 1001;
        if (roll * .001f > chance) return new(false, chance, roll, 0);

        var protection = defender.Protection * tuning.LevelProtectionScale * tuning.NpcProtectionScale * tuning.ProtectionScale;
        amounts *= tuning.DamageScale;
        var physical = Damage(amounts.X, protection.X, resistancePercent.X);
        var fire = Damage(amounts.Y, protection.Y, resistancePercent.Y);
        var magic = Damage(amounts.Z, protection.Z, resistancePercent.Z);
        var poison = Damage(amounts.W, protection.W, resistancePercent.W);
        // Gold adds poison + magic + fire + physical in this order.
        var total = (poison + magic + fire + physical) * tuning.TargetLevelScale;
        return new(true, chance, roll, Math.Max(1, (int)total));
    }

    private static Vector4 Roll(SacredAttackValues values, SacredRandomSequence random)
    {
        var maximum = values.MaximumDamage;
        var minimum = values.MinimumDamage;
        var units = maximum.X < 100 ? 100 : maximum.X < 1000 ? 10 : 1;
        var scale = maximum.X < 100 ? .01f : maximum.X < 1000 ? .1f : 1f;
        var physical = Channel(minimum.X, maximum.X);
        var fire = Channel(minimum.Y, maximum.Y);
        var magic = Channel(minimum.Z, maximum.Z);
        var poison = Channel(minimum.W, maximum.W);
        if (physical < 1 && fire < 1 && magic < 1 && poison < 1) physical = 15;
        return new(physical, fire, magic, poison);

        float Channel(float min, float max) => maximum.X < 10000
            ? SacredRandomRange.Inclusive((int)(min * units), (int)(max * units), random) * scale
            : min + (max - min) * (random.Next() % 101) * .01f;
    }

    private static float Damage(float amount, float protection, float resistance) =>
        amount * OrdinaryCurve(amount, protection) * ((100 - resistance) * .01f);

    // At Gold's ordinary (growth 1, midpoint .5) setting the exponent is one.
    // Keep the original division and subtraction for the quantized hit threshold.
    private static float OrdinaryCurve(float numerator, float denominator)
    {
        var ratio = denominator > -.001 && denominator <= .001 ? 10000f : numerator / denominator;
        return 1f - 1f / (1f + ratio);
    }
}

public readonly record struct SacredAttackValues(float Attack, float Defense, Vector4 MinimumDamage,
    Vector4 MaximumDamage, Vector4 Protection);

public readonly record struct SacredOrdinaryAttackTuning(float DefenseScale, float NpcProtectionScale,
    float DamageScale, float ProtectionScale, float TargetLevelScale)
{
    public float LevelDefenseScale { get; init; } = 1;
    public float LevelProtectionScale { get; init; } = 1;
    public float SpecialDefenseScale { get; init; } = 1;
}

public readonly record struct SacredOrdinaryAttackResult(bool Hit, float Chance, int Roll, int Damage);
