using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Gold 7E891B AVL flattening and 7E8C87 bank-3 section-2 writer.
/// Only the host's established packed-cell/ref table, in unsigned key order.
/// Pending tile positions and the world trigger vector are separate sources.</summary>
internal static class WorldScriptTriggerPatchBank
{
    public static byte[] Write(IReadOnlyDictionary<uint,uint> patches)
    {
        var bytes = new byte[checked(patches.Count * GoldTriggerPatchMapping.SerializedSize)];
        var offset = 0;
        foreach (var pair in patches.OrderBy(pair => pair.Key))
        {
            new GoldTriggerPatchMapping(pair.Key, pair.Value).WriteTo(bytes.AsSpan(offset));
            offset += GoldTriggerPatchMapping.SerializedSize;
        }
        return bytes;
    }
}
