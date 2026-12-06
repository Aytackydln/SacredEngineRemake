using System.Buffers.Binary;

namespace Sacred.Network.Gameplay;

/// <summary>One packed cell key and trigger reference in bank 3's trigger patch map.</summary>
public readonly record struct GoldTriggerPatchMapping(uint Key, uint TriggerReference)
{
    public const int SerializedSize = 2 * sizeof(uint);

    public static GoldTriggerPatchMapping FromPayload(ReadOnlySpan<byte> row) =>
        new(BinaryPrimitives.ReadUInt32LittleEndian(row), BinaryPrimitives.ReadUInt32LittleEndian(row[sizeof(uint)..]));

    public void WriteTo(Span<byte> row)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(row, Key);
        BinaryPrimitives.WriteUInt32LittleEndian(row[sizeof(uint)..], TriggerReference);
    }
}
