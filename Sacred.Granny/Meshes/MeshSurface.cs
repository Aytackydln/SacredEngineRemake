namespace Sacred.Granny.Meshes;

public readonly record struct MeshSurface(int IndexStart, int IndexCount, string? TextureName)
{
    /// <summary>Geometry from a worn item, separate from the character and its default appearance.</summary>
    public bool IsEquippedItem { get; init; }
    public bool IsArmor { get; init; }
}
