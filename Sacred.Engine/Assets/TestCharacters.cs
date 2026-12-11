using System;
using System.Collections.Generic;
using Sacred.Inventory.Actors;

namespace Sacred.Engine.Assets;

/// <summary>Known game-file examples used solely by the model-cycling developer scene.</summary>
internal static class TestCharacters
{
    // Base character descriptor rows. Conditional forms can share a resource ID.
    private const uint Seraphim = 1;
    private const uint Gladiator = 2;
    private const uint BattleMage = 3;
    private const uint DarkElf = 4;
    private const uint Vampiress = 6;
    private const uint VampiressNight = 7;
    private const uint Dwarf = 8;
    private const uint Daemon = 9;
    private const uint WoodElf = 5;

    // Equipment item ids. Keeping names here makes these intentional test fixtures, not engine rules.
    private const uint DaemonHelm = 1222, DarkElfBreastplate = 1251, SeraphimHelm = 1840;
    private const uint SeraphimGodsShield = 4017, SeraphimWings = 4010;

    private const uint SeraphimArms = 4082,
        SeraphimBoots = 4083,
        SeraphimBelt = 4079,
        SeraphimShoulder = 4084;

    private const uint BattleMageTurban = 1315, BattleMagePad = 1424;

    private const uint SeraphimSword = 3073,
        ElvenBow = 1747,
        VampireSword = 1771,
        BattleMageStaff = 1877,
        BattleMageShortStaff = 1876,
        GladSword = 1725,
        DelfPoisonBlade = 1862,
        DelfFireBlade = 1864,
        LargeTorch = 5633;

    private static readonly Dictionary<ItemSlot, uint> SeraphimItems = new()
    {
        [ItemSlot.RightHand] = SeraphimSword,
        [ItemSlot.Wings] = SeraphimWings,
        [ItemSlot.Head] = SeraphimHelm,
        [ItemSlot.LeftHand] = SeraphimGodsShield,
        [ItemSlot.Arms] = SeraphimArms,
        [ItemSlot.Feet] = SeraphimBoots,
        [ItemSlot.Belt] = SeraphimBelt,
        [ItemSlot.Shoulder] = SeraphimShoulder,
    };
    private static readonly Dictionary<ItemSlot, uint> GladiatorItems = new()
    {
        [ItemSlot.RightHand] = GladSword,
    };
    private static readonly Dictionary<ItemSlot, uint> WoodElfItems = new()
    {
        [ItemSlot.LeftHand] = ElvenBow,
    };
    private static readonly Dictionary<ItemSlot, uint> DarkElfItems = new()
    {
        [ItemSlot.Body] = DarkElfBreastplate,
        [ItemSlot.RightHand] = DelfPoisonBlade,
        [ItemSlot.LeftHand] = DelfFireBlade,
    };
    private static readonly Dictionary<ItemSlot, uint> BattleMageITems = new()
    {
        [ItemSlot.LeftHand] = BattleMageStaff,
    };
    private static readonly Dictionary<ItemSlot, uint> BattleMageITems2 = new()
    {
        [ItemSlot.Head] = BattleMageTurban,
        [ItemSlot.Body] = BattleMagePad,
        [ItemSlot.LeftHand] = BattleMageShortStaff,
    };
    private static readonly Dictionary<ItemSlot, uint> VampiressNItems = new();
    private static readonly Dictionary<ItemSlot, uint> VampiressDItems = new()
    {
        [ItemSlot.Body] = 3271,
        [ItemSlot.Head] = 3272,
        [ItemSlot.Legs] = 3273,
        [ItemSlot.Arms] = 3274,
        [ItemSlot.RightHand] = VampireSword,
    };
    private static readonly Dictionary<ItemSlot, uint> DwarfItems = new();
    private static readonly Dictionary<ItemSlot, uint> DaemonItems = new()
    {
        [ItemSlot.Head] = DaemonHelm,
        [ItemSlot.RightHand] = LargeTorch,
    };

    public static IReadOnlyList<TestCharacterDefinition> All { get; } =
    [
        new(Seraphim, SacredCharacterClass.Seraphim, "Seraphim", SeraphimItems),
        new(Gladiator, SacredCharacterClass.Gladiator, "Gladiator", GladiatorItems),
        new(WoodElf, SacredCharacterClass.WoodElf, "Wood Elf", WoodElfItems),
        new(DarkElf, SacredCharacterClass.DarkElf, "Dark Elf", DarkElfItems),
        new(BattleMage, SacredCharacterClass.BattleMage, "Battle Mage", BattleMageITems),
        new(BattleMage, SacredCharacterClass.BattleMage, "Battle Mage 2", BattleMageITems2),
        new(Vampiress, SacredCharacterClass.Vampiress, "Vampiress D", VampiressDItems),
        new(VampiressNight, SacredCharacterClass.Vampiress, "Vampiress N", VampiressNItems),
        new(Dwarf, SacredCharacterClass.Dwarf, "Dwarf", DwarfItems),
        new(Daemon, SacredCharacterClass.Daemon, "Daemon", DaemonItems),
        new(Seraphim, SacredCharacterClass.Seraphim, "Seraphim beam", new Dictionary<ItemSlot, uint>(SeraphimItems) { [ItemSlot.RightHand] = 3072 }),
        new(Daemon, SacredCharacterClass.Daemon, "Daemon small torch", new Dictionary<ItemSlot, uint>(DaemonItems) { [ItemSlot.RightHand] = 5632 }),
        new(Seraphim, SacredCharacterClass.Seraphim, "Seraphim inherited effects", new Dictionary<ItemSlot, uint>(SeraphimItems)
            { [ItemSlot.RightHand] = 1742, [ItemSlot.Wings] = 3111 }),
        new(Vampiress, SacredCharacterClass.Vampiress, "Vampiress inherited worms", new Dictionary<ItemSlot, uint>(VampiressDItems)
            { [ItemSlot.RightHand] = 7219 }),
        new(Seraphim, SacredCharacterClass.Seraphim, "Seraphim Belwen wings", new Dictionary<ItemSlot, uint>(SeraphimItems)
            { [ItemSlot.RightHand] = 3112, [ItemSlot.Wings] = 4018 }),
        new(Seraphim, SacredCharacterClass.Seraphim, "Seraphim HDR Bellevue", new Dictionary<ItemSlot, uint>
        {
            [ItemSlot.RightHand] = 1742, [ItemSlot.LeftHand] = SeraphimGodsShield,
            [ItemSlot.Head] = 4016, [ItemSlot.Body] = 4011, [ItemSlot.Arms] = 4014, [ItemSlot.Feet] = 4013,
            [ItemSlot.Belt] = 4012, [ItemSlot.Shoulder] = 4015, [ItemSlot.Wings] = 4018
        }),
        new(Seraphim, SacredCharacterClass.Seraphim, "Seraphim HDR Icecreek", new Dictionary<ItemSlot, uint>
        {
            [ItemSlot.RightHand] = 4008, [ItemSlot.LeftHand] = 4009,
            [ItemSlot.Head] = 4000, [ItemSlot.Body] = 4004, [ItemSlot.Arms] = 4001, [ItemSlot.Feet] = 4002,
            [ItemSlot.Belt] = 4005, [ItemSlot.Shoulder] = 4003, [ItemSlot.Wings] = SeraphimWings
        }),
    ];

    public static uint ResolveEntryId(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return 1;

        for (var index = 0; index < All.Count; index++)
        {
            if (string.Equals(All[index].DisplayName, displayName, StringComparison.OrdinalIgnoreCase))
                return checked((uint)index + 1);
        }

        return 1;
    }

    public static string GetDisplayName(uint entryId)
    {
        var index = checked((int)entryId - 1);
        return (uint)index < (uint)All.Count
            ? All[index].DisplayName
            : All[0].DisplayName;
    }
}

internal readonly record struct TestCharacterDefinition(
    uint BaseItemId,
    SacredCharacterClass CharacterClass,
    string DisplayName,
    IReadOnlyDictionary<ItemSlot, uint> Items);
