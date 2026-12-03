using System.Collections.Frozen;
using System.Numerics;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.Core.World.Stairs;

namespace Sacred.World.Objects;

public sealed class WorldObjectScriptIndex
{
    // Sacred.exe's world-coordinate conversion scale (native constant at 0x890DC0).
    private const float WorldUnitsPerTile = 53.66563034057617f;
    private static readonly IReadOnlyList<WorldObjectScriptPlacement> EmptyPlacements = Array.Empty<WorldObjectScriptPlacement>();
    private readonly FrozenDictionary<SectorCoord, IReadOnlyList<WorldObjectScriptPlacement>> _bySector;
    private readonly FrozenDictionary<SectorCoord, IReadOnlyList<WorldObjectScriptPlacement>> _sectorPresentations;
    private readonly FrozenDictionary<string, WorldObjectScriptPlacement> _namedPlacements;
    public static WorldObjectScriptIndex Empty { get; } = new([], []);
    public int Count { get; }
    public IReadOnlyList<WorldObjectScriptPlacement> Placements { get; }
    internal IReadOnlyList<WorldObjectScriptPlacement> SectorPresentations { get; }
    public IReadOnlyDictionary<uint, WorldDoorDefinition> Doors { get; }
    public IEnumerable<WorldDoorDefinition> InitialDoors => Doors.Values.Concat(
        SectorPresentations.Where(placement => placement.Door is not null).Select(placement => placement.Door!))
        .DistinctBy(door => door.Id);

    private WorldObjectScriptIndex(IReadOnlyList<WorldObjectScriptPlacement> placements,
        IReadOnlyList<WorldObjectScriptPlacement> sectorPresentations)
    {
        Placements = placements.ToArray();
        Doors = Placements.Where(p => p.Door is not null).Select(p => p.Door!)
            .DistinctBy(d => d.Id).ToFrozenDictionary(d => d.Id);
        Count = Placements.Count;
        SectorPresentations = ShareDoorTriggers(Placements, sectorPresentations);
        _bySector = GroupPlacements(Placements);
        _sectorPresentations = GroupPlacements(SectorPresentations);
        _namedPlacements = Placements.Concat(SectorPresentations).Where(p => !string.IsNullOrEmpty(p.ScriptName))
            .DistinctBy(p => p.ScriptName!, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(p => p.ScriptName!, StringComparer.OrdinalIgnoreCase);
    }

    public static WorldObjectScriptIndex Load(
        IEnumerable<WorldObjectScriptSource> sources,
        IEnumerable<ItemsPakEntry> items)
    {
        var byType = items.ToDictionary(item => item.ItemIndex);
        var placements = new List<WorldObjectScriptPlacement>();
        var sectorPresentations = new List<WorldObjectScriptPlacement>();
        var sourceData = sources.Select(source => (Source: source,
            Commands: source.SectorCommands ?? SacredCompiledScriptReader.Read(File.ReadAllBytes(source.ScriptPath)).ToArray())).ToArray();
        var startup = sourceData.Where(data => data.Source.SectorCommands is null && Path.GetFileName(data.Source.ScriptPath)
                .Equals("StartCode.bin", StringComparison.OrdinalIgnoreCase))
            .SelectMany(data => data.Commands).ToArray();
        var sourceIndices = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, commands) in sourceData)
        {
            if (!sourceIndices.TryGetValue(source.ScriptPath, out var sourceIndex))
            {
                sourceIndex = (uint)sourceIndices.Count;
                sourceIndices.Add(source.ScriptPath, sourceIndex);
            }
            var positionsByName = SacredDefPosPosition.ReadMany(File.ReadAllBytes(source.DefPosPath))
                .ToDictionary(position => position.Name, StringComparer.OrdinalIgnoreCase);
            var doors = new WorldDoorScriptReader(commands, sourceIndex * 0x04000000u, startup);
            var destination = source.SectorCommands is null ? placements : sectorPresentations;
            foreach (var command in commands)
            {
                if (source.SectorCommands is not null && command.Opcode == SacredScriptCreateCreature.Opcode)
                {
                    if (WorldCreatureScriptPlacementReader.Read(command, sourceIndex * 0x04000000u, byType, positionsByName) is { } creature)
                        destination.Add(creature with { NpcOverheads = source.ReadNpcOverheads?.Invoke(command) });
                    continue;
                }
                if (!SacredScriptCreateObjectReader.TryReadLiteralPlacement(command, out var creation) ||
                    creation.TypeId > ushort.MaxValue || !byType.TryGetValue((ushort)creation.TypeId, out var item) ||
                    (source.SectorCommands is null
                        ? item.ModelDesc.Category is not (SacredItemCategory.Container or SacredItemCategory.Door)
                        : !item.ModelDesc.GraphicType.HasFlag(SacredItemGraphicType.Model) || string.IsNullOrWhiteSpace(item.ModelName)))
                    continue;
                var position = creation.TilePosition ?? (creation.WorldPosition is { } worldCoordinates
                    ? new SacredScriptPosition(SacredWorldCoordinates.WorldToTile(worldCoordinates.X),
                        SacredWorldCoordinates.WorldToTile(worldCoordinates.Y), worldCoordinates.Z) : (SacredScriptPosition?)null) ??
                    (creation.SymbolicTilePosition is { } name && positionsByName.TryGetValue(name, out var resolved) && resolved.Radius <= 0
                        ? new SacredScriptPosition(resolved.X, resolved.Y, resolved.SurfaceLevel)
                        : (SacredScriptPosition?)null);
                if (position is null)
                    continue;
                var precisePosition = creation.WorldPosition is { } world
                    ? new Vector2(world.X / WorldUnitsPerTile, world.Y / WorldUnitsPerTile)
                    : (Vector2?)null;
                destination.Add(new WorldObjectScriptPlacement(
                    sourceIndex * 0x04000000u + (uint)command.FileOffset,
                    creation.TypeId, position.Value.X, position.Value.Y, position.Value.Z)
                    {
                        PreciseWorldPosition = precisePosition,
                        FacingDegrees = creation.FacingDegrees,
                        ScriptName = creation.Name,
                        UseCallback = creation.UseScript,
                        Door = item.ModelDesc.Category == SacredItemCategory.Door
                            ? doors.Resolve(creation, command.FileOffset) : null
                    });
            }
        }
        var result = new WorldObjectScriptIndex(placements, sectorPresentations);
        var doorCount = placements.Count(placement =>
            byType.TryGetValue((ushort)placement.TypeId, out var item) &&
            item.ModelDesc.Category == SacredItemCategory.Door);
        Console.WriteLine(
            $"Interactive world objects loaded: {result.Count:N0} placements from {sourceIndices.Count} scripts " +
            $"({doorCount:N0} doors; {result.Doors.Values.Count(d => d.Locked)} locked, " +
            $"{result.Doors.Values.Count(d => d.InitiallyOpen)} initially open). " +
            $"Found {sectorPresentations.Count:N0} authored object and creature model placements.");
        return result;
    }

    public IReadOnlyList<WorldObjectScriptPlacement> GetPlacements(SectorCoord sector) => _bySector.GetValueOrDefault(sector, EmptyPlacements);
    public WorldObjectScriptPlacement? FindNamedPlacement(string name) =>
        _namedPlacements.TryGetValue(name, out var placement) ? placement : null;
    internal IReadOnlyList<WorldObjectScriptPlacement> GetSectorPresentations(SectorCoord sector) =>
        _sectorPresentations.GetValueOrDefault(sector, EmptyPlacements);

    private static WorldObjectScriptPlacement[] ShareDoorTriggers(IReadOnlyList<WorldObjectScriptPlacement> placements,
        IReadOnlyList<WorldObjectScriptPlacement> sectorPresentations)
    {
        // Gold ships copies of the same door commands in SGF and sector scripts.
        // File offsets differ, but a duplicate model and footprint share one trigger.
        var authoredDoors = placements.Where(placement => placement.Door?.TriggerName is not null).ToLookup(PlacementKey);
        var aliases = new Dictionary<uint, WorldDoorDefinition>();
        foreach (var placement in sectorPresentations)
        {
            if (placement.Door is not { TriggerName: { } name } door || aliases.ContainsKey(door.Id)) continue;
            foreach (var candidate in authoredDoors[PlacementKey(placement)])
            {
                var authored = candidate.Door!;
                if (!string.Equals(authored.TriggerName, name, StringComparison.OrdinalIgnoreCase) ||
                    !authored.BlockingCells.ToHashSet().SetEquals(door.BlockingCells)) continue;
                aliases.Add(door.Id, authored);
                break;
            }
        }
        return sectorPresentations.Select(placement => placement.Door is { } door && aliases.TryGetValue(door.Id, out var authored)
            ? placement with { Door = authored }
            : placement).ToArray();

        static (uint Type, int X, int Y, int Z, Vector2? Pivot) PlacementKey(WorldObjectScriptPlacement placement) =>
            (placement.TypeId, placement.WorldX, placement.WorldY, placement.WorldZ, placement.PreciseWorldPosition);
    }

    private static FrozenDictionary<SectorCoord, IReadOnlyList<WorldObjectScriptPlacement>> GroupPlacements(
        IEnumerable<WorldObjectScriptPlacement> placements) =>
        placements.GroupBy(p => new SectorCoord((int)MathF.Floor(p.WorldX / Sector.TileCount), (int)MathF.Floor(p.WorldY / Sector.TileCount)))
            .ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<WorldObjectScriptPlacement>)g.ToArray());
}

public readonly record struct WorldObjectScriptPlacement(uint ScriptOffset, uint TypeId, int WorldX, int WorldY, int WorldZ)
{
    /// <summary>Exact visual pivot from a world operand or the native creature tile conversion.</summary>
    public Vector2? PreciseWorldPosition { get; init; }

    /// <summary>Instance facing override from compiled operand 0x03.</summary>
    public ushort? FacingDegrees { get; init; }

    public WorldDoorDefinition? Door { get; init; }
    public IReadOnlyList<uint>? EquipmentTypes { get; init; }
    public ushort? CreatureLevel { get; init; }
    public ushort? CreatureAssignedLevel { get; init; }
    public int CreatureAggression { get; init; } = -1;
    public uint CreatureBehavior { get; init; }
    public string? ScriptName { get; init; }
    public string? DeathCallback { get; init; }
    public string? UseCallback { get; init; }
    public SacredAuthoredNpcOverheads? NpcOverheads { get; init; }

    public bool UsesTileCellPosition => !PreciseWorldPosition.HasValue;
}

public readonly record struct WorldObjectScriptSource(string ScriptPath, string DefPosPath)
{
    public IReadOnlyList<SacredScriptCommand>? SectorCommands { get; init; }
    public Func<SacredScriptCommand, SacredAuthoredNpcOverheads?>? ReadNpcOverheads { get; init; }
}
