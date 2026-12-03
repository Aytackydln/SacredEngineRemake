using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Sacred.Assets.Executable;

/// <summary>Gold's TypeManager creature selection dimensions at 0x428850.</summary>
public sealed class SacredCreatureSelectionDefinitions
{
    private const uint SwitchAddress = 0x428850;
    private const int SwitchLength = 0x490;
    private const uint DefaultCase = 0x428AC7;
    private const string SwitchHash = "A71A8E70293CAAFBB4FE781291DA771A21420F8DB66ECEE6B10F24AD536EBEFB";

    public readonly record struct Dimensions(int HalfWidth, int Height, int Offset)
    {
        public static Dimensions Default { get; } = new(20, 170, 0);
    }

    private readonly Dictionary<uint, Dimensions> _overrides = [];
    private readonly Dimensions _default;

    private SacredCreatureSelectionDefinitions(byte[] code)
    {
        _default = ReadCase(DefaultCase);
        // The range starts and counts come from the dispatch instructions.
        AddTable(-(sbyte)Byte(0x42889C), Word(0x42889F) + 1, 0x428B2C, 0x428AF4);
        AddTable(-Word(0x428964), Byte(0x42896A) + 1, 0, 0x428BC4);
        AddTable(-Word(0x4289C5), Byte(0x4289CB) + 1, 0x428C00, 0x428BE8);
        AddTable(-Word(0x428A28), Byte(0x428A2E) + 1, 0x428C7C, 0x428C6C);
        AddTable(-Word(0x428A54), Byte(0x428A5A) + 1, 0x428CA4, 0x428C94);
        AddTable(-Word(0x428A95), Byte(0x428A9B) + 1, 0x428CC8, 0x428CBC);
        AddRange(Word(0x42886F), Word(0x42886F), 0x4289FA);
        AddRange(Word(0x428957), Word(0x428957), 0x428A13);
        AddRange(Word(0x4289BB), Word(0x4289BB), 0x4289E7);
        AddRange(Word(0x4289B0), Word(0x4289A5), 0x428A6C);
        AddRange(Word(0x428A4C), Word(0x428A45), 0x428AAD);
        AddRange(Word(0x428A8D), Word(0x428A86), 0x428AAD);
        AddRange(Word(0x428AC1), Word(0x428AC1), 0x428ADA);

        byte Byte(uint address) => code[(int)(address - SwitchAddress)];
        int Word(uint address) => BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan((int)(address - SwitchAddress)));

        Dimensions ReadCase(uint target)
        {
            var offset = 0;
            if (Byte(target) == 0xC7) // mov dword ptr [esi], offset
            {
                offset = Word(target + 2);
                target += 6;
            }
            // pop edi, followed by two immediate stores to the width and height outputs.
            return new(Word(target + 3), Word(target + 9), offset);
        }

        void AddTable(int start, int count, uint selectors, uint jumps)
        {
            for (var index = 0; index < count; index++)
            {
                var selector = selectors == 0 ? index : Byte(selectors + (uint)index);
                var target = (uint)Word(jumps + (uint)selector * 4);
                AddRange(start + index, start + index, target);
            }
        }

        void AddRange(int start, int end, uint target)
        {
            if (target == DefaultCase) return;
            var dimensions = ReadCase(target);
            for (var type = start; type <= end; type++) _overrides.Add((uint)type, dimensions);
        }
    }

    public Dimensions ForCreature(uint type) => _overrides.GetValueOrDefault(type, _default);

    public static SacredCreatureSelectionDefinitions Read(byte[] executable)
    {
        var image = new SacredNativeTypeSwitch(executable);
        var code = image.At(SwitchAddress, SwitchLength).ToArray();
        if (!MatchesGold(code))
        {
            // The Gold loader XORs each .text word with the preceding stored word.
            // Read only this routine and verify the decoded instructions and jump tables.
            var previous = BinaryPrimitives.ReadUInt32LittleEndian(image.At(SwitchAddress - 4, 4));
            for (var offset = 0; offset < code.Length; offset += 4)
            {
                var word = code.AsSpan(offset, 4);
                var stored = BinaryPrimitives.ReadUInt32LittleEndian(word);
                BinaryPrimitives.WriteUInt32LittleEndian(word, stored ^ previous);
                previous = stored;
            }
            if (!MatchesGold(code))
                throw new InvalidDataException("Original Gold creature selection switch unavailable.");
        }
        return new(code);
    }

    public static SacredCreatureSelectionDefinitions? Load(string installation)
    {
        foreach (var name in new[] { "Sacred.exe", "pureHD.exe" })
        {
            var path = Path.Combine(installation, name);
            if (!File.Exists(path)) continue;
            try { return Read(File.ReadAllBytes(path)); }
            catch (InvalidDataException) { }
            catch (BadImageFormatException) { }
        }
        return null;
    }

    private static bool MatchesGold(byte[] code) => Convert.ToHexString(SHA256.HashData(code)) == SwitchHash;
}
