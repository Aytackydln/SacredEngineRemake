using System.Buffers.Binary;
using Sacred.Core.GameBin.Balance;
using Sacred.Core.Runtime;

namespace Sacred.Assets.GameBin.Balance;

public sealed class SacredOrdinaryAttackBalance
{
    private readonly byte[] _globals;

    public SacredOrdinaryAttackBalance(ReadOnlySpan<byte> file)
    {
        if (file.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(file) > file.Length - 4 ||
            BinaryPrimitives.ReadUInt32LittleEndian(file) < SacredOrdinaryAttackBalanceLayout.Size)
            throw new InvalidDataException("Balance.bin omits ordinary attack tuning.");
        _globals = file.Slice(4, SacredOrdinaryAttackBalanceLayout.Size).ToArray();
    }

    public SacredOrdinaryAttackTuning ForHeroAttack(uint difficulty, ushort heroLevel, ushort defenderLevel, bool specialTarget)
    {
        var index = difficulty is >= 1 and <= 4 ? (int)difficulty - 1 : SacredOrdinaryAttackBalanceLayout.DifficultyEntries - 1;
        var levelDefense = HigherHeroLevelFactor(heroLevel, defenderLevel);
        var specialDefense = specialTarget ? Read(SacredOrdinaryAttackBalanceLayout.SpecialTargetDefenseScale) : 1;
        return new(Read(SacredOrdinaryAttackBalanceLayout.NpcDefenseByDifficulty, index),
            Read(SacredOrdinaryAttackBalanceLayout.NpcProtectionByDifficulty, index),
            Read(SacredOrdinaryAttackBalanceLayout.DamageScale), Read(SacredOrdinaryAttackBalanceLayout.ProtectionScale),
            specialTarget ? 1 : TargetLevelFactor(defenderLevel))
        {
            LevelDefenseScale = levelDefense,
            LevelProtectionScale = levelDefense < 1 ? levelDefense * 2 : levelDefense,
            SpecialDefenseScale = specialDefense
        };
    }

    private float HigherHeroLevelFactor(ushort hero, ushort defender)
    {
        if (hero <= 6 || hero <= defender) return 1;
        var ratio = (defender + 9f) / (hero + 9f);
        var start = hero < 11 ? (hero + 6f) / (hero + 9f) :
            hero > 91 ? (hero - 6f) / (hero + 9f) : Read(SacredOrdinaryAttackBalanceLayout.LowerRelativeLevel);
        if (ratio <= start) return .04f;
        if (ratio > Read(SacredOrdinaryAttackBalanceLayout.RelativeLevelReductionThreshold)) return MathF.Max(.04f, (float)hero / defender);
        var end = Read(SacredOrdinaryAttackBalanceLayout.UpperRelativeLevel);
        return ratio >= end ? 1 : MathF.Max(.04f, (ratio - start) / (end - start));
    }

    public SacredOrdinaryAttackTuning ForMultiplayerHeroAttack(uint difficulty, ushort heroLevel, ushort defenderLevel,
        uint connectedPlayers)
    {
        var tuning = ForHeroAttack(difficulty, heroLevel, defenderLevel, specialTarget: false);
        // Gold 0x56BA57 substitutes 4.5 once the roster count exceeds four.
        var players = connectedPlayers > 4 ? 4.5f : connectedPlayers;
        return tuning with
        {
            DefenseScale = tuning.DefenseScale * MathF.Pow(Read(SacredOrdinaryAttackBalanceLayout.MultiplayerNpcDefenseBase), players),
            NpcProtectionScale = tuning.NpcProtectionScale * MathF.Pow(Read(SacredOrdinaryAttackBalanceLayout.MultiplayerNpcProtectionBase), players)
        };
    }

    // Gold 0x56A890 uses a quotient by the distance from the lower level.
    private float TargetLevelFactor(ushort level)
    {
        var segment = 0;
        for (; segment < SacredOrdinaryAttackBalanceLayout.TargetLevelEntries - 2; segment++)
            if (level >= Level(segment) && level <= Level(segment + 1)) break;
        var start = Read(SacredOrdinaryAttackBalanceLayout.TargetDamageFactors, segment);
        var end = Read(SacredOrdinaryAttackBalanceLayout.TargetDamageFactors, segment + 1);
        var factor = (end - start) / (level - Level(segment)) + start;
        return factor > 0 ? factor : 1;
    }

    private float Read(int offset, int index = 0) => BinaryPrimitives.ReadSingleLittleEndian(_globals.AsSpan(offset + index * 4));
    private int Level(int index) => BinaryPrimitives.ReadInt32LittleEndian(_globals.AsSpan(SacredOrdinaryAttackBalanceLayout.TargetDamageLevels + index * 4));
}
