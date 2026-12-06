using Sacred.Assets.Executable;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Scripting;

namespace Sacred.GameplayHost.Networking;

/// <summary>Shares the native terrain scan and reservation preview between host and participant.</summary>
internal sealed class WorldAmbientPopulationScan(SacredAmbientPopulationDefinitions definitions,
    SacredSectorIndex index, SacredSectorGrid grid)
{
    public (int Creatures, uint RandomState) Preview(WorldScriptSectorEnvironment environment, SacredRandomSequence random,
        Func<int, int, SacredAmbientTile?> tile, Action<uint, int, int> validate)
    {
        var preview = new SacredRandomSequence(random.State);
        var count = Execute(environment, preview, tile, (type, x, y) =>
        {
            validate(type, x, y);
            // The constructor and EnterSector orientation each consume two draws.
            for (var draw = 0; draw < 4; draw++) _ = preview.Next();
        });
        return (count, preview.State);
    }

    public int Execute(WorldScriptSectorEnvironment environment, SacredRandomSequence random,
        Func<int, int, SacredAmbientTile?> tile, Action<uint, int, int> create)
    {
        var scan = new WorldAmbientPopulationGenerator(definitions, random, tile, GroundFog, create);
        var value = environment.Value;
        scan.Execute(environment.Coordinate, value.Region, value.LiquidStyleA, value.LiquidStyleB);
        return scan.Created;
    }

    private bool GroundFog(int x, int y) => index.TryGetSector(grid.GetSector(x, y), out var source) &&
        source.Environment.HasValidWeather(SectorWeatherKind.GroundFog);
}
