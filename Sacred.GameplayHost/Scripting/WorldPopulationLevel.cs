using Sacred.Core.Runtime;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Gold FillRegion's per-run level variation, before difficulty and survival scaling.</summary>
public static class WorldPopulationLevel
{
    public static int Vary(int level, SacredRandomSequence random)
    {
        return (ushort)level switch
        {
            <= 5 => level + random.Next() % 2,
            < 30 => level + Average(4) - 1,
            < 90 => level + Average(6) - 2,
            < 250 => level + Average(10) - 3,
            _ => level
        };

        int Average(int modulus) => (random.Next() % modulus + random.Next() % modulus) / 2;
    }
}
