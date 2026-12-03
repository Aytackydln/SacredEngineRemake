using System;
using System.Collections.Generic;
using System.Numerics;
using Sacred.Inventory.Actors;
using Sacred.UI.Hud;

namespace Sacred.UI.CombatArts;

/// <summary>Gold's authored spell-tab slots in page coordinates (cUI_SpellTab, 0x6C2F80).</summary>
public static class CombatArtPanelLayout
{
    public static IReadOnlyList<CombatArtPanelSlot> GetSlots(SacredGameActor actor) => actor.CharacterClass switch
    {
        SacredCharacterClass.Seraphim => Seraphim,
        SacredCharacterClass.Gladiator => Gladiator,
        SacredCharacterClass.BattleMage => BattleMage,
        SacredCharacterClass.DarkElf => DarkElf,
        SacredCharacterClass.WoodElf => WoodElf,
        SacredCharacterClass.Vampiress => actor.Progression.Template?.ItemType == 7 ? Vampire : Vampiress,
        SacredCharacterClass.Dwarf => Dwarf,
        SacredCharacterClass.Daemon => Daemon,
        _ => throw new ArgumentOutOfRangeException(nameof(actor))
    };

    public static ushort? HitTest(SacredGameActor actor, Vector2 local)
    {
        foreach (var slot in GetSlots(actor))
            if (slot.Bounds.Contains(local)) return slot.Code;
        return null;
    }

    private static readonly CombatArtPanelSlot[] Seraphim =
    [
        new(21, 44, 20), new(1019, 116, 20), new(20, 188, 20), new(19, 20, 100),
        new(17, 116, 100), new(18, 212, 100), new(15, 44, 180), new(13, 116, 180),
        new(22, 188, 180), new(1070, 364, 20), new(1071, 436, 20), new(1072, 508, 20),
        new(1020, 340, 100), new(1054, 436, 100), new(1017, 532, 100), new(1069, 388, 180),
        new(1018, 484, 180),
    ];

    private static readonly CombatArtPanelSlot[] Gladiator =
    [
        new(1003, 16, 16), new(1013, 16, 96), new(1012, 16, 176), new(1010, 108, 96),
        new(1014, 192, 16), new(1015, 192, 96), new(1016, 192, 176), new(1058, 352, 128),
        new(1059, 444, 160), new(1057, 536, 128), new(1060, 444, 80),
    ];

    private static readonly CombatArtPanelSlot[] BattleMage =
    [
        new(5, 8, 20), new(24, 60, 70), new(23, 8, 120), new(11, 60, 170),
        new(2, 136, 20), new(25, 188, 70), new(16, 136, 120), new(26, 188, 170),
        new(28, 264, 20), new(29, 316, 70), new(1, 264, 120), new(33, 316, 170),
        new(27, 392, 20), new(34, 444, 70), new(35, 392, 120), new(4, 444, 170),
        new(7, 520, 20), new(30, 572, 70), new(31, 520, 120), new(32, 572, 170),
    ];

    private static readonly CombatArtPanelSlot[] DarkElf =
    [
        new(1042, 32, 16), new(1043, 32, 96), new(1044, 32, 176), new(1045, 96, 16),
        new(1046, 124, 96), new(1068, 160, 176), new(1065, 176, 16), new(1066, 204, 96),
        new(1067, 240, 176), new(1051, 464, 16), new(1052, 428, 96), new(1053, 400, 176),
        new(1048, 544, 16), new(1049, 508, 96), new(1047, 480, 176), new(1050, 548, 176),
    ];

    private static readonly CombatArtPanelSlot[] WoodElf =
    [
        new(1006, 16, 44), new(36, 16, 124), new(1007, 94, 92), new(38, 94, 172),
        new(1008, 172, 92), new(39, 172, 172), new(1004, 250, 60), new(40, 250, 140),
        new(1005, 328, 44), new(41, 328, 124), new(1061, 406, 28), new(42, 406, 108),
        new(1062, 484, 28), new(37, 484, 108), new(1063, 562, 44), new(3, 562, 124),
    ];

    private static readonly CombatArtPanelSlot[] Vampiress =
    [
        new(1022, 72, 16), new(1024, 152, 16), new(1026, 20, 64), new(1028, 200, 64),
        new(1073, 112, 96), new(1074, 36, 136), new(1075, 186, 136), new(1076, 112, 176),
        new(1030, 424, 16), new(1031, 504, 16), new(1032, 372, 64), new(1033, 552, 64),
        new(1034, 464, 96), new(1035, 388, 136), new(1036, 538, 136), new(1037, 464, 176),
    ];

    private static readonly CombatArtPanelSlot[] Vampire =
    [
        new(1023, 72, 16), new(1025, 152, 16), new(1027, 20, 64), new(1029, 200, 64),
        new(1038, 112, 96), new(1039, 36, 136), new(1040, 186, 136), new(1041, 112, 176),
        new(1030, 424, 16), new(1031, 504, 16), new(1032, 372, 64), new(1033, 552, 64),
        new(1034, 464, 96), new(1035, 388, 136), new(1036, 538, 136), new(1037, 464, 176),
    ];

    private static readonly CombatArtPanelSlot[] Dwarf =
    [
        new(1089, 30, 20), new(1083, 116, 20), new(1084, 196, 20), new(1078, 30, 100),
        new(1079, 116, 100), new(1080, 30, 180), new(1082, 116, 180), new(55, 398, 20),
        new(58, 484, 20), new(59, 564, 20), new(56, 484, 100), new(57, 564, 100),
        new(1085, 398, 180), new(1086, 484, 180), new(1087, 564, 180),
    ];

    private static readonly CombatArtPanelSlot[] Daemon =
    [
        new(67, 40, 104), new(60, 112, 74), new(66, 184, 48), new(62, 256, 34),
        new(65, 328, 54), new(63, 400, 60), new(64, 472, 34), new(1097, 136, 146),
        new(1100, 208, 162), new(1098, 280, 170), new(1099, 352, 162), new(1094, 424, 146),
    ];
}

public readonly record struct CombatArtPanelSlot(ushort Code, int X, int Y)
{
    public HudRectangle Bounds => new(new Vector2(X, Y), new Vector2(64));
}
