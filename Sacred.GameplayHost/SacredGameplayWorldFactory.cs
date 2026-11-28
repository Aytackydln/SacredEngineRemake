using Sacred.Assets.Paks.Items;
using Sacred.Assets.GameBin;
using Sacred.Assets.Executable;
using Sacred.Assets.World.Floor;
using Sacred.Assets.World.Static;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World.Stairs;
using Sacred.GameplayHost.Scripting;
using Sacred.World;
using Sacred.World.Objects;
using Sacred.World.Particles;
using Sacred.World.Portals;

namespace Sacred.GameplayHost;

/// <summary>Creates a world archive while keeping ownership of its game-file handles explicit.</summary>
public static class SacredGameplayWorldFactory
{
    public static SacredWorldArchive Load(string gameDirectory) => Load(gameDirectory, null);

    public static SacredWorldArchive Load(string gameDirectory, string? campaignScriptsDirectory,
        string? stairsMapPath = null, string? defPosPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var fullGameDirectory = Path.GetFullPath(gameDirectory);
        var worldDirectory = Path.Combine(fullGameDirectory, "World");
        var campaignFiles = SacredCampaignFiles.Resolve(fullGameDirectory, campaignScriptsDirectory);
        var campaign = WorldCampaignScripts.Load(campaignFiles);

        FloorPakArchive? floorPak = null;
        StaticPakArchive? staticPak = null;
        FileStream? wldxStream = null;
        try
        {
            floorPak = FloorPakArchive.Load(Path.Combine(worldDirectory, "Floor.pak"));
            staticPak = StaticPakArchive.Load(Path.Combine(worldDirectory, "Static.pak"));
            wldxStream = OpenWldx(Path.Combine(worldDirectory, "sectors.wldx"));
            var items = ItemsPakArchive.Load(Path.Combine(fullGameDirectory, "pak", "Items.pak")).ToArray();
            var portals = WorldPortalScriptIndex.Load(
                campaignFiles.DirectoryPath, items);
            var result = SacredWorldArchiveFactory.Create(
                File.ReadAllBytes(Path.Combine(worldDirectory, "sectors.keyx")),
                wldxStream,
                floorPak,
                staticPak,
                SacredStairsMap.Load(
                    stairsMapPath ?? Path.Combine(fullGameDirectory, "bin", "treppe.bin"),
                    defPosPath ?? campaignFiles.DefPosPath),
                WorldParticleScriptIndex.Load(Path.Combine(fullGameDirectory, "bin", "sgf.bin")),
                WorldObjectScriptIndex.Load(
                    FindWorldObjectScriptSources(fullGameDirectory, campaign),
                    items), portals, WorldCampaignPresentation.Create(campaign));
            Console.WriteLine($"Campaign loaded: {campaignFiles.Name}; {campaign.Functions.Count:N0} functions, " +
                $"{campaign.Positions.Count:N0} positions, {result.StairsMap.Links.Count:N0} stairs links.");
            wldxStream = null;
            floorPak = null;
            staticPak = null;
            return result;
        }
        finally
        {
            wldxStream?.Dispose();
            floorPak?.Dispose();
            staticPak?.Dispose();
        }
    }

    private static FileStream OpenWldx(string path) => new(
        path,
        FileMode.Open,
        FileAccess.Read,
        FileShare.ReadWrite,
        bufferSize: 1,
        FileOptions.Asynchronous | FileOptions.RandomAccess);

    private static IReadOnlyList<WorldObjectScriptSource> FindWorldObjectScriptSources(
        string gameDirectory, WorldCampaignScripts campaign)
    {
        var binDirectory = Path.Combine(gameDirectory, "bin");
        var files = campaign.Files;
        var startup = ReadTopLevelCommands(campaign.StartupCode, 0).ToArray();
        var callback = campaign.Functions.FirstOrDefault(function =>
            function.Deleted == 0 && WorldScriptNameComparer.Instance.Equals(function.Name, WorldScriptPostStartup.CampaignCallback));
        var campaignCommands = callback.ByteLength > 0
            ? ReadTopLevelCommands(campaign.FunctionCode.Slice(callback.Start, callback.ByteLength), callback.Start)
            : [];
        SacredCreatureScriptServiceDefinitions? services = null;
        try { services = SacredCreatureScriptServiceDefinitions.Load(gameDirectory); }
        catch (InvalidDataException) { /* Dialog markers still use the installed campaign table. */ }
        var overheads = new WorldAuthoredNpcOverheads(campaign.Dialogs, startup, campaignCommands, services);
        return [new(files.StartCodePath, files.DefPosPath),
            new(Path.Combine(binDirectory, "sgf.bin"), files.DefPosPath),
            new(files.FunctionCodePath, files.DefPosPath)
            {
                SectorCommands = ReadSectorCommands(campaign).ToArray(), ReadNpcOverheads = overheads.Read
            },
            new(files.StartCodePath, files.DefPosPath) { SectorCommands = startup, ReadNpcOverheads = overheads.Read }];
    }

    private static IEnumerable<SacredScriptCommand> ReadSectorCommands(WorldCampaignScripts campaign)
    {
        foreach (var function in campaign.Functions)
        {
            if (function.Deleted != 0 || function.Quest >= 0 || !function.Name.StartsWith("Sector", StringComparison.OrdinalIgnoreCase))
                continue;
            var suffix = function.Name.EndsWith("Enter", StringComparison.OrdinalIgnoreCase) ? 5 :
                function.Name.EndsWith("Init", StringComparison.OrdinalIgnoreCase) ? 4 : 0;
            if (suffix == 0 || function.Name.Length <= 6 + suffix ||
                function.Name.AsSpan(6, function.Name.Length - 6 - suffix).ContainsAnyExceptInRange('0', '9'))
                continue;
            foreach (var command in ReadTopLevelCommands(campaign.FunctionCode.Slice(function.Start, function.ByteLength), function.Start))
                yield return command;
        }
    }

    private static IEnumerable<SacredScriptCommand> ReadTopLevelCommands(ReadOnlyMemory<byte> code, int offset)
    {
        var depth = 0;
        foreach (var command in SacredCompiledScriptReader.Read(code))
        {
            if (command.Opcode == SacredScriptControlOpcodes.If) { depth++; continue; }
            if (command.Opcode == SacredScriptControlOpcodes.BranchEnd) { depth = Math.Max(0, depth - 1); continue; }
            if (depth != 0) continue;
            if (command.Opcode == SacredScriptControlOpcodes.Stop) break;
            yield return command with { FileOffset = offset + command.FileOffset };
        }
    }
}
