using System.Buffers.Binary;

namespace Sacred.Assets.Executable;

/// <summary>Gold's per-creature reach switch at 0x4DBC60.</summary>
public sealed class SacredMeleeReachDefinitions
{
    private readonly Dictionary<uint, (int Unarmed, int Armed)> _reach = [];
    private readonly int _defaultReach;

    private SacredMeleeReachDefinitions(SacredNativeTypeSwitch image, uint relocation)
    {
        _defaultReach = Word(0x4DBC6A);
        for (uint type = 1; type <= 6; type++) Add(type, Jump(0x4DBE0C + (type - 1) * 4));
        AddTable(0x24, 0x13, 0x4DBE3C, 0x4DBE24);
        AddTable(0x58, 0xA7, 0x4DBE70, 0x4DBE50);
        AddTable(0x103, 0x3B, 0x4DBF30, 0x4DBF18);
        AddTable(0x14D, 0x13, 0x4DBF7C, 0x4DBF6C);
        AddTable(0x29E, 0x1D, 0x4DBF9C, 0x4DBF90);
        for (uint type = 0x20; type <= 0x22; type++) Add(type, 0x4DBDDF);
        Add(0x4A, 0x4DBD0D);
        Add(0x102, 0x4DBD76);
        Add(0x142, 0x4DBDD5);
        Add(0x167, 0x4DBDB6);

        int Word(uint address) => BinaryPrimitives.ReadInt32LittleEndian(image.At(unchecked(address + relocation), 4));
        int Jump(uint address) => unchecked(Word(address) - (int)relocation);
        void AddTable(uint start, uint extent, uint selectors, uint jumps)
        {
            var indices = image.At(unchecked(selectors + relocation), checked((int)extent + 1));
            for (var index = 0; index < indices.Length; index++) Add(start + (uint)index, Jump(jumps + indices[index] * 4u));
        }
        void Add(uint type, int target)
        {
            if (target == 0x4DBDE7) return;
            if (target == 0x4DBD5E)
            {
                var unarmed = image.At(unchecked(0x4DBD6Fu + relocation), 1)[0];
                _reach[type] = (unarmed, unarmed + image.At(unchecked(0x4DBD6Cu + relocation), 1)[0]);
                return;
            }
            var instruction = image.At(unchecked((uint)target + relocation), 8);
            var value = instruction[..4].SequenceEqual<byte>([0x89, 0x7C, 0xB4, 0x10]) ? Word(0x4DBC7E)
                : instruction[..4].SequenceEqual<byte>([0xC7, 0x44, 0xB4, 0x10]) ? Word((uint)target + 4)
                : throw new InvalidDataException($"Unknown melee reach case at 0x{target:X}.");
            _reach[type] = (value, value);
        }
    }

    public static SacredMeleeReachDefinitions Read(byte[] executable)
    {
        ReadOnlySpan<byte> signature = [0x83, 0xEC, 0x0C, 0x55, 0x8B, 0x6C, 0x24, 0x14, 0x56,
            0xB8, 0x82, 0, 0, 0, 0x57, 0x89, 0x4C, 0x24, 0x0C];
        var offset = executable.AsSpan().IndexOf(signature);
        if (offset < 0 || executable.AsSpan(offset + 1).IndexOf(signature) >= 0)
            throw new InvalidDataException("Original melee reach switch unavailable.");
        var image = new SacredNativeTypeSwitch(executable);
        return new(image, unchecked((uint)image.Address(offset) - 0x4DBC60u));
    }

    public static SacredMeleeReachDefinitions? Load(string installation)
    {
        foreach (var name in new[] { "Sacred.exe", "pureHD.exe" })
        {
            var path = Path.Combine(installation, name);
            if (!File.Exists(path)) continue;
            try { return Read(File.ReadAllBytes(path)); }
            catch (InvalidDataException) { }
        }
        return null;
    }

    public int Pair(uint attacker, bool attackerArmed, uint victim, bool victimArmed)
    {
        var first = _reach.GetValueOrDefault(attacker, (Unarmed: _defaultReach, Armed: _defaultReach));
        var second = _reach.GetValueOrDefault(victim, (Unarmed: _defaultReach, Armed: _defaultReach));
        return ((attackerArmed ? first.Armed : first.Unarmed) + (victimArmed ? second.Armed : second.Unarmed)) / 2;
    }
}
