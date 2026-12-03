using System.Buffers.Binary;
using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sacred.Assets.GameBin.Balance;
using Sacred.Core.GameBin.Balance;
using Sacred.Core.Runtime;

namespace Sacred.Network.Tests;

[TestClass]
public sealed class OrdinaryAttackMathTests
{
    // Gold 0x56BA2A..0x56BC81, installed Silver balance with hero and NPC references.
    [TestMethod]
    [DataRow(1u, 1.55999994f, 5.5f)]
    [DataRow(2u, 1.62239993f, 6.05000019f)]
    [DataRow(3u, 1.68729579f, 6.65500069f)]
    [DataRow(4u, 1.75478745f, 7.32050037f)]
    [DataRow(5u, 1.78953934f, 7.67780590f)]
    [DataRow(16u, 1.78953934f, 7.67780590f)]
    public void ReadsMultiplayerNpcScaling(uint players, float defense, float protection)
    {
        var bin = new byte[4 + SacredOrdinaryAttackBalanceLayout.Size];
        BinaryPrimitives.WriteInt32LittleEndian(bin, SacredOrdinaryAttackBalanceLayout.Size);
        Write(SacredOrdinaryAttackBalanceLayout.NpcDefenseByDifficulty + 4, 1.5f);
        Write(SacredOrdinaryAttackBalanceLayout.NpcProtectionByDifficulty + 4, 5f);
        Write(SacredOrdinaryAttackBalanceLayout.MultiplayerNpcDefenseBase, 1.04f);
        Write(SacredOrdinaryAttackBalanceLayout.MultiplayerNpcProtectionBase, 1.1f);
        var tuning = new SacredOrdinaryAttackBalance(bin).ForMultiplayerHeroAttack(2, 1, 1, players);
        Assert.AreEqual(defense, tuning.DefenseScale, .000001f);
        Assert.AreEqual(protection, tuning.NpcProtectionScale, .000002f);

        void Write(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(4 + offset), value);
    }

    // Original x86 slices at 0x569F4E, 0x56C0D7 and 0x56C7DE.
    [TestMethod]
    [DataRow(0f, 0u, 217, 1, 3539360597u)]
    [DataRow(99.95f, 0u, 786, 0, 773150046u)]
    [DataRow(99.95f, 1u, 709, 59, 1030492215u)]
    [DataRow(100f, 1u, 709, 72, 1030492215u)]
    [DataRow(999.95f, 1u, 709, 574, 1030492215u)]
    [DataRow(1000f, 1u, 709, 488, 1030492215u)]
    [DataRow(9999.95f, 1u, 709, 5888, 1030492215u)]
    [DataRow(10000f, 1u, 467, 6966, 752224798u)]
    public void MatchesNativeRollOrderAndDamageBands(float maximum, uint seed, int roll, int damage, uint endState)
    {
        var attacker = new SacredAttackValues(120, 0, maximum == 0 ? default : new((float)(maximum * .55), 22.56f, 1, 4),
            maximum == 0 ? default : new(maximum, 235.42f, 1, 9.91f), default);
        var defender = new SacredAttackValues(0, 35, new(1, 5, 0, 2), new(7, 5, 0, 4), new(95, 15, 0, 7));
        var random = new SacredRandomSequence(seed);
        var result = SacredOrdinaryAttack.Resolve(attacker, defender, new(1, 1, 1, 1, 1), new(20, 50, 100, 0), random);

        Assert.AreEqual(0.774193525314331f, result.Chance);
        Assert.AreEqual(roll, result.Roll);
        Assert.AreEqual(damage != 0, result.Hit);
        Assert.AreEqual(damage, result.Damage);
        Assert.AreEqual(endState, random.State);
    }

    [TestMethod]
    [DataRow(50f, 50f, 141u, 499, true)]
    [DataRow(50f, 50f, 448u, 500, true)]
    [DataRow(50f, 50f, 1368u, 501, false)]
    [DataRow(0f, 0f, 1827u, 999, true)]
    [DataRow(0f, 0f, 601u, 1000, false)]
    [DataRow(0f, 80f, 295u, 0, true)]
    [DataRow(0f, 80f, 2441u, 1, false)]
    public void MatchesNativeInclusiveHitThreshold(float attack, float defense, uint seed, int roll, bool hit)
    {
        var result = SacredOrdinaryAttack.Resolve(new(attack, 0, default, default, default),
            new(0, defense, default, default, default), new(1, 1, 1, 1, 1), default, new(seed));

        Assert.AreEqual(roll, result.Roll);
        Assert.AreEqual(hit, result.Hit);
    }

    [TestMethod]
    [DataRow(5, 1, 1f, 1f)]
    [DataRow(7, 1, .04f, .08f)]
    [DataRow(10, 9, .6666668f, 1.3333336f)]
    [DataRow(20, 17, .31034476f, .6206895f)]
    [DataRow(92, 91, .93333334f, 1.8666667f)]
    [DataRow(200, 198, .8666662f, 1.7333324f)]
    public void ReadsBalanceAndMatchesOriginalRelativeLevelBranches(int hero, int target, float defense, float protection)
    {
        var bin = new byte[4 + SacredOrdinaryAttackBalanceLayout.Size];
        BinaryPrimitives.WriteInt32LittleEndian(bin, SacredOrdinaryAttackBalanceLayout.Size);
        Write(SacredOrdinaryAttackBalanceLayout.LowerRelativeLevel, .85f);
        Write(SacredOrdinaryAttackBalanceLayout.RelativeLevelReductionThreshold, 1.1f);
        Write(SacredOrdinaryAttackBalanceLayout.UpperRelativeLevel, 1f);
        Write(SacredOrdinaryAttackBalanceLayout.NpcDefenseByDifficulty + 4, 1.5f);
        Write(SacredOrdinaryAttackBalanceLayout.NpcProtectionByDifficulty + 4, 5f);
        Write(SacredOrdinaryAttackBalanceLayout.SpecialTargetDefenseScale, 2f);
        var tuning = new SacredOrdinaryAttackBalance(bin).ForHeroAttack(2, (ushort)hero, (ushort)target, true);

        Assert.AreEqual(1.5f, tuning.DefenseScale);
        Assert.AreEqual(5f, tuning.NpcProtectionScale);
        Assert.AreEqual(2f, tuning.SpecialDefenseScale);
        Assert.AreEqual(defense, tuning.LevelDefenseScale, .000001f);
        Assert.AreEqual(protection, tuning.LevelProtectionScale, .000002f);

        void Write(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(4 + offset), value);
    }
}
