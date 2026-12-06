using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Sacred.Core.GameBin.Scripts;

namespace Sacred.Assets.GameBin;

/// <summary>Inspects CreateObj instructions without resolving runtime state or allocating objects.</summary>
public static class SacredScriptCreateObjectReader
{
    public static bool TryRead(SacredScriptCommand command,
        [NotNullWhen(true)] out SacredScriptCreateObject? creation, out string? diagnostic)
        => TryRead(command, null, out creation, out diagnostic);

    /// <summary>Decodes complete inspection operands, optionally resolving named tile positions from DefPos.</summary>
    public static bool TryRead(SacredScriptCommand command,
        IReadOnlyDictionary<string, SacredScriptPosition>? definitions,
        [NotNullWhen(true)] out SacredScriptCreateObject? creation, out string? diagnostic)
        => TryReadCore(command, definitions, placementPrefix: false, out creation, out diagnostic);

    /// <summary>Recovers the leading placement operands before a script-specific suffix.</summary>
    public static bool TryReadLiteralPlacement(SacredScriptCommand command,
        [NotNullWhen(true)] out SacredScriptCreateObject? creation)
        => TryReadCore(command, null, placementPrefix: true, out creation, out _);

    private static bool TryReadCore(SacredScriptCommand command,
        IReadOnlyDictionary<string, SacredScriptPosition>? definitions, bool placementPrefix,
        [NotNullWhen(true)] out SacredScriptCreateObject? creation, out string? diagnostic)
    {
        creation = null;
        diagnostic = null;
        if (!command.HasValidLength()) return Fail("Invalid instruction header.", out diagnostic);
        if (command.Opcode != SacredScriptCommandHeaderLayout.CreateObjectOpcode)
            return Fail("Not a create-object instruction.", out diagnostic);

        string? name = null, secondaryName = null, triggerReference = null, symbolicTilePosition = null;
        uint? typeId = null;
        SacredScriptPosition? tile = null, world = null;
        short? height = null;
        ushort? facingDegrees = null;
        var data = command.Bytes.Span;
        var offset = SacredScriptCommandHeaderLayout.SerializedSize;
        while (offset < data.Length)
        {
            var tag = (SacredScriptArgumentKind)data[offset];
            var payload = data[(offset + 1)..];
            if (payload.Length < MinimumPayloadLength(tag, placementPrefix))
            {
                if (placementPrefix) break;
                return Truncated(offset, out diagnostic);
            }

            switch (tag)
            {
                case SacredScriptArgumentKind.NullTerminatedString:
                case SacredScriptArgumentKind.ObjectReference:
                    var end = payload.IndexOf((byte)0);
                    if (end < 0) return Fail($"Unterminated string at +0x{offset:X}.", out diagnostic);
                    var text = Encoding.Latin1.GetString(payload[..end]);
                    if (tag == SacredScriptArgumentKind.ObjectReference) triggerReference = text;
                    else if (string.IsNullOrEmpty(name)) name = text;
                    else secondaryName = text;
                    offset += end + 2;
                    break;
                case SacredScriptArgumentKind.TypeId:
                    typeId = BinaryPrimitives.ReadUInt32LittleEndian(payload);
                    offset += SacredScriptTypeArgumentLayout.SerializedSize;
                    break;
                case SacredScriptArgumentKind.Facing:
                    facingDegrees = BinaryPrimitives.ReadUInt16LittleEndian(payload);
                    offset += SacredScriptFacingArgumentLayout.SerializedSize;
                    break;
                case SacredScriptArgumentKind.HeightOffset when !placementPrefix:
                    height = BinaryPrimitives.ReadInt16LittleEndian(payload);
                    offset += SacredScriptHeightArgumentLayout.SerializedSize;
                    break;
                case SacredScriptArgumentKind.TilePosition:
                case SacredScriptArgumentKind.WorldPosition:
                    var x = BinaryPrimitives.ReadInt32LittleEndian(payload);
                    if (tag == SacredScriptArgumentKind.TilePosition && x == SacredScriptSymbolicPositionArgumentLayout.SymbolicSentinel)
                    {
                        var nameBytes = payload[(SacredScriptSymbolicPositionArgumentLayout.NameOffset - 1)..];
                        var nameLength = nameBytes.IndexOf((byte)0);
                        if (nameLength < 0)
                            return Fail($"Unterminated symbolic tile position at +0x{offset:X}.", out diagnostic);
                        symbolicTilePosition = Encoding.Latin1.GetString(nameBytes[..nameLength]);
                        if (definitions is not null)
                        {
                            if (!definitions.TryGetValue(symbolicTilePosition, out var resolved))
                                return Fail($"Unresolved tile position '{symbolicTilePosition}'.", out diagnostic);
                            tile = resolved;
                        }
                        offset += SacredScriptSymbolicPositionArgumentLayout.PrefixSize + nameLength + 1;
                        break;
                    }
                    if (payload.Length < SacredScriptPositionArgumentLayout.SerializedSize - 1)
                        return Truncated(offset, out diagnostic);
                    var position = ReadLiteralPosition(x, data[offset..]);
                    if (tag == SacredScriptArgumentKind.TilePosition) tile = position;
                    else world = position;
                    offset += SacredScriptPositionArgumentLayout.SerializedSize;
                    break;
                default:
                    if (!placementPrefix)
                        return Fail($"Unsupported operand 0x{(byte)tag:X2} at +0x{offset:X}.", out diagnostic);
                    offset = data.Length;
                    break;
            }
        }

        if (!typeId.HasValue) return Fail("No literal type identifier.", out diagnostic);
        if (tile is null && world is null)
        {
            if (placementPrefix && symbolicTilePosition is null) return false;
            if (!placementPrefix && symbolicTilePosition is not null)
                return Fail("Symbolic tile position requires a DefPos resolver.", out diagnostic);
        }
        creation = new SacredScriptCreateObject(name, typeId.Value, tile, world, height, symbolicTilePosition, facingDegrees, triggerReference)
        {
            SecondaryName = secondaryName
        };
        return true;
    }

    private static int MinimumPayloadLength(SacredScriptArgumentKind tag, bool placementPrefix) => tag switch
    {
        SacredScriptArgumentKind.TypeId => SacredScriptTypeArgumentLayout.SerializedSize - 1,
        SacredScriptArgumentKind.Facing => SacredScriptFacingArgumentLayout.SerializedSize - 1,
        SacredScriptArgumentKind.HeightOffset when !placementPrefix => SacredScriptHeightArgumentLayout.SerializedSize - 1,
        // The placement-prefix reader recognizes a position only with a full literal-width lookahead.
        SacredScriptArgumentKind.TilePosition or SacredScriptArgumentKind.WorldPosition =>
            placementPrefix ? SacredScriptPositionArgumentLayout.SerializedSize - 1 : sizeof(int),
        _ => 0
    };

    private static SacredScriptPosition ReadLiteralPosition(int x, ReadOnlySpan<byte> operand) =>
        new(x, BinaryPrimitives.ReadInt32LittleEndian(operand[SacredScriptPositionArgumentLayout.YOffset..]),
            BinaryPrimitives.ReadInt32LittleEndian(operand[SacredScriptPositionArgumentLayout.ZOffset..]));

    private static bool Truncated(int offset, out string? diagnostic) =>
        Fail($"Truncated operand at +0x{offset:X}.", out diagnostic);

    private static bool Fail(string message, out string? diagnostic)
    {
        diagnostic = message;
        return false;
    }
}
