using System.Text.Json;
using Sacred.Network.Gameplay;

internal static class HostEnteredTraderChecks
{
    internal static JsonDocument Read(string root) =>
        HostSectorInitializationChecks.Read(root, "native-host-entered-trader");

    internal static byte[] WireExample(string root)
    {
        using var proof = Read(root);
        var message = proof.RootElement.GetProperty("cases")[0].GetProperty("publications")[0];
        return [.. HostSectorInitializationChecks.Bytes(message, "prefix_hex"),
            .. HostSectorInitializationChecks.Bytes(message, "payload_hex")];
    }

    internal static byte[] OutdoorWireExample(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-host-entered-outdoor-trader");
        var message = proof.RootElement.GetProperty("cases")[0].GetProperty("publications")[0];
        return [.. HostSectorInitializationChecks.Bytes(message, "prefix_hex"),
            .. HostSectorInitializationChecks.Bytes(message, "payload_hex")];
    }

    internal static byte[] ParticipantWireExample(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-participant-entered-trader");
        return Wire(proof.RootElement.GetProperty("cases")[0].GetProperty("publications")[0]);
    }

    internal static int CheckParticipant(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-participant-entered-trader");
        var checks = 0;
        foreach (var row in proof.RootElement.GetProperty("cases").EnumerateArray())
        {
            var publications = row.GetProperty("publications");
            var trader = (GoldObjectEvent)GoldGameEventDecoder.Decode(new(0x16F, 2, 2, 0, Wire(publications[0])));
            if (publications.GetArrayLength() != 1 || trader.BaseState.Owner != 2 ||
                trader.BaseState.Flags != 0x90480000 || trader.BaseState.Sector != 2653 ||
                trader.BaseState.TriggerReference != 2035 || trader.Position != new GoldObjectPosition(174601, 138110, 1, 2653) ||
                trader.CreatureState is not { ServiceFlags: 0x2000 } creature ||
                creature.ScriptInitialPosition != trader.Position || creature.EquipmentReferences.ToArray().Any(reference => reference != 0))
                throw new InvalidDataException("Participant trader publication differs from the native service and indoor placement.");
            checks++;
        }
        return checks;
    }

    private static byte[] Wire(JsonElement row) =>
        [.. HostSectorInitializationChecks.Bytes(row, "prefix_hex"), .. HostSectorInitializationChecks.Bytes(row, "payload_hex")];
}
