using System.Runtime.InteropServices;
using Sacred.Core.Binary;

namespace Sacred.Core.World.Sector;

/// <summary>
/// Native cSectorEnvironment, embedded at KEYX +0x1E9. Gold 0x6384D8 copies
/// the same 0x100-byte block as the demo. Reserved regions remain uninterpreted.
/// </summary>
[StructLayout(LayoutKind.Explicit, Pack = 1, Size = SerializedSize)]
public readonly struct SectorEnvironmentLayout
{
    public const int SerializedSize = 0x100;

    [FieldOffset(0x00)] public readonly SectorEnvironmentSections Sections;
    [FieldOffset(0x04)] public readonly SectorEntryMask WeatherValid;
    [FieldOffset(0x05)] public readonly SectorWeatherEntries Weather;
    [FieldOffset(0x75)] public readonly SectorEntryMask AnimalsValid;
    [FieldOffset(0x76)] public readonly SectorSpawnEntries Animals;
    [FieldOffset(0x96)] public readonly ushort AnimalMinCount;
    [FieldOffset(0x98)] public readonly ushort AnimalMaxCount;
    /// <summary>Last FillRegion performance-clock time in milliseconds (low UInt32).
    /// Gold 0x47CC23 divides by 1000 to choose its timer threshold; 0x47CCC3 updates it.</summary>
    [FieldOffset(0x9A)] public readonly uint PopulationTimestampMilliseconds;
    [FieldOffset(0x9E), BinaryUnknown] public readonly WorldBytes16 Reserved9E;
    [FieldOffset(0xAE)] public readonly SectorEntryMask MonstersValid;
    [FieldOffset(0xAF)] public readonly SectorSpawnEntries Monsters;
    [FieldOffset(0xCF)] public readonly ushort MonsterMinCount;
    /// <summary>Also overwritten by script opcode 100's first integer (Gold 0x4A9715).</summary>
    [FieldOffset(0xD1)] public readonly ushort MonsterMaxCount;
    /// <summary>Also overwritten by script opcode 100's second integer (Gold 0x4A970E).</summary>
    [FieldOffset(0xD3)] public readonly ushort MonsterMinLevel;
    /// <summary>Also overwritten by script opcode 100's third integer (Gold 0x4A971C).
    /// Gold SetLevel 0x565451 adds this nonzero word to the difficulty maximum
    /// before applying actor-specific cap rules; this is not an absolute level cap.
    /// CreateObj 487C23/487C2D skips sector level adjustments AND its runtime
    /// level addition when this maximum is zero.</summary>
    [FieldOffset(0xD5)] public readonly ushort MonsterMaxLevel;
    /// <summary>Native region01: raw region number, read by Gold 0x622D50.
    /// Gold 0x602250 maps this through a signed-byte table to a separate script-region number.
    /// The raw number indexes the 256-row global region flag table.
    /// Stored at KEYX record +0x2C0 (environment +0xD7).</summary>
    [FieldOffset(0xD7)] public readonly byte Region;
    [FieldOffset(0xD8), BinaryUnknown] public readonly WorldBytes23 ReservedD8;
    [FieldOffset(0xEF)] public readonly uint MusicId;
    /// <summary>Native osSoundProfile.</summary>
    [FieldOffset(0xF3)] public readonly uint SoundProfileId;
    [FieldOffset(0xF7)] public readonly byte LiquidStyleA;
    [FieldOffset(0xF8)] public readonly byte LiquidStyleB;
    [FieldOffset(0xF9), BinaryUnknown] public readonly WorldBytes7 ReservedF9;

    public bool HasValidWeather(SectorWeatherKind kind)
    {
        for (var index = 0; index < 4; index++)
            if (((byte)WeatherValid & 1 << index) != 0 && Weather[index].Type == kind) return true;
        return false;
    }
}
