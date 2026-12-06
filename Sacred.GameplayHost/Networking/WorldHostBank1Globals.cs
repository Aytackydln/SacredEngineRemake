using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Produces and assembles the three uncounted blocks in the Bank 1 globals.</summary>
internal static class WorldHostBank1Globals
{
    private const string StartupParameters = "startup parameters";
    private const string RegionReplacement = "regional replacement block";
    private const string FinalRegionFlags = "region singleton final flags";

    public static WorldHostBankSource PrepareStartupParameters(WorldScriptExecutionContext context) =>
        WorldHostBankSource.Capture(StartupParameters, GoldWorldBankLayout.Bank1Opcode, null, 1, context.StartupParameters.ToBankBlock);

    public static WorldHostBankSource PrepareRegionReplacement(WorldScriptExecutionContext context) =>
        WorldHostBankSource.Capture(RegionReplacement, GoldWorldBankLayout.Bank1Opcode, null, 1, context.WriteRegionReplacementBankBlock);

    public static WorldHostBankSource PrepareFinalRegionFlags(GoldWorldRegionTable? completedRegions) =>
        completedRegions is null
            ? new(FinalRegionFlags, GoldWorldBankLayout.Bank1Opcode, null, GoldWorldRegionTableLayout.Count,
                ReadOnlyMemory<byte>.Empty, "Waiting for completed region entry and all initial sector instructions.")
            : WorldHostBankSource.Capture(FinalRegionFlags, GoldWorldBankLayout.Bank1Opcode, null,
                GoldWorldRegionTableLayout.Count, completedRegions.ToPayload);

    public static byte[] Write(IReadOnlyList<WorldHostBankSource> sources)
    {
        var globals = new byte[GoldWorldBankGlobals.Size];
        var cursor = 0;
        foreach (var name in new[] { StartupParameters, RegionReplacement, FinalRegionFlags })
        {
            var source = sources.Single(value => value.Name == name).RequireComplete();
            source.Bytes.Span.CopyTo(globals.AsSpan(cursor));
            cursor += source.Bytes.Length;
        }
        if (cursor != globals.Length) throw new InvalidDataException("Initial world requires the complete Bank 1 globals.");
        return globals;
    }
}
