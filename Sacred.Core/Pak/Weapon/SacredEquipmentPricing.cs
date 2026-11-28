using System.Buffers.Binary;
using Sacred.Core.GameBin.Balance;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;

namespace Sacred.Core.Pak.Weapon;

/// <summary>Gold 0x5D3AB0 ordinary item price and requirements. Returns price
/// for the outer caller to store. Books and currency use separate paths.</summary>
public static class SacredEquipmentPricing
{
    public static uint CalculateOrdinary(Span<byte> instance, SacredEquipmentPriceContext context,
        SacredEquipmentPricingBalance balance,
        SacredEquipmentGenerationBalance generation, SacredEquipmentBonusBalance curves,
        SacredEquipmentNormalizationBalance factors, SacredEquipmentSocketBalance sockets, SacredX87Precision precision = SacredX87Precision.Extended) =>
        Calculate(instance, context, balance, generation, curves, factors, sockets, precision, [], null);

    /// <summary>Post-load calculation on the parent and its private embedded records.</summary>
    public static uint CalculateWithEmbeddedRecords(Span<byte> instance, SacredEquipmentPriceContext context,
        SacredEquipmentGenerationTuning tuning, IReadOnlyList<byte[]> embeddedRecords,
        Func<uint, SacredEquipmentPriceContext> embeddedContext, SacredX87Precision precision) =>
        Calculate(instance, context, tuning.Pricing, tuning.Levels, tuning.Bonuses, tuning.Normalization,
            tuning.Sockets, precision, embeddedRecords, embeddedContext);

    private static uint Calculate(Span<byte> instance, SacredEquipmentPriceContext context, SacredEquipmentPricingBalance balance,
        SacredEquipmentGenerationBalance generation, SacredEquipmentBonusBalance curves, SacredEquipmentNormalizationBalance factors,
        SacredEquipmentSocketBalance sockets, SacredX87Precision precision, IReadOnlyList<byte[]> embeddedRecords,
        Func<uint, SacredEquipmentPriceContext>? embeddedContext)
    {
        if (instance.Length != SacredEquipmentInstanceLayout.Size) throw new ArgumentException("Expected 130-byte item values.", nameof(instance));
        if (context.Category == SacredItemCategory.Book) throw new InvalidOperationException("Book pricing requires the native shared/default price path.");
        var fp = new SacredResultArithmetic(precision);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(instance[4..]);
        var jewelry = context.Category is SacredItemCategory.Ring or SacredItemCategory.Amulet;
        var initialized = (flags & 0x80000000) != 0;
        if (!initialized) instance[25] = 0;
        uint minimumDamage = 0, maximumDamage = 0, protectionTotal = 0;
        for (var i = 0; i < 4; i++)
        {
            minimumDamage = unchecked(minimumDamage + (uint)S(instance, 28 + i * 2));
            maximumDamage = unchecked(maximumDamage + (uint)S(instance, 36 + i * 2));
            protectionTotal = unchecked(protectionTotal + (uint)S(instance, 50 + i * 2));
        }
        byte highestEmbeddedLevel = 0;
        for (var index = 0; index < embeddedRecords.Count; index++)
        {
            var record = embeddedRecords[index].AsSpan();
            SacredEquipmentDamageBounds.Normalize(record);
            // 5BE9E0 folds parent socket types 3 and 4 into the same category.
            var socketKind = index < 8 ? instance[12 + index] : 0;
            var socketStrength = socketKind switch { 1 => 1, 2 => 3, 3 or 4 => 9, _ => 0 };
            var scale = fp.Add(1, fp.Multiply(record[129] + socketStrength, .01f));
            for (var element = 0; element < 4; element++)
            {
                maximumDamage = SubtractSocketContribution(maximumDamage, S(record, 36 + element * 2), scale, fp);
                minimumDamage = SubtractSocketContribution(minimumDamage, S(record, 28 + element * 2), scale, fp);
                protectionTotal = SubtractSocketContribution(protectionTotal, S(record, 50 + element * 2), scale, fp);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) & 0x7fffffffu);
            var resource = BinaryPrimitives.ReadUInt32LittleEndian(record);
            // The recursive native call writes the requirements but its returned price is discarded.
            _ = CalculateOrdinary(record, embeddedContext!(resource), balance, generation, curves, factors, sockets, precision);
            highestEmbeddedLevel = Math.Max(highestEmbeddedLevel, record[25]);
        }
        var averageDamage = (float)(minimumDamage == 0 ? maximumDamage : fp.Multiply(unchecked(minimumDamage + maximumDamage), .5d));
        // Native 0x5D4108..0x5D419A accumulates physical/fire/poison/magic
        // separately for minima and maxima, then adds those two sums.
        ReadOnlySpan<int> damageOrder = [0, 1, 3, 2];
        var minimumPriceDamage = 0d;
        var maximumPriceDamage = 0d;
        foreach (var i in damageOrder)
        {
            minimumPriceDamage = fp.Add(minimumPriceDamage, fp.Multiply(S(instance, 28 + i * 2), balance.DamageWeights[i]));
            maximumPriceDamage = fp.Add(maximumPriceDamage, fp.Multiply(S(instance, 36 + i * 2), balance.DamageWeights[i]));
        }
        var damage = fp.Multiply(fp.Add(minimumPriceDamage, maximumPriceDamage), .5);
        float priceTerm = 0;
        uint price = 0;
        if (damage > 0) { priceTerm = (float)balance.Damage.Evaluate(damage, precision); price = Truncate(priceTerm); }
        // Native adds poison + magic + physical + fire in this order.
        var protection = fp.Add(fp.Add(fp.Add(fp.Multiply(S(instance, 56), balance.ProtectionWeights[3]), fp.Multiply(S(instance, 54), balance.ProtectionWeights[2])),
            fp.Multiply(S(instance, 50), balance.ProtectionWeights[0])), fp.Multiply(S(instance, 52), balance.ProtectionWeights[1]));
        if (protection > 0)
        {
            priceTerm = (float)balance.Protection.Evaluate(protection, precision);
            price = Truncate(fp.Add(price, priceTerm));
        }
        // The rating stages add current price before the curve's constant.
        ReadOnlySpan<(int Offset, SacredEquipmentPriceCurve Curve)> ratings = [(44, balance.Attack), (46, balance.Defense)];
        foreach (var (offset, curve) in ratings)
        {
            var rating = S(instance, offset);
            if (rating == 0) continue;
            var term = fp.Multiply(fp.Add(fp.Multiply(rating, curve.Quadratic), curve.Linear), rating);
            price = Truncate(fp.Add(fp.Add(term, unchecked((int)price)), curve.Constant));
        }
        var bonus = SacredEquipmentPriceBonuses.Calculate(instance, jewelry, balance, curves, flags, fp);
        price = unchecked(price + bonus.Flat);
        price = Truncate(Math.Max(price, (double)priceTerm));
        price = Truncate(fp.Multiply(price, Math.Max(1, bonus.Multiplier)));
        price = Truncate(fp.Multiply(unchecked((int)price), fp.Add(1, fp.Multiply((flags >> 16) & 15, jewelry ? .5d : .125d))));
        double socketFactor = 1;
        for (var i = 0; i < 8; i++) if (instance[12 + i] is >= 1 and <= 3) socketFactor = fp.Add(socketFactor, sockets.Costs[instance[12 + i] - 1]);
        price = Truncate(fp.Multiply(price, socketFactor));

        var level = Math.Max(1, fp.Add(protectionTotal, averageDamage));
        if (context.HasModifier) level = fp.Divide(fp.Multiply(level, 100), context.Modifier);
        level = fp.Divide(fp.Multiply(Math.Max(1, fp.Subtract(level, generation.LevelFactorZero)), 100), fp.Subtract(generation.LevelFactorHundred, generation.LevelFactorZero));
        var calculatedLevel = (float)level;
        if (!initialized)
        {
            instance[25] = unchecked((byte)Truncate(calculatedLevel > 255 ? 255 : fp.Add(calculatedLevel, .5d)));
            if (instance[25] == 0) instance[25] = 1;
            if ((flags & 0x30000000) != 0 && context.SetType == 0)
                _ = SacredEquipmentBonusNormalization.Apply(instance, context.Category, curves, factors, sockets, precision);
        }
        if (context.Category == SacredItemCategory.Rune)
        {
            price = Truncate(fp.Multiply(price, .02f));
            instance[20] = instance[25] = 1;
            instance.Slice(21, 4).Clear();
        }
        if (price == 0 && BinaryPrimitives.ReadUInt32LittleEndian(instance[8..]) is { } oldPrice && oldPrice != 0) price = oldPrice;
        var result = Truncate(fp.Multiply(price, balance.FinalPriceFactor));
        flags = BinaryPrimitives.ReadUInt32LittleEndian(instance[4..]);
        if (context.ClearClassRestrictions) flags &= 0xFFFFFFC0;
        if (context.ClearLevelAndSkillRequirements) { instance[20] = 0; instance[26] = 0; }
        instance.Slice(21, 4).Clear();
        if (!initialized && instance[122] != 0) instance[122] = MinimumLevel(instance[25], generation.LevelScale, fp);
        instance[25] = Math.Max(instance[25], highestEmbeddedLevel);
        instance[20] = MinimumLevel(instance[25], generation.LevelScale, fp);
        BinaryPrimitives.WriteUInt32LittleEndian(instance[4..], flags | 0x80000000);
        return result;
    }

    private static uint SubtractSocketContribution(uint total, short amount, double scale, SacredResultArithmetic fp)
    {
        var contribution = unchecked((uint)(short)Truncate(fp.Multiply(amount, scale)));
        return contribution > total ? 0 : total - contribution;
    }

    private static byte MinimumLevel(byte level, float scale, SacredResultArithmetic fp) =>
        unchecked((byte)Truncate(Math.Max(1, fp.Subtract(fp.Multiply(level + 9, scale), 8.5d))));

    private static short S(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt16LittleEndian(bytes[offset..]);
    internal static uint Truncate(double value) => !double.IsFinite(value) || value >= 9223372036854775808d || value < -9223372036854775808d
        ? 0 : unchecked((uint)(long)value);
}
