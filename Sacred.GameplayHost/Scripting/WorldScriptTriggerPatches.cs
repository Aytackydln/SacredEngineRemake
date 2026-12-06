using System.Collections.ObjectModel;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Script-side trigger patch mappings and the ordered positions retained for tile marks.</summary>
internal sealed class WorldScriptTriggerPatches
{
    private readonly SacredSectorGrid? _sectors;
    private readonly Dictionary<uint, uint> _mappings = [];
    private readonly List<(ushort Sector, SacredScriptPosition Position)> _positions = [];
    private readonly HashSet<SacredScriptPosition> _knownPositions = [];

    public WorldScriptTriggerPatches(SacredSectorGrid? sectors)
    {
        _sectors = sectors;
        Mappings = new ReadOnlyDictionary<uint, uint>(_mappings);
        Positions = _positions.AsReadOnly();
    }

    public IReadOnlyDictionary<uint, uint> Mappings { get; }
    public IReadOnlyList<(ushort Sector, SacredScriptPosition Position)> Positions { get; }

    public void Apply(SacredScriptTriggerPatch patch, Func<string, uint?> find, Action<SacredScriptPosition>? markTile)
    {
        if (_sectors is null) throw new InvalidDataException("TriggerPatch requires the authored KEYX sector lookup.");
        var reference = find(patch.Name) ?? throw new InvalidDataException($"Unresolved trigger '{patch.Name}'.");
        foreach (var cell in patch.Cells)
        {
            var key = SacredWorldTriggerPatchKey.Pack(cell.X, cell.Y, cell.Z);
            if (_mappings.TryGetValue(key, out var current) && current == reference) return;
            _mappings[key] = reference;

            // The mapping uses the full surface operand. The ordered position vector stores its low byte.
            var position = cell with { Z = unchecked((byte)cell.Z) };
            if (!_knownPositions.Add(position)) return;
            _positions.Add((unchecked((ushort)_sectors.GetSector(cell.X, cell.Y)), position));
            markTile?.Invoke(cell);
        }
    }
}
