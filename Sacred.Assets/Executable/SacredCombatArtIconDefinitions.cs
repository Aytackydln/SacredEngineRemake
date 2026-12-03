using System.Runtime.InteropServices;
using Sacred.Core.CombatArts;

namespace Sacred.Assets.Executable;

/// <summary>Gold's Combat Arts icon selectors, available in the wrapped executable's data.</summary>
public static class SacredCombatArtIconDefinitions
{
    public static IReadOnlyDictionary<ushort, SacredCombatArtIconDefinition> Read(ReadOnlySpan<byte> image)
    {
        const int moveCount = 94;
        const int magicCount = 70;
        const int nameOffset = 12;
        ReadOnlySpan<byte> firstName = "GUI_MOVE_RUNDUM.TGA\0"u8;
        var offset = 0;
        while (image[offset..].IndexOf(firstName) is var relative && relative >= 0)
        {
            var firstMove = offset + relative - nameOffset;
            offset += relative + 1;
            var firstMagic = firstMove + moveCount * SacredSpellDefinitionLayout.Size + SacredMagicDefinitionLayout.Size;
            if (firstMove < SacredSpellDefinitionLayout.Size ||
                image.Length - firstMagic < magicCount * SacredMagicDefinitionLayout.Size ||
                !image[(firstMove - SacredSpellDefinitionLayout.Size + nameOffset)..].StartsWith("INVALID.TGA\0"u8) ||
                !image[(firstMove + SacredSpellDefinitionLayout.Size + nameOffset)..].StartsWith("GUI_MOVE_HARDHIT.TGA\0"u8) ||
                !image[(firstMove + moveCount * SacredSpellDefinitionLayout.Size + nameOffset)..].StartsWith("INVALID.TGA\0"u8) ||
                !image[(firstMagic + nameOffset)..].StartsWith("GUI_SPELL_PHASEN.TGA\0"u8))
                continue;

            var icons = new Dictionary<ushort, SacredCombatArtIconDefinition>();
            foreach (var move in MemoryMarshal.Cast<byte, SacredSpellDefinitionLayout>(
                image.Slice(firstMove, moveCount * SacredSpellDefinitionLayout.Size)))
                icons.TryAdd(move.Code, new(move.DisabledIconSelector, move.EnabledIconSelector));
            foreach (var magic in MemoryMarshal.Cast<byte, SacredMagicDefinitionLayout>(
                image.Slice(firstMagic, magicCount * SacredMagicDefinitionLayout.Size)))
                icons[magic.Code] = new(magic.DisabledIconSelector, magic.EnabledIconSelector);
            return icons;
        }
        return new Dictionary<ushort, SacredCombatArtIconDefinition>();
    }
}

public readonly record struct SacredCombatArtIconDefinition(uint Disabled, uint Enabled);
