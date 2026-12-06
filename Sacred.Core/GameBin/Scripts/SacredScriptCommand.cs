using System.Buffers.Binary;

namespace Sacred.Core.GameBin.Scripts;

/// <summary>An instruction and its original bytes, including unrecognized operands.
/// The backing memory must remain unchanged while the command is in use.</summary>
public readonly record struct SacredScriptCommand(int FileOffset, ReadOnlyMemory<byte> Bytes)
{
    public ushort Opcode => BinaryPrimitives.ReadUInt16LittleEndian(Bytes.Span);

    /// <summary>Whether the original header covers the entire command buffer.</summary>
    public bool HasValidLength() => Bytes.Length >= SacredScriptCommandHeaderLayout.SerializedSize &&
        BinaryPrimitives.ReadUInt16LittleEndian(Bytes.Span[SacredScriptCommandHeaderLayout.ByteLengthOffset..]) == Bytes.Length;

    /// <summary>The bytes after the instruction header. Validate the command before decoding.</summary>
    public ReadOnlyMemory<byte> GetOperandBytes() => Bytes[SacredScriptCommandHeaderLayout.SerializedSize..];
}
