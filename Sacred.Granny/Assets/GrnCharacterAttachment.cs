using System.Numerics;

namespace Sacred.Granny.Assets;

public readonly record struct GrnCharacterAttachment(
    byte[] Bytes,
    string? RigidAttachBoneName = null,
    string? SourceAttachBoneName = null,
    Vector3? ModelScale = null)
{
    public bool IsEquippedItem { get; init; }
    public bool IsArmor { get; init; }
    public Vector3 Scale => ModelScale ?? Vector3.One;
}
