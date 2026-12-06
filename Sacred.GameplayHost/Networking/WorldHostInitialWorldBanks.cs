using System.Buffers.Binary;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

internal static class WorldHostInitialWorldBanks
{
    public static GoldWorldBankSnapshot[] Prepare(IReadOnlyList<WorldHostBankSource> sources,
        WorldScriptTriggerRegistry triggers, IReadOnlySet<uint> publishedRefs)
    {
        var globals = WorldHostBank1Globals.Write(sources);
        var triggerSource = sources.Single(source => source.Bank == GoldWorldBankLayout.Bank1Opcode &&
            source.Section == GoldWorldBankLayout.RuntimeTriggerBankSection).RequireComplete();
        var triggerBytes = triggerSource.Bytes.ToArray();
        // Authored referents are static IDs. A dynamic trigger keeps its real slot
        // and state, with a referent only when that object enters the upload.
        foreach (var (slot, state) in triggers.Records)
            if (slot >= triggers.AuthoredTableBound && state.Referent != 0 && !publishedRefs.Contains(state.Referent))
                (state with { Referent = 0 }).ToPayload().CopyTo(triggerBytes, checked((int)slot * SacredWorldTriggerLayout.SerializedSize));
        var worldTriggers = triggerSource with { Bytes = triggerBytes };
        return
        [
            Compose(GoldWorldBankLayout.Bank2Opcode, [], [0, 1, GoldObjectScriptCallbackCodec.BankSection, GoldScriptResourceLayout.NameBankSection, 5]),
            Compose(GoldWorldBankLayout.Bank4Opcode, [],
                [SacredScriptDialogLayout.BankSection, GoldScriptSpatialLayout.MapIconBankSection, GoldActualQuestsLayout.BankSection]),
            Compose(GoldWorldBankLayout.Bank3Opcode, [], [1, GoldWorldBankLayout.TriggerPatchMapBankSection, GoldWorldBankLayout.DialogAssociationBankSection,
                GoldSectorObjectRestoreLayout.BankSection, GoldSectorScriptPatch.BankSection, GoldScriptResourceLayout.BindingBankSection]),
            Compose(GoldWorldBankLayout.Bank1Opcode, globals,
                [0, GoldWorldBankLayout.MercenaryPlacementBankSection, 3, GoldSectorTriggerPosition.BankSection, 5], worldTriggers)
        ];

        GoldWorldBankSnapshot Compose(ushort opcode, byte[] fixedData, int[] sections, params WorldHostBankSource[] additional)
        {
            var selected = sections.Select(index => sources.Single(source => source.Bank == opcode && source.Section == index).RequireComplete())
                .Concat(additional).OrderBy(source => source.Section).ToArray();
            var bytes = new byte[checked(GoldWorldBankLayout.HeaderSize + fixedData.Length + selected.Sum(source => source.Bytes.Length))];
            fixedData.CopyTo(bytes, GoldWorldBankLayout.HeaderSize);
            var offset = GoldWorldBankLayout.HeaderSize + fixedData.Length;
            foreach (var source in selected)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(source.Section!.Value * sizeof(uint)), source.Count);
                source.Bytes.Span.CopyTo(bytes.AsSpan(offset));
                offset += source.Bytes.Length;
            }
            return GoldWorldBankSnapshot.FromPayload(opcode, bytes);
        }
    }
}
