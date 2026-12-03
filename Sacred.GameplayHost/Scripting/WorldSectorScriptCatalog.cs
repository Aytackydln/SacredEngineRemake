using System.Globalization;
using Sacred.Assets.GameBin;
using Sacred.Core.World.Sector;

namespace Sacred.GameplayHost.Scripting;

internal static class WorldSectorScriptCatalog
{
    public static string Name(SectorCoord sector, bool initialize) => string.Create(CultureInfo.InvariantCulture,
        $"Sector{sector.X}{sector.Y:D3}{(initialize ? "Init" : "Enter")}");

    public static int Find(IReadOnlyList<SacredScriptFunction> functions, string name)
    {
        for (var index = 0; index < functions.Count; index++)
            if (WorldScriptNameComparer.Instance.Equals(functions[index].Name, name)) return index;
        return -1;
    }

    public static bool TryRead(SacredScriptFunction function, out SectorCoord sector, out bool initialize)
    {
        sector = default;
        initialize = function.Name.EndsWith("Init", StringComparison.OrdinalIgnoreCase);
        if (function.Deleted != 0 || function.Quest >= 0 ||
            !function.Name.StartsWith("Sector", StringComparison.OrdinalIgnoreCase) ||
            (!initialize && !function.Name.EndsWith("Enter", StringComparison.OrdinalIgnoreCase))) return false;
        var length = function.Name.Length - 6 - (initialize ? 4 : 5);
        if (length <= 3) return false;
        var coordinates = function.Name.AsSpan(6, length);
        if (coordinates.ContainsAnyExceptInRange('0', '9') ||
            !int.TryParse(coordinates[..^3], NumberStyles.None, CultureInfo.InvariantCulture, out var x) ||
            !int.TryParse(coordinates[^3..], NumberStyles.None, CultureInfo.InvariantCulture, out var y)) return false;
        sector = new(x, y);
        return true;
    }
}
