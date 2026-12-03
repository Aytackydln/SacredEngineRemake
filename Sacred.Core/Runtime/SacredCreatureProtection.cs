using System.Numerics;

namespace Sacred.Core.Runtime;

public static class SacredCreatureProtection
{
    public static Vector4 Effective(in SacredActorValuesLayout values) => new(
        values.PhysicalProtection * values.BonusRPh,
        values.FireProtection * values.BonusRFe,
        values.MagicProtection * values.BonusRMa,
        values.PoisonProtection * values.BonusRGi);

    /// <summary>Gold's enemy readout protection opacity (0x563F20 and 0x564740).</summary>
    public static Vector4 HoverIconAlpha(Vector4 protection)
    {
        var divisor = protection.X;
        if (protection.Y > divisor) divisor = protection.Y + 0.5f;
        if (protection.Z > divisor) divisor = protection.Z + 0.5f;
        if (protection.W > divisor) divisor = protection.W + 0.5f;
        if (!float.IsFinite(divisor) || divisor <= 0) return Vector4.Zero;

        return new(Alpha(protection.X), Alpha(protection.Y), Alpha(protection.Z), Alpha(protection.W));

        float Alpha(float channel) => float.IsFinite(channel)
            ? MathF.Truncate(Math.Clamp(channel / divisor, 0, 1) * 255) : 0;
    }
}
