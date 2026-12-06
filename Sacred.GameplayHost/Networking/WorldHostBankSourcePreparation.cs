using Sacred.Core.GameBin.Scripts;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Collects bank sources and their blockers from the current host execution.</summary>
internal static class WorldHostBankSourcePreparation
{
    public static IReadOnlyList<WorldHostBankSource> Prepare(WorldHostStartupState startup, GoldWorldRegionTable? completedRegions)
    {
        var context = startup.Execution;
        if (!context.StartupCompleted || context.IsInvalidated)
            throw new InvalidOperationException("Bank sources require completed valid startup on its current lifetime.");
        var journal = context.Quests?.Journal;
        return Array.AsReadOnly<WorldHostBankSource>(
        [
            WorldHostBank1Globals.PrepareStartupParameters(context),
            WorldHostBank1Globals.PrepareRegionReplacement(context),
            WorldHostBankSource.Capture("quest journal", GoldWorldBankLayout.Bank1Opcode, 0, (uint)(journal?.Count ?? 0), () =>
            {
                var records = journal ?? throw new InvalidDataException("Quest journal producer is absent.");
                return Enumerable.Range(0, records.Count).SelectMany(records.GetWireRecord).ToArray();
            }),
            ..PrepareBank1Sections(startup, completedRegions is not null),
            ..WorldHostMovementBankSources.Prepare(context),
            ..PrepareBank3Sections(startup),
            ..PrepareBank4Sections(context, journal),
            WorldHostBank1Globals.PrepareFinalRegionFlags(completedRegions)
        ]);
    }

    private static WorldHostBankSource[] PrepareBank1Sections(WorldHostStartupState startup, bool regionsCompleted)
    {
        const ushort bank = GoldWorldBankLayout.Bank1Opcode;
        var context = startup.Execution;
        return
        [
            WorldHostBankSource.Capture("mercenary placements", bank, GoldWorldBankLayout.MercenaryPlacementBankSection,
                (uint)(startup.MercenaryPlacements.Length / SacredMercenaryPlacementLayout.Size), startup.MercenaryPlacements.ToArray),
            WorldHostBankSource.Capture("script variables", bank, 3, (uint)context.Variables.Records.Count,
                () => context.Variables.Records.SelectMany(record => record.ToPayload()).ToArray()),
            WorldHostBankSource.Capture("trigger patch positions", bank, GoldSectorTriggerPosition.BankSection,
                (uint)startup.Triggers.PendingPositions.Count, () => startup.Triggers.PendingPositions.SelectMany(row =>
                    GoldSectorTriggerPosition.Create(row.Sector, row.Position.X, row.Position.Y, checked((byte)row.Position.Z)).ToPayload()).ToArray()),
            WorldHostBankSource.Capture("script regions", bank, 5, (uint)(context.ScriptRegions?.Records.Count ?? 0), () =>
                (context.ScriptRegions ?? throw new InvalidDataException("Script-region producer is absent.")).WriteBankSection().Bytes),
            WorldHostBankSource.Capture("runtime triggers", bank, GoldWorldBankLayout.RuntimeTriggerBankSection, startup.Triggers.Count,
                regionsCompleted ? startup.Triggers.WriteInitialHostBankSection : startup.Triggers.WriteBankSection)
        ];
    }

    private static List<WorldHostBankSource> PrepareBank3Sections(WorldHostStartupState startup)
    {
        const ushort bank = GoldWorldBankLayout.Bank3Opcode;
        var context = startup.Execution;
        var sources = new List<WorldHostBankSource>();
        sources.Add(WorldHostBankSource.Capture("script quest definitions", bank, 1,
            (uint)(context.Quests?.Count ?? 0), () =>
                (context.Quests ?? throw new InvalidDataException("Quest producer is absent.")).WriteBankSection(context)));
        sources.Add(WorldHostBankSource.Capture("trigger cell patches", bank, GoldWorldBankLayout.TriggerPatchMapBankSection,
            (uint)startup.Triggers.Patches.Count, () =>
            {
                foreach (var reference in startup.Triggers.Patches.Values)
                    if (!startup.Triggers.Records.TryGetValue(reference, out var trigger) || trigger.Reference != reference)
                        throw new InvalidDataException($"Initial trigger-cell map has no generated trigger slot {reference}.");
                return WorldScriptTriggerPatchBank.Write(startup.Triggers.Patches);
            }));
        sources.Add(WorldHostBankSource.Capture("normalized dialog associations", bank, GoldWorldBankLayout.DialogAssociationBankSection,
            (uint)context.DialogAssociations.Records.Count, context.DialogAssociations.WriteNormalizedBankSection));
        if (startup.SectorRestoreSource is { } restoration)
            sources.Add(WorldHostBankSource.Capture("deferred sector containers", bank, GoldSectorObjectRestoreLayout.BankSection,
                (uint)restoration.Count, restoration.WriteBankSection));
        sources.Add(WorldHostBankSource.Capture("pending mouseovers", bank, GoldSectorScriptPatch.BankSection,
            (uint)(context.Mouseovers?.Pending.Count ?? 0), () =>
                (context.Mouseovers ?? throw new InvalidDataException("Mouseover producer is absent.")).Pending
                    .SelectMany(patch => patch.ToPayload()).ToArray()));
        return sources;
    }

    private static WorldHostBankSource[] PrepareBank4Sections(WorldScriptExecutionContext context, WorldScriptQuestJournal? journal)
    {
        const ushort bank = GoldWorldBankLayout.Bank4Opcode;
        return
        [
            WorldHostBankSource.Capture("dialog registrations", bank, SacredScriptDialogLayout.BankSection,
                (uint)context.Registrations.Count, () => context.Registrations.WriteBankSection(context.Functions)),
            WorldHostBankSource.Capture("map markers", bank, GoldScriptSpatialLayout.MapIconBankSection,
                (uint)(context.MapIcons?.Records.Count ?? 0), () =>
                    (context.MapIcons ?? throw new InvalidDataException("Map marker producer is absent.")).Records
                        .SelectMany(marker => marker.ToPayload()).ToArray()),
            WorldHostBankSource.Capture("actual quest indices", bank, GoldActualQuestsLayout.BankSection,
                GoldActualQuestsLayout.Size,
                () => (journal ?? throw new InvalidDataException("Quest journal producer is absent.")).GetIndices())
        ];
    }
}
