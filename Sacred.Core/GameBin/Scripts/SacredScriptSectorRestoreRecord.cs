using System.Buffers.Binary;
using System.Text;
using static Sacred.Core.GameBin.Scripts.SacredScriptSectorRestoreSaveLayout;

namespace Sacred.Core.GameBin.Scripts;

/// <summary>The zero-initialized CreateObj row appended at 0x486AA7. Coordinates are tiles and facing is in degrees.</summary>
public readonly record struct SacredScriptSectorRestoreRecord(uint ObjectType, int X, int Y, int Surface, uint Sector,
    int Facing, string Callback, string TriggerName)
{
    public static SacredScriptSectorRestoreRecord FromPayload(ReadOnlySpan<byte> row)
    {
        if (row.Length != RecordSize) throw new InvalidDataException("Sector restore record requires 280 bytes.");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(row[ObjectTypeOffset..]),
            BinaryPrimitives.ReadInt32LittleEndian(row[XOffset..]), BinaryPrimitives.ReadInt32LittleEndian(row[YOffset..]),
            BinaryPrimitives.ReadInt32LittleEndian(row[SurfaceOffset..]), BinaryPrimitives.ReadUInt32LittleEndian(row[SectorOffset..]),
            BinaryPrimitives.ReadInt32LittleEndian(row[FacingOffset..]), ReadName(row.Slice(CallbackOffset, NameSize)),
            ReadName(row.Slice(TriggerNameOffset, NameSize)));
    }

    public byte[] ToPayload()
    {
        var bytes = new byte[RecordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(ObjectTypeOffset), ObjectType);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(XOffset), X);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(YOffset), Y);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(SurfaceOffset), Surface);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(SectorOffset), Sector);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(FacingOffset), Facing);
        WriteName(Callback, bytes.AsSpan(CallbackOffset, NameSize));
        WriteName(TriggerName, bytes.AsSpan(TriggerNameOffset, NameSize));
        return bytes;
    }

    private static string ReadName(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        if (end < 0) throw new InvalidDataException("Sector restore name has no terminator in its field.");
        return Encoding.Latin1.GetString(field[..end]);
    }

    private static void WriteName(string name, Span<byte> field)
    {
        if (name.Length >= field.Length || name.Any(value => value is '\0' or > '\u00ff'))
            throw new InvalidDataException("Sector restore name exceeds its terminated Latin-1 field.");
        Encoding.Latin1.GetBytes(name, field);
    }
}
