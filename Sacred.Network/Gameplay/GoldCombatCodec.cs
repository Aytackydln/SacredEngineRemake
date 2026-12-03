using System.Buffers.Binary;
using Sacred.Network.Protocol;

namespace Sacred.Network.Gameplay;

public static class GoldCombatCodec
{
    public static GoldMessage CreateOwnedMelee(byte slot, GoldObjectPosition position, uint motion, float rate, uint facing)
    {
        if (slot is 0 or > 16 || position.Surface > byte.MaxValue || position.Sector is 0 or > ushort.MaxValue ||
            motion is 0 or > byte.MaxValue || !float.IsFinite(rate) || rate <= 0 ||
            !float.IsFinite(BitConverter.UInt32BitsToSingle(facing)))
            throw new ArgumentException("Invalid owned melee attack operands.");
        var bytes = new byte[GoldCombatLayout.AttackPrefixSize];
        Write(GoldCombatLayout.ReferenceOffset, slot);
        Write(GoldCombatLayout.XOffset, unchecked((uint)position.X));
        Write(GoldCombatLayout.YOffset, unchecked((uint)position.Y));
        Write(GoldCombatLayout.SurfaceOffset, position.Surface);
        Write(GoldCombatLayout.SectorOffset, position.Sector);
        Write(GoldCombatLayout.MotionOffset, motion);
        Write(GoldCombatLayout.SpeedOffset, BitConverter.SingleToUInt32Bits(rate));
        Write(GoldCombatLayout.FacingOffset, facing);
        return new(GoldCombatLayout.BattleOpcode, slot, slot, 0, bytes);

        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }

    public static GoldCombatEvent Decode(GoldMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var bytes = message.Payload.AsSpan();
        var size = message.Opcode switch
        {
            GoldCombatLayout.HealthOpcode => GoldCombatLayout.HealthSize,
            GoldCombatLayout.DamageOpcode => GoldCombatLayout.DamageSize,
            GoldCombatLayout.BattleOpcode => GoldCombatLayout.AttackPrefixSize,
            GoldCombatLayout.BowOpcode => GoldCombatLayout.BowReferencesOffset,
            _ => throw new ArgumentOutOfRangeException(nameof(message))
        };
        if (bytes.Length < size || message.Opcode != GoldCombatLayout.BowOpcode && bytes.Length != size)
            throw new InvalidDataException($"Invalid Gold combat payload size for 0x{message.Opcode:X}.");
        var owned = message with { Payload = bytes.ToArray() };
        uint Word(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(owned.Payload.AsSpan(offset));
        var reference = Word(GoldCombatLayout.ReferenceOffset);
        if (message.Opcode == GoldCombatLayout.HealthOpcode)
            return new GoldCreatureHealthEvent(owned, reference, unchecked((int)Word(GoldCombatLayout.HitPointsOffset)));
        if (message.Opcode == GoldCombatLayout.DamageOpcode)
            return new GoldCreatureDamageEvent(owned, reference, Word(GoldCombatLayout.DamageOffset),
                Word(GoldCombatLayout.DamageResourceOffset), Word(GoldCombatLayout.AttackerOffset),
                Word(GoldCombatLayout.ImpactEffectEnabledOffset), Word(GoldCombatLayout.ImpactEffectDataOffset));
        var count = message.Opcode == GoldCombatLayout.BowOpcode ? Word(GoldCombatLayout.BowReferenceBytesOffset) : 0;
        if (count > bytes.Length - size || (count & 3) != 0)
            throw new InvalidDataException("Gold bow reference data must contain bounded four-byte references.");
        return new GoldCreatureAttackEvent(owned, reference,
            new(unchecked((int)Word(GoldCombatLayout.XOffset)), unchecked((int)Word(GoldCombatLayout.YOffset)),
                Word(GoldCombatLayout.SurfaceOffset), Word(GoldCombatLayout.SectorOffset)),
            Word(GoldCombatLayout.MotionOffset), Word(GoldCombatLayout.SpeedOffset), Word(GoldCombatLayout.FacingOffset),
            bytes.Slice(size, (int)count).ToArray(), bytes[(size + (int)count)..].ToArray());
    }

    public static GoldMessage CreateMeleeDamage(byte slot, uint target, ushort damage, uint weaponType)
    {
        if (slot is 0 or > 16 || target <= 16 || damage == 0)
            throw new ArgumentException("Expected a nonzero melee hit from the local hero against a world creature.");
        var bytes = new byte[GoldCombatLayout.DamageSize];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(GoldCombatLayout.ReferenceOffset), target);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(GoldCombatLayout.DamageOffset), damage);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(GoldCombatLayout.DamageResourceOffset), weaponType);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(GoldCombatLayout.AttackerOffset), slot);
        // The ordinary melee contact at 0x4EA3F0 initializes both impact operands to zero.
        return new(GoldCombatLayout.DamageOpcode, slot, slot, 0, bytes);
    }
}
