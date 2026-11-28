using System.Buffers.Binary;

namespace Sacred.Network.Gameplay;

/// <summary>Bank 1 section 4: aligned 16-byte native tile position used by 0x493440.
/// X/Y divide by 64 with truncation toward zero. Surface 1 marks both outdoor and
/// indoor cells; 0 marks only outdoor, and larger bytes mark only their indoor plane.</summary>
public sealed class GoldSectorTriggerPosition
{
    public const int BankSection = 4;
    public const int Size = 16;
    private readonly byte[] _bytes;
    private GoldSectorTriggerPosition(byte[] bytes) => _bytes = bytes;
    public ushort Sector => BinaryPrimitives.ReadUInt16LittleEndian(_bytes);
    public int X => BinaryPrimitives.ReadInt32LittleEndian(_bytes.AsSpan(4));
    public int Y => BinaryPrimitives.ReadInt32LittleEndian(_bytes.AsSpan(8));
    public byte Surface => _bytes[12];
    public byte[] ToPayload() => _bytes.ToArray();
    public static GoldSectorTriggerPosition Create(ushort sector, int x, int y, byte surface)
    {
        var bytes = new byte[Size];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, sector);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), x);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), y);
        bytes[12] = surface;
        return new(bytes);
    }
    internal GoldSectorTriggerPosition WithSector(ushort sector)
    {
        var bytes = ToPayload(); BinaryPrimitives.WriteUInt16LittleEndian(bytes, sector); return new(bytes);
    }
    public static GoldSectorTriggerPosition FromPayload(ReadOnlySpan<byte> bytes) => bytes.Length == Size
        ? new(bytes.ToArray()) : throw new InvalidDataException("Sector trigger position requires 16 bytes.");
}
