namespace Sacred.Core.GameBin.Balance;

/// <summary>FillRegion timing and density in Balance.bin's counted global block.</summary>
public static class SacredPopulationBalanceLayout
{
    /// <summary>Gold 0x47D4DD and 0x47D4D1 read these single-player density multipliers.</summary>
    public const int SinglePlayerAnimalDensityOffset = 0x97C;
    public const int SinglePlayerEnemyDensityOffset = 0x984;
    /// <summary>Gold 0x47D4A9 and 0x47D494 raise the player count to these powers.</summary>
    public const int MultiplayerAnimalDensityExponentOffset = 0x980;
    public const int MultiplayerEnemyDensityExponentOffset = 0x988;
    /// <summary>Float seconds used when last timestamp / 1000 and weather-kind-4 predicate are both zero.</summary>
    public const int FirstThresholdOffset = 0x7A0;
    /// <summary>Float seconds used otherwise. These thresholds compare to absolute performance-clock seconds.</summary>
    public const int SubsequentThresholdOffset = 0x9CC;
}
