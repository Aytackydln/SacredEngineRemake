using Sacred.Assets.Executable;
using Sacred.Assets.GameBin;
using Sacred.Core.Runtime;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Gold FillRegion's ordered, bandwidth-filtered candidate rows.</summary>
public sealed class WorldPopulationWeights
{
    private readonly IReadOnlyList<SacredScriptPopulationType> _rows;
    public int Total { get; }
    public int Count => _rows.Count;
    internal uint FirstType => _rows[0].Type;
    public bool CanSelect => Total > 1;

    public WorldPopulationWeights(IReadOnlyList<SacredScriptPopulationType> rows,
        SacredPopulationDefinitions? exclusions = null)
    {
        _rows = exclusions is null ? rows : rows.Where(row => !exclusions.Excluded(row.Type)).ToArray();
        var total = 0;
        // Native signed 32-bit sum at 0x47D129. The gate at 0x47D17E
        // returns for totals of zero or one, even when rows remain.
        foreach (var row in _rows)
            total = unchecked(total + row.Weight);
        Total = total;
    }

    public SacredScriptPopulationType? Draw(SacredRandomSequence random)
    {
        if (!CanSelect) return null;
        return SelectIndex(random.Next()) is { } index ? _rows[index] : null;
    }

    public int? SelectIndex(int randomValue)
    {
        if (!CanSelect) return null;
        var draw = randomValue % Total;
        var cumulative = 0;
        for (var index = 0; index < _rows.Count; index++)
        {
            cumulative = unchecked(cumulative + _rows[index].Weight);
            // Gold 0x47D56F gives an exact boundary to the earlier row.
            if (draw <= cumulative) return index;
        }
        return null;
    }
}
