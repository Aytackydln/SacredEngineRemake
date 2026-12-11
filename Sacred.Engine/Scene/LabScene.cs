using System.Numerics;

namespace Sacred.Engine.Scene;

internal sealed record LabScene(
    string Name,
    Vector2 StartPosition,
    string? CharacterName = null,
    ushort? CombatArt = null,
    string? ActionName = null,
    uint[]? Equipment = null,
    int ResistanceMask = 0,
    LabBenchmark? Benchmark = null)
{
    public Vector2? ResolutionCircleCenter { get; init; }

    public static readonly LabScene Bellevue = new("Bellevue", new Vector2(3376.5f, 2610.5f))
        { ResolutionCircleCenter = new(3372.5f, 2610.5f) };
    public static readonly LabScene SilverCreek = new("Silver Creek forest", new Vector2(3127.5f, 2817.5f))
        { ResolutionCircleCenter = new(3130.328f, 2820.328f) };
    public static readonly LabScene StartZoneCellar = new("Start-zone cellar", new Vector2(2117, 5729))
        { ResolutionCircleCenter = new(2117, 5731.5f) };
    public static readonly LabScene HdrBellevue =
        new("Bellevue - Seraphim", Bellevue.StartPosition, "Seraphim HDR Bellevue", 15, "Cast Celestial Light");
    public static readonly LabScene HdrSilverCreek =
        new("Silver Creek - Vampiress", SilverCreek.StartPosition, "Vampiress D", 1022, "Transform / revert");
    public static readonly LabScene HdrKhoradNur =
        new("Khorad-Nur - Vampiress", new Vector2(3649, 3629), "Vampiress D", 1022, "Transform / revert");
    public static readonly LabScene HdrIcecreek =
        new("Icecreek Pass - Seraphim", new Vector2(1450, 1729), "Seraphim HDR Icecreek", 17,
            "Cast Rotating Blades of Light");
    public static readonly LabScene HdrWorldKhoradNurEntrance = new("Khorad-Nur entrance", new(3185, 1152));
    public static readonly LabScene HdrWorldKhoradNur = new("Khorad-Nur", new(4501, 989));
    public static readonly LabScene HdrWorldTyrFasul = new("Tyr-Fasul Dragon Treasure", new(1047, 3506));
    public static readonly LabScene HdrWorldBraverockInn = new("Braverock inn", new(5089, 600));
    public static readonly LabScene GlowSeraphim =
        new("Seraphim - Magic", Bellevue.StartPosition, "Seraphim",
            Equipment: [1203, 2305, 2157, 3390, 2902, 2149, 4779, 7262, 7469, 3372, 2158, 3107], ResistanceMask: 4);
    public static readonly LabScene GlowDwarf =
        new("Dwarf - Physical", Bellevue.StartPosition, "Dwarf",
            Equipment: [1200, 2300, 3777, 7730, 7727, 7721, 7102, 7723, 7912, 4891, 4895, 7717, 7736, 7722, 7715],
            ResistanceMask: 1);
    public static readonly LabScene GlowDaemon =
        new("Daemon - Fire", Bellevue.StartPosition, "Daemon",
            Equipment: [3185, 7753, 1222, 1225, 1218, 1221, 1220, 7784, 4876, 4905, 4906, 4908, 1224, 1223, 1219],
            ResistanceMask: 2);
    public static readonly LabScene GlowDarkElf =
        new("Dark Elf - Poison", Bellevue.StartPosition, "Dark Elf",
            Equipment: [2011, 1739, 1301, 3305, 3276, 3966, 2908, 4700, 7323, 7314, 4873, 7302, 3288, 3299, 3282],
            ResistanceMask: 8);
    public static readonly LabScene GlowGladiator =
        new("Gladiator - Physical", Bellevue.StartPosition, "Gladiator",
            Equipment: [2136, 2111, 3268, 2119, 3330, 4051, 2989, 7915, 4871, 7263, 3336, 3342, 4061],
            ResistanceMask: 1);
    public static readonly LabScene GlowBattleMage =
        new("Battle Mage - Fire", Bellevue.StartPosition, "Battle Mage",
            Equipment: [1316, 3140, 1315, 3350, 3977, 1314, 7916, 4767, 7315, 7322, 7350, 7352, 3275, 3362, 3213],
            ResistanceMask: 2);
    public static readonly LabScene GlowVampiress =
        new("Vampiress - Magic", Bellevue.StartPosition, "Vampiress D",
            Equipment: [1213, 1871, 3272, 3414, 3395, 3990, 2942, 7918, 7250, 7295, 7325, 7251, 3401, 3273, 3423],
            ResistanceMask: 4);
    public static readonly LabScene GlowWoodElf =
        new("Wood Elf - Poison", Bellevue.StartPosition, "Wood Elf",
            Equipment: [1310, 1714, 1309, 3311, 7907, 1308, 4724, 7605, 7389, 7273, 7324, 7601, 3318, 3326, 3316],
            ResistanceMask: 8);

    public static readonly LabScene[] HdrScenes = [HdrBellevue, HdrSilverCreek, HdrKhoradNur, HdrIcecreek];
    public static readonly LabScene[] HdrWorldScenes =
        [HdrWorldKhoradNurEntrance, HdrWorldKhoradNur, HdrWorldTyrFasul, HdrWorldBraverockInn];
    public static readonly LabScene[] ResolutionScenes = [Bellevue, SilverCreek, StartZoneCellar];
    public static readonly LabScene[] ResistanceScenes =
        [GlowSeraphim, GlowVampiress, GlowDwarf, GlowGladiator, GlowDaemon, GlowBattleMage, GlowDarkElf, GlowWoodElf];

    public static readonly LabScene[] ParticleBenchmarks =
    [
        HdrBellevue with { Name = "Bellevue - Celestial Light", Benchmark = new(LabBenchmarkKind.ParticleQuality) },
        HdrIcecreek with { Name = "Icecreek Pass - Rotating Blades", Benchmark = new(LabBenchmarkKind.ParticleQuality) }
    ];

    public static readonly LabScene[] CrowdBenchmarks =
    [
        new("Bellevue", Bellevue.StartPosition, "Gladiator",
            Benchmark: new(LabBenchmarkKind.CrowdedTown,
                [new(3386.5f, 2610.5f), new(3386.5f, 2617.5f), new(3376.5f, 2617.5f), Bellevue.StartPosition], 32)),
        new("Braverock Castle", new(2443.5f, 1979.5f), "Gladiator",
            Benchmark: new(LabBenchmarkKind.CrowdedTown, [new(2454.5f, 1979.5f), new(2454.5f, 1986.5f), new(2443.5f, 1986.5f), new(2443.5f, 1979.5f)], 64))
    ];

    public static readonly LabScene[] StreamingBenchmarks =
    [
        new("Bellevue South Road", new(3376, 2680), "Gladiator", Benchmark: new(LabBenchmarkKind.WorldStreaming,
            [new(3376, 2700), new(3376, 2730), new(3376, 2760), new(3376, 2780)])),
        new("Bravewall sector crossing", new(2828.95f, 2055.26f), "Gladiator", Benchmark: new(LabBenchmarkKind.WorldStreaming,
            [new(2848, 2055), new(2880, 2055), new(2912, 2055), new(2912, 2080), new(2912, 2112)]))
    ];

    public static readonly LabScene[] EquipmentBenchmarks =
    [
        HdrBellevue with { CombatArt = null, ActionName = null,
            Benchmark = new(LabBenchmarkKind.EquipmentSwap, AlternateEquipment: [3073, 4010, 1840, 4017, 4082, 4083, 4079, 4084]) },
        HdrSilverCreek with { CombatArt = null, ActionName = null,
            Benchmark = new(LabBenchmarkKind.EquipmentSwap, AlternateEquipment: [7219, 4030, 4031, 4032, 4033, 4034, 7541]) }
    ];

    public static readonly LabScene[] TeleportBenchmarks =
    [
        new("Start-zone cellar entry", new(3232.5f, 2851.5f), "Gladiator",
            Benchmark: new(LabBenchmarkKind.Teleport, Transition: "MPStart1_rein", Campaign: "NetScript")),
        new("Northeast Bellevue portal", new(3360.5f, 2484.5f), "Gladiator",
            Benchmark: new(LabBenchmarkKind.Teleport, Transition: "rg1_gate_1"))
    ];
}
