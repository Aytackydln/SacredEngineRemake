using Sacred.Core.Runtime;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Gold's type-specific branches after equipment pool selection at 0x4805E0.</summary>
internal static class WorldPopulationEquipmentRules
{
    private static readonly uint[] GuardWeapons = [3651, 3652, 3655, 3656, 3657];
    private static readonly uint[] OgreSubstitutions = [1723, 1720, 1759, 1729, 1752];
    private static readonly uint[] FetzerWeapons = [1800, 1803, 1804];

    public static (uint First, uint Second) ApplyTypeWeapons(uint type, uint first, uint second, SacredRandomSequence random)
    {
        switch (type)
        {
            case 39 or 40: return (1800u + (uint)(random.Next() % 5), second);
            case 49 or 51: return ((random.Next() & 1) != 0 ? 1801u : 1802u, second);
            case 202 or 344 or 359:
                if (type == 202) _ = random.Next();
                return (FetzerWeapons[random.Next() % FetzerWeapons.Length], second);
            case 187 or >= 204 and <= 208 or >= 253 and <= 255 or >= 330 and <= 332:
                if (!GuardWeapons.Contains(first)) first = GuardWeapons[random.Next() % GuardWeapons.Length];
                if (second != 0 && second is not (3653 or 3654)) second = 3653u + (uint)(random.Next() & 1);
                return (first, second);
            case 76 or 118 or >= 127 and <= 129: return (first, second);
            default:
                return (first is >= 1800 and <= 1804 ? OgreSubstitutions[first - 1800] : first, second);
        }
    }

    public static uint GeneralArmor(uint type, SacredRandomSequence random)
    {
        var (start, count, extra) = type switch
        {
            259 or >= 304 and <= 306 => (3810u, 16, 0u),
            260 or 307 or 308 => (3826u, 11, 0u),
            4 or >= 319 and <= 321 => (3754u, 8, 3160u),
            38 => (3785u, 8, 0u),
            39 or 40 => (3776u, 9, 0u),
            76 or 118 or >= 127 and <= 129 => (3089u, 6, 0u),
            _ => (0u, 0, 0u)
        };
        if (count == 0) return 0;
        var roll = random.Next() % 21;
        if (roll < count) return start + (uint)roll;
        return extra != 0 && roll < count + 5 ? extra + (uint)(roll - count) : 0;
    }
}
