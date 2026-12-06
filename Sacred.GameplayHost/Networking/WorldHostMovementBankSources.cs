using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

internal static class WorldHostMovementBankSources
{
    public static WorldHostBankSource[] Prepare(WorldScriptExecutionContext context)
    {
        const ushort bank = GoldWorldBankLayout.Bank2Opcode;
        var callbacks = context.WriteMovementCallbackBankSection();
        return
        [
            WorldHostBankSource.Capture("movement callbacks", bank, 0, callbacks.Count, () => callbacks.Bytes),
            WorldHostBankSource.Capture("movement trigger names", bank, 1, (uint)context.Triggers.Count,
                () => WriteMovementTriggerNames(context)),
            WorldHostBankSource.Capture("script position definitions", bank, 5, (uint)context.Definitions.Records.Count,
                () => context.Definitions.Records.SelectMany(row => row.ToPayload()).ToArray())
        ];
    }

    private static byte[] WriteMovementTriggerNames(WorldScriptExecutionContext context)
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
    }
}
