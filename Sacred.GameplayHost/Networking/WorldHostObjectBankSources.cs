using System.Buffers.Binary;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>Object-linked rows whose targets belong to the same initial upload.</summary>
internal static class WorldHostObjectBankSources
{
    internal static WorldHostBankSource PrepareCallbacks(WorldScriptExecutionContext execution, ISet<uint> published)
    {
        var callbacks = execution.ObjectCallbacks.Records.Where(row => published.Contains(row.ObjectReference)).ToArray();
        return new("published object callbacks", GoldObjectScriptCallbackCodec.BankOpcode, GoldObjectScriptCallbackCodec.BankSection,
            (uint)callbacks.Length, callbacks.SelectMany(row => row.ToPayload()).ToArray(), null);
    }

    internal static WorldHostBankSource PrepareNames(GoldScriptResourceReplica resources, WorldScriptTriggerRegistry triggers,
        IReadOnlySet<uint> published, WorldHostBankSource bindings)
    {
        var boundResources = new HashSet<uint>();
        var bindingBytes = bindings.Bytes.Span;
        for (var offset = 0; offset < bindingBytes.Length; offset += 2 * sizeof(uint))
            boundResources.Add(BinaryPrimitives.ReadUInt32LittleEndian(bindingBytes[offset..]));

        var names = new List<byte[]>(resources.Names.Count);
        // SetTrigger and LRes reservation append to this same vector during execution.
        foreach (var row in resources.Names)
        {
            if (row.TriggerReference is not (0 or uint.MaxValue))
            {
                if (!triggers.Records.TryGetValue(row.TriggerReference, out var trigger) || trigger.Reference != row.TriggerReference)
                    throw new InvalidDataException($"Script name '{row.Name}' has no generated trigger slot {row.TriggerReference}.");
                var referent = published.Contains(trigger.Referent) ? trigger.Referent : 0;
                names.Add(row.ToNormalizedBankPayload(referent));
            }
            else if (row.TriggerReference == 0 && row.Name.StartsWith(GoldScriptResourceLayout.LocalResourcePrefix, StringComparison.OrdinalIgnoreCase) &&
                boundResources.Contains(row.ResourceId))
                names.Add(row.ToNormalizedBankPayload(row.ResourceId));
        }
        return new("published script names", GoldWorldBankLayout.Bank2Opcode, GoldScriptResourceLayout.NameBankSection,
            (uint)names.Count, names.SelectMany(row => row).ToArray(), null);
    }

    internal static WorldHostBankSource PrepareBindings(GoldScriptResourceReplica resources, ISet<uint> published)
    {
        // Gold snapshots this map before sector-entry objects are sent.
        const int stride = 2 * sizeof(uint);
        var bindings = resources.ObjectBindings.Where(pair => published.Contains(pair.Value)).OrderBy(pair => pair.Key).ToArray();
        var bytes = new byte[checked(bindings.Length * stride)];
        for (var index = 0; index < bindings.Length; index++)
        {
            var row = bytes.AsSpan(index * stride, stride);
            BinaryPrimitives.WriteUInt32LittleEndian(row, bindings[index].Key);
            BinaryPrimitives.WriteUInt32LittleEndian(row[sizeof(uint)..], bindings[index].Value);
        }
        return new("published script resources", GoldWorldBankLayout.Bank3Opcode, GoldScriptResourceLayout.BindingBankSection,
            (uint)bindings.Length, bytes, null);
    }

    internal static GoldMessage[] RetainUnbankedPublications(IReadOnlyList<GoldMessage> messages, GoldWorldBankSnapshot names,
        GoldWorldBankSnapshot triggers)
    {
        var links = names.Sections[GoldScriptResourceLayout.NameBankSection].Records
            .Select(row => GoldScriptNameRecord.FromPayload(row.Data))
            .Where(row => row.TriggerReference is not (0 or uint.MaxValue) && row.ResourceId != 0)
            .ToDictionary(row => row.Name, row => row.ResourceId, WorldScriptNameComparer.Instance);
        var slots = triggers.Sections[GoldWorldBankLayout.RuntimeTriggerBankSection].Records;
        // Gold initializes these links through the startup banks. Replaying SetTrigger
        // after the bank replaces its existing slot and clears the published referent.
        return messages.Where(message =>
        {
            // The initial position vector and cell map already include all executed Init patches.
            if (message.Opcode == GoldTriggerPatchCodec.Opcode) return false;
            if (message.Opcode == GoldWorldTriggerCodec.CreateOpcode)
            {
                var reference = GoldWorldTriggerCodec.Decode(message).Reference;
                return reference >= slots.Count || GoldWorldTriggerState.FromPayload(slots[(int)reference].Data).Reference != reference;
            }
            if (message.Opcode == GoldScriptResourceLayout.RegisterNameOpcode)
            {
                var registration = GoldScriptResourceCodec.Decode(message);
                return !links.TryGetValue(registration.Name, out var referent) || referent != registration.ResourceId;
            }
            return true;
        }).ToArray();
    }
}
