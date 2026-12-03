using System.Buffers.Binary;
using Sacred.Core.GameBin.Balance;

namespace Sacred.Assets.GameBin.Balance;

public sealed record SacredPopulationBalance(float FirstThresholdSeconds, float SubsequentThresholdSeconds)
{
    public float SinglePlayerAnimalDensity { get; init; }
    public float SinglePlayerEnemyDensity { get; init; }
    public float MultiplayerAnimalDensityExponent { get; init; }
    public float MultiplayerEnemyDensityExponent { get; init; }
}

public static class PopulationBalanceBinReader
{
    public static SacredPopulationBalance Load(string path)
    {
        var file = File.ReadAllBytes(path);
        if (file.Length < 4) throw new InvalidDataException("Missing Balance.bin header.");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(file);
        if (count > file.Length - 4 || count < SacredPopulationBalanceLayout.SubsequentThresholdOffset + 4)
            throw new InvalidDataException("Missing original population timing values.");
        var first = BinaryPrimitives.ReadSingleLittleEndian(file.AsSpan(4 + SacredPopulationBalanceLayout.FirstThresholdOffset));
        var subsequent = BinaryPrimitives.ReadSingleLittleEndian(file.AsSpan(4 + SacredPopulationBalanceLayout.SubsequentThresholdOffset));
        if (!float.IsFinite(first) || !float.IsFinite(subsequent)) throw new InvalidDataException("Invalid population timing values.");
        var animals = BinaryPrimitives.ReadSingleLittleEndian(file.AsSpan(4 + SacredPopulationBalanceLayout.SinglePlayerAnimalDensityOffset));
        var enemies = BinaryPrimitives.ReadSingleLittleEndian(file.AsSpan(4 + SacredPopulationBalanceLayout.SinglePlayerEnemyDensityOffset));
        if (!float.IsFinite(animals) || !float.IsFinite(enemies) || animals < 0 || enemies < 0)
            throw new InvalidDataException("Invalid original single-player population density.");
        var multiplayerAnimals = BinaryPrimitives.ReadSingleLittleEndian(file.AsSpan(4 + SacredPopulationBalanceLayout.MultiplayerAnimalDensityExponentOffset));
        var multiplayerEnemies = BinaryPrimitives.ReadSingleLittleEndian(file.AsSpan(4 + SacredPopulationBalanceLayout.MultiplayerEnemyDensityExponentOffset));
        if (!float.IsFinite(multiplayerAnimals) || !float.IsFinite(multiplayerEnemies))
            throw new InvalidDataException("Invalid original multiplayer population density.");
        return new(first, subsequent)
        {
            SinglePlayerAnimalDensity = animals, SinglePlayerEnemyDensity = enemies,
            MultiplayerAnimalDensityExponent = multiplayerAnimals, MultiplayerEnemyDensityExponent = multiplayerEnemies
        };
    }
}
