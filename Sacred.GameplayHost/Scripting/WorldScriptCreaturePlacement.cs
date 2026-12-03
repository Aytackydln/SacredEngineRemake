using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World;
using Sacred.Network.Gameplay;
using Sacred.Core.Runtime;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Gold CreateNPC placement before factory/level initialization (0x482D79..0x482EFF).
/// A resolved position does not establish collision acceptance or a constructed creature.</summary>
public static class WorldScriptCreaturePlacement
{
    public static GoldObjectPosition? Resolve(SacredScriptCreateCreature creation, SacredSectorGrid sectors)
        => Resolve(creation,sectors,SacredX87Precision.Extended);

    public static GoldObjectPosition? Resolve(SacredScriptCreateCreature creation,SacredSectorGrid sectors,SacredX87Precision precision)
    {
        ArgumentNullException.ThrowIfNull(sectors);
        if (SacredScriptCreatureCoordinates.Resolve(creation, precision) is not { } position) return null;
        return new(position.X, position.Y, (byte)position.Z,
            sectors.GetSector(SacredWorldCoordinates.WorldToTile(position.X), SacredWorldCoordinates.WorldToTile(position.Y)));
    }
}
