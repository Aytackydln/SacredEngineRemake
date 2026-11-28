using Sacred.Core.GameBin.Scripts;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Compose only established source producers from retained execution.
/// Pending sources are explicit; no full header, missing empty section or upload
/// is manufactured. Required callback/sector effects still precede final banks.</summary>
internal static class WorldHostBankSourcePreparation
{
    public static IReadOnlyList<WorldHostBankSource> Prepare(WorldHostStartupState startup, GoldWorldRegionTable? completedRegions)
    {
        var context = startup.Execution;
        if (!context.StartupCompleted || context.IsInvalidated)
            throw new InvalidOperationException("Bank sources require completed valid startup on its current lifetime.");
        var sources = new List<WorldHostBankSource>();
        var journal = context.Quests?.Journal;
        Add("startup parameters", GoldWorldBankLayout.Bank1Opcode, null, 1, context.StartupParameters.ToBankBlock);
        Add("regional replacement block", GoldWorldBankLayout.Bank1Opcode, null, 1, context.WriteRegionReplacementBankBlock);
        Add("quest journal", GoldWorldBankLayout.Bank1Opcode, 0, (uint)(journal?.Count ?? 0), () =>
        {
            var records = journal ?? throw new InvalidDataException("Quest journal producer is absent.");
            return Enumerable.Range(0, records.Count).SelectMany(records.GetWireRecord).ToArray();
        });
        Add("mercenary placements", GoldWorldBankLayout.Bank1Opcode, GoldWorldBankLayout.MercenaryPlacementBankSection,
            (uint)(startup.MercenaryPlacements.Length / SacredMercenaryPlacementLayout.Size), startup.MercenaryPlacements.ToArray);
        Add("script variables", GoldWorldBankLayout.Bank1Opcode, 3, (uint)context.Variables.Records.Count,
            () => context.Variables.Records.SelectMany(record => record.ToPayload()).ToArray());
        Add("trigger patch positions", GoldWorldBankLayout.Bank1Opcode, GoldSectorTriggerPosition.BankSection,
            (uint)startup.Triggers.PendingPositions.Count, () => startup.Triggers.PendingPositions.SelectMany(row =>
                GoldSectorTriggerPosition.Create(row.Sector, row.Position.X, row.Position.Y, checked((byte)row.Position.Z)).ToPayload()).ToArray());
        Add("script regions", GoldWorldBankLayout.Bank1Opcode, 5,
            (uint)(context.ScriptRegions?.Records.Count ?? 0), () =>
                (context.ScriptRegions ?? throw new InvalidDataException("Script-region producer is absent.")).WriteBankSection().Bytes);
        Add("runtime triggers", GoldWorldBankLayout.Bank1Opcode, 6, startup.Triggers.Count,
            completedRegions is null ? startup.Triggers.WriteBankSection : startup.Triggers.WriteInitialHostBankSection);
        var callbacks = context.WriteMovementCallbackBankSection();
        Add("movement callbacks", GoldWorldBankLayout.Bank2Opcode, 0, callbacks.Count, () => callbacks.Bytes);
        Add("movement trigger names", GoldWorldBankLayout.Bank2Opcode, 1, (uint)context.Triggers.Count, () =>
        {
            // SetBaseTrigger appends the name before routing the rectangle.
            var names = new byte[checked(context.Triggers.Count * GoldWorldBankLayout.NameSize)];
            for (var index = 0; index < context.Triggers.Count; index++)
            {
                var name = context.Triggers[index].NameBytes;
                if (name.Length >= GoldWorldBankLayout.NameSize)
                    throw new InvalidDataException("Movement trigger name must fit its native 128-byte field.");
                name.CopyTo(names.AsSpan(index * GoldWorldBankLayout.NameSize));
            }
            return names;
        });
        Add("script position definitions", GoldWorldBankLayout.Bank2Opcode, 5,
            (uint)context.Definitions.Records.Count, () => context.Definitions.Records.SelectMany(row => row.ToPayload()).ToArray());
        Add("script quest definitions", GoldWorldBankLayout.Bank3Opcode, 1,
            (uint)(context.Quests?.Count ?? 0), () =>
                (context.Quests ?? throw new InvalidDataException("Quest producer is absent.")).WriteBankSection(context));
        Add("trigger cell patches", GoldWorldBankLayout.Bank3Opcode, GoldWorldBankLayout.TriggerPatchMapBankSection,
            (uint)startup.Triggers.Patches.Count, () =>
            {
                foreach (var reference in startup.Triggers.Patches.Values)
                    if (!startup.Triggers.Records.TryGetValue(reference, out var trigger) || trigger.Reference != reference)
                        throw new InvalidDataException($"Initial trigger-cell map has no generated trigger slot {reference}.");
                return WorldScriptTriggerPatchBank.Write(startup.Triggers.Patches);
            });
        Add("normalized dialog associations", GoldWorldBankLayout.Bank3Opcode, GoldWorldBankLayout.DialogAssociationBankSection,
            (uint)context.DialogAssociations.Records.Count, context.DialogAssociations.WriteNormalizedBankSection);
        if (startup.SectorRestoreSource is { } restoration)
            Add("deferred sector containers", GoldWorldBankLayout.Bank3Opcode, GoldSectorObjectRestoreLayout.BankSection,
                (uint)restoration.Count, restoration.WriteBankSection);
        Add("pending mouseovers", GoldWorldBankLayout.Bank3Opcode, GoldSectorScriptPatch.BankSection,
            (uint)(context.Mouseovers?.Pending.Count ?? 0), () =>
                (context.Mouseovers ?? throw new InvalidDataException("Mouseover producer is absent.")).Pending
                    .SelectMany(patch => patch.ToPayload()).ToArray());
        Add("dialog registrations", GoldWorldBankLayout.Bank4Opcode, SacredScriptDialogLayout.BankSection,
            (uint)context.Registrations.Count, () => context.Registrations.WriteBankSection(context.Functions));
        Add("map markers", GoldWorldBankLayout.Bank4Opcode, GoldScriptSpatialLayout.MapIconBankSection,
            (uint)(context.MapIcons?.Records.Count ?? 0), () =>
                (context.MapIcons ?? throw new InvalidDataException("Map marker producer is absent.")).Records
                    .SelectMany(marker => marker.ToPayload()).ToArray());
        Add("actual quest indices", GoldWorldBankLayout.Bank4Opcode, GoldActualQuestsLayout.BankSection, GoldActualQuestsLayout.Size,
            () => (journal ?? throw new InvalidDataException("Quest journal producer is absent.")).GetIndices());
        if (completedRegions is null)
            sources.Add(new("region singleton final flags", GoldWorldBankLayout.Bank1Opcode, null, GoldWorldRegionTableLayout.Count,
                ReadOnlyMemory<byte>.Empty, "Waiting for completed region entry and all initial sector instructions."));
        else
            Add("region singleton final flags", GoldWorldBankLayout.Bank1Opcode, null, GoldWorldRegionTableLayout.Count, completedRegions.ToPayload);
        return sources.AsReadOnly();

        void Add(string name, ushort bank, int? section, uint count, Func<byte[]> write)
        {
            try { sources.Add(new(name, bank, section, count, write(), null)); }
            catch (InvalidDataException error) { sources.Add(new(name, bank, section, count, ReadOnlyMemory<byte>.Empty, error.Message)); }
        }
    }
}
