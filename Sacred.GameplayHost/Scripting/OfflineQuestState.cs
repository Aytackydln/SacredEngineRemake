using Sacred.Core.World.Sector;
using Sacred.Core.World.Stairs;
using Sacred.World.Objects;

namespace Sacred.GameplayHost.Scripting;

internal sealed class OfflineQuestState(WorldScriptQuests quests)
{
    public WorldScriptQuests Quests { get; } = quests;
    public WorldScriptVariables Variables { get; } = new();
    public Dictionary<string, SacredDefPosPosition> Positions { get; } = new(WorldScriptNameComparer.Instance);
    public Dictionary<uint, OfflineQuestSpawn> Spawns { get; } = [];
    public Dictionary<int, string> Targets { get; } = [];
    public HashSet<uint> Retired { get; } = [];
    public Dictionary<uint, (bool Open, bool Locked)> DoorChanges { get; } = [];

    public OfflineQuestState Copy()
    {
        var copy = new OfflineQuestState(Quests.Copy());
        copy.Variables.Import(Variables.Records);
        foreach (var (name, value) in Positions) copy.Positions.Add(name, value);
        foreach (var (reference, spawn) in Spawns) copy.Spawns.Add(reference, spawn);
        foreach (var (quest, target) in Targets) copy.Targets.Add(quest, target);
        copy.Retired.UnionWith(Retired);
        return copy;
    }
}

internal sealed record OfflineQuestSpawn(WorldObjectScriptPlacement Placement, int? Quest)
{
    public uint Reference => 0x80000000u | Placement.ScriptOffset;
    public SectorCoord Sector => new(Placement.WorldX / Sacred.Core.World.Sector.Sector.TileCount,
        Placement.WorldY / Sacred.Core.World.Sector.Sector.TileCount);
}
