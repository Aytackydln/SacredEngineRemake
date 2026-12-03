using Sacred.Assets.GameBin;
using Sacred.Assets.Paks.Creature;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Scripting;
using Sacred.World;

namespace Sacred.GameplayHost;

internal static class WorldCampaignPopulationReader
{
    public static WorldCampaignPopulation? Read(WorldCampaignScripts campaign, string gameDirectory)
    {
        var path = Path.Combine(gameDirectory, "pak", "Creature.pak");
        if (campaign.PopulationBalance is not { } balance || !File.Exists(path)) return null;
        var sectors = new Dictionary<SectorCoord, WorldCampaignSectorPopulation>();
        var callbacks = new Dictionary<SectorCoord, (SacredScriptFunction? Init, SacredScriptFunction? Enter)>();
        foreach (var function in campaign.Functions)
        {
            if (!WorldSectorScriptCatalog.TryRead(function, out var sector, out var initialize)) continue;
            var pair = callbacks.GetValueOrDefault(sector);
            if (initialize) pair.Init ??= function;
            else pair.Enter ??= function;
            callbacks[sector] = pair;
        }
        foreach (var (sector, pair) in callbacks)
        {
            var parameters = (Count: 0, Min: 1, Max: (int)ushort.MaxValue);
            var fills = new List<WorldCampaignPopulationFill>();
            if (pair.Init is { } init) ReadCallback(init);
            if (pair.Enter is { } enter) ReadCallback(enter);
            if (fills.Count > 0) sectors.Add(sector, new(fills.AsReadOnly()));

            void ReadCallback(SacredScriptFunction function)
            {
                foreach (var command in SacredGameplayWorldFactory.ReadTopLevelCommands(
                             campaign.FunctionCode.Slice(function.Start, function.ByteLength), function.Start))
                {
                    if (WorldScriptSectorHandlers.HasLiteralMonsterParameters(command))
                        parameters = WorldScriptSectorHandlers.ReadMonsterParameters(command, operand => operand.Integer!.Value);
                    if (command.Opcode != SacredScriptPopulation.Opcode) continue;
                    var fill = SacredScriptPopulationReader.Read(command);
                    if (fill.Targets(sector) && fill.AreaDivisor > 0)
                        fills.Add(new(fill, parameters.Count, parameters.Min, parameters.Max));
                }
            }
        }
        return new(sectors, balance, CreaturePakArchive.Load(path));
    }
}
