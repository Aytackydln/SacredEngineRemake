using Sacred.Core.World.Pathing;
using Sacred.Core.World.Sector;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Gold 0x493440 pending patch pass after actor re-placement. Storage queries
/// and active registration are caller services; both lists retain native order.</summary>
public static class WorldScriptSectorTilePatches
{
    public static void Apply(int gridX,int gridY,IEnumerable<GoldSectorScriptPatch> mouseovers,
        IEnumerable<(int X,int Y,byte Surface)> positions,Action<int,int,ushort,byte> mark,
        Action<GoldSectorScriptPatch> register)
    {
        foreach (var patch in mouseovers)
        {
            if (patch.X / Sector.TileCount != gridX || patch.Y / Sector.TileCount != gridY) continue;
            mark(patch.X, patch.Y, patch.Surface, (byte)WorldPathFlags.Byte80);
            register(patch);
        }
        foreach (var position in positions)
        {
            if (position.X / Sector.TileCount != gridX || position.Y / Sector.TileCount != gridY) continue;
            if (position.Surface <= 1) mark(position.X, position.Y, 0, (byte)WorldPathFlags.Trigger);
            if (position.Surface > 0) mark(position.X, position.Y, position.Surface, (byte)WorldPathFlags.Trigger);
        }
    }
}
