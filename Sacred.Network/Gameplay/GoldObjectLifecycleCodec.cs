using System.Buffers.Binary;
using Sacred.Network.Protocol;

namespace Sacred.Network.Gameplay;

/// <summary>Decode original removal and owner notifications; native routing/authority belongs to the server.</summary>
public static class GoldObjectLifecycleCodec
{
    public static GoldMessage CreateRelease(byte player, uint reference)
    {
        if (player is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(player));
        if (reference < GoldReferenceCodec.FirstObjectReference) throw new ArgumentOutOfRangeException(nameof(reference));
        var bytes = new byte[GoldObjectLifecycleLayout.RemoveSize];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, reference);
        return new(GoldObjectLifecycleLayout.ReleaseOpcode, player, player, 0, bytes);
    }

    public static GoldGameEvent Decode(GoldMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var size = message.Opcode switch
        {
            GoldObjectLifecycleLayout.RemoveOpcode or GoldObjectLifecycleLayout.ImmediateRemoveOpcode or
                GoldObjectLifecycleLayout.ReleaseOpcode => GoldObjectLifecycleLayout.RemoveSize,
            GoldObjectLifecycleLayout.OwnerOpcode => GoldObjectLifecycleLayout.OwnerSize,
            _ => throw new ArgumentException("Expected a Gold object lifecycle message.", nameof(message))
        };
        if (message.Payload.Length != size) throw new InvalidDataException($"Gold opcode 0x{message.Opcode:X4} requires {size} payload bytes.");
        var reference = BinaryPrimitives.ReadUInt32LittleEndian(message.Payload);
        return message.Opcode switch
        {
            GoldObjectLifecycleLayout.OwnerOpcode => new GoldObjectOwnerEvent(message, reference,
                BinaryPrimitives.ReadUInt32LittleEndian(message.Payload.AsSpan(4))),
            GoldObjectLifecycleLayout.ReleaseOpcode => new GoldObjectReleaseEvent(message with { Payload = message.Payload.ToArray() }, reference),
            _ => new GoldObjectRemovalEvent(message, reference)
        };
    }
}
