using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Runtime;
using Sacred.Core.World;

namespace Sacred.Assets.GameBin;

/// <summary>Gold CreateNPC placement coordinates before sector and collision resolution.</summary>
public static class SacredScriptCreatureCoordinates
{
    public static SacredScriptPosition? Resolve(SacredScriptCreateCreature creation, SacredX87Precision precision)
    {
        ArgumentNullException.ThrowIfNull(creation);
        var input = creation.PlacementInput;
        if (creation.TypeId == 0 || input.X == -1) return null;
        var worldUnits = input.X < 0 && input.Y < 0;
        var x = worldUnits ? unchecked(-input.X) : Convert(input.X);
        var y = worldUnits ? unchecked(-input.Y) : Convert(input.Y);
        return new(x, y, input.Z < 0 ? 0 : unchecked((byte)input.Z));

        int Convert(int tile) => precision == SacredX87Precision.Single
            ? SacredWorldCoordinates.TileCenterToWorldStartup(tile) : SacredWorldCoordinates.TileCenterToWorld(tile);
    }
}
