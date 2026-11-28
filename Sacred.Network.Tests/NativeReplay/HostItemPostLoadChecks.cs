using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using Sacred.Assets.Executable;
using Sacred.Assets.GameBin.Balance;
using Sacred.Core.GameBin.Balance;
using Sacred.Core.GameBin.WeaponModifiers;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Weapon;
using Sacred.Core.Pax.Hero.Objects;
using Sacred.GameplayHost.Equipment;
using Sacred.GameplayHost.Runtime;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

internal static class HostItemPostLoadChecks
{
    public static int Run(string root)
    {
        using var fixture = Read("native-host-item-postprocessing");
        using var embedded = Read("native-host-embedded-item-postprocessing");
        using var pricing = Read("native-equipment-pricing");
        var balance = Bytes(pricing.RootElement, "balance_prefix_hex");
        var tuning = new SacredEquipmentGenerationTuning(EquipmentGenerationBalanceBinReader.Read(balance),
            EquipmentGenerationBalanceBinReader.ReadBonusCurves(balance), EquipmentNormalizationBalanceBinReader.Read(balance),
            EquipmentSocketBalanceBinReader.Read(balance), EquipmentPricingBalanceBinReader.Read(balance));
        var prices = SacredEquipmentPriceDefinitions.Read(Bytes(pricing.RootElement, "override_code_hex"));
        var checks = 0;
        foreach (var evidence in new[] { fixture.RootElement, embedded.RootElement })
        foreach (var row in evidence.GetProperty("cases").EnumerateArray())
        {
            var reference = row.GetProperty("reference").GetUInt32();
            var descriptor = new ItemsPakEntry(new((ushort)row.GetProperty("type").GetUInt32(), 0, 128, 0),
                MemoryMarshal.Read<ItemsPakEntryModelDescLayout>(Bytes(row, "descriptor_hex")), "");
            var source = SacredSavedItem.FromPayload(Bytes(row, "source_hex"), evidence.GetProperty("format_version").GetByte(),
                descriptor.ModelDesc.Category == SacredItemCategory.Weapon);
            var modifier = MemoryMarshal.Read<SacredWeaponModifierLayout>(Bytes(row, "price_rule_hex"));
            var overrides = prices.Overrides(source.ItemResource);
            var context = new SacredEquipmentPriceContext(descriptor.ModelDesc.Category, modifier.ItemId0 != 0, modifier.Modifier,
                Bytes(row, "shared_hex")[35], overrides.ClearClassRestrictions, overrides.ClearLevelAndSkillRequirements);
            var saved = WorldEquipmentSavedImport.Prepare(source, descriptor, context, tuning);
            Check(saved.CopyValues().AsSpan().SequenceEqual(Bytes(row, "reader_hex").AsSpan(0x118, 130)),
                $"native C2 ordinary reader values: type {descriptor.ItemIndex}");
            var references = new GoldObjectReferencePool(); references.Apply(GoldReferenceBatch.FromPayload(BitConverter.GetBytes(reference)));
            references.Consume([reference]);
            var factory = new WorldEquipmentInitialFactory(references, new(row.GetProperty("counter_before").GetByte()), new(), 1);
            var item = factory.RestoreAllocated(descriptor, Bytes(row, "initial_values_hex"), saved, row.GetProperty("scheduler_clock").GetDouble(), reference);
            var input = Bytes(row, "post_input_hex").AsSpan(0x118, 130).ToArray();
            input.CopyTo(item.Values, 0);
            var contexts = new Dictionary<uint, SacredEquipmentPriceContext>();
            byte[] embeddedInput = [];
            if (source.Count != 0)
            {
                Check(item.EmbeddedValues.SelectMany(record => record).SequenceEqual(Bytes(row, "records_hex")),
                    "saved embedded vector matches the native reader in order");
                embeddedInput = Bytes(row, "post_records_hex");
                item.EmbeddedValues = embeddedInput.Chunk(SacredEquipmentInstanceLayout.Size).ToArray();
                foreach (var embeddedContext in row.GetProperty("embedded_contexts").EnumerateArray())
                {
                    var resource = embeddedContext.GetProperty("resource").GetUInt32();
                    var rule = MemoryMarshal.Read<SacredWeaponModifierLayout>(Bytes(embeddedContext, "price_rule_hex"));
                    var resourceOverrides = prices.Overrides(resource);
                    contexts[resource] = new((SacredItemCategory)embeddedContext.GetProperty("category").GetByte(),
                        rule.ItemId0 != 0, rule.Modifier, embeddedContext.GetProperty("set_type").GetByte(),
                        resourceOverrides.ClearClassRestrictions, resourceOverrides.ClearLevelAndSkillRequirements);
                }
            }
            var result = WorldEquipmentSavedPostLoad.Prepare(item, context, tuning, resource => contexts[resource]);
            var native = Bytes(row, "item_hex");
            var details = $"type {descriptor.ItemIndex}, variant {row.GetProperty("variant").GetInt32()}";
            Compare(result.Values, native.AsSpan(0x118, 130).ToArray(), "native C2 main record " + details);
            if (source.Count != 0)
                Compare(result.EmbeddedValues.SelectMany(record => record).ToArray(), Bytes(row, "result_records_hex"),
                    "native C2 embedded records " + details);
            Check(item.Values.AsSpan().SequenceEqual(input), "private validation leaves current values unchanged");
            Check(item.EmbeddedValues.SelectMany(record => record).SequenceEqual(embeddedInput), "private validation leaves embedded records unchanged");
            Check(item.Node.Active && references.Available == 0 && factory.Items.Count == 1 && !item.Generated && !item.PacketReady,
                "normalization is independent of allocation, publication and actor binding");
            Check(source.ToPayload().AsSpan().SequenceEqual(Bytes(row, "source_hex")), "source file stays unchanged");
            if (source.Count != 0)
            {
                item.Values = result.Values;
                item.EmbeddedValues = result.EmbeddedValues;
                item.SavedPostLoadCompleted = true;
                item.InventoryId = row.GetProperty("inventory_id").GetUInt32();
                var serialized = WorldEquipmentSavedSerialization.Write(item, descriptor);
                Compare(serialized.ToPayload(), Bytes(row, "wire_hex"), "native 0x16E item writer " + details);
            }
        }
        return checks;
        void Compare(byte[] actual, byte[] expected, string why)
        {
            var differences = Enumerable.Range(0, actual.Length).Where(index => actual[index] != expected[index])
                .Select(index => $"{index}:{actual[index]:X2}/{expected[index]:X2}");
            Check(actual.AsSpan().SequenceEqual(expected), why + " " + string.Join(' ', differences));
        }
        void Check(bool ok, string why) { if (!ok) throw new Exception("Host item post-load: " + why); checks++; }
        JsonDocument Read(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "docs/game-server/evidence", name + ".json")));
    }
    public static byte[] SocketedItemWireExample(string root)
    {
        using var proof = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "docs/game-server/evidence/native-host-embedded-item-postprocessing.json")));
        var state = Bytes(proof.RootElement.GetProperty("cases")[3], "wire_hex");
        var payload = new byte[8 + state.Length];
        state.AsSpan(4, 8).CopyTo(payload);
        state.CopyTo(payload, 8);
        return payload;
    }
    private static byte[] Bytes(JsonElement row, string key) => Convert.FromHexString(row.GetProperty(key).GetString()!);
}
