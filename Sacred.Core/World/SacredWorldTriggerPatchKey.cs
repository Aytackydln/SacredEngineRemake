namespace Sacred.Core.World;

/// <summary>Gold's packed trigger cell key. Surfaces below two share the outdoor key, and the shifts wrap.</summary>
public static class SacredWorldTriggerPatchKey
{
    public static uint Pack(int x, int y, int surface) =>
        unchecked((((uint)x << 14 | (uint)y) << 4) | (surface < 2 ? 0u : (uint)surface));
}
