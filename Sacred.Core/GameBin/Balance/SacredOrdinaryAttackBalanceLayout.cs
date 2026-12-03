namespace Sacred.Core.GameBin.Balance;

/// <summary>Offsets within the counted Global block, loaded at 0xAD4490 in Gold.</summary>
public static class SacredOrdinaryAttackBalanceLayout
{
    public const int DamageScale = 0x000;
    public const int ProtectionScale = 0x004;
    public const int NpcDefenseByDifficulty = 0x710;
    /// <summary>Gold 0x56BB09 and 0x56BB26 raise these bases to the connected-player count.</summary>
    public const int MultiplayerNpcDefenseBase = 0x720;
    public const int MultiplayerNpcProtectionBase = 0x768;
    public const int NpcProtectionByDifficulty = 0x758;
    public const int DifficultyEntries = 6;
    public const int TargetDamageFactors = 0x7AC;
    public const int TargetDamageLevels = 0x7FC;
    public const int TargetLevelEntries = 5;
    public const int SpecialTargetDefenseScale = 0x8C8;
    public const int LowerRelativeLevel = 0x9A8;
    public const int RelativeLevelReductionThreshold = 0x9AC;
    public const int UpperRelativeLevel = 0x9B0;
    public const int Size = UpperRelativeLevel + sizeof(float);
}
