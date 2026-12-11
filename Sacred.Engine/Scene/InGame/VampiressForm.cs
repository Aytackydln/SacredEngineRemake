using System;

namespace Sacred.Engine.Scene.InGame;

/// <summary>Gold Vampiress model types and the transformation action pair.</summary>
internal static class VampiressForm
{
    internal const ushort Knight = 6;
    internal const ushort Vampire = 7;
    internal const ushort Transform = 1022;
    internal const ushort Revert = 1023;
    internal const uint ActiveFlag = 0x2000;

    // Gold 0x5128B3 calls 0x51CC20 with the effective art rank.
    // The 1022 definition supplies duration base 24 and per-rank increment 6.
    internal static float Duration(float rank, float dayFraction)
    {
        var minute = (int)MathF.BitIncrement(dayFraction * WorldDayNightLighting.MinutesPerDay);
        var daylight = minute > WorldDayNightLighting.DawnEnd && minute < WorldDayNightLighting.DuskStart;
        return (24 + 6 * rank) * (daylight ? 1 : 2);
    }
}
