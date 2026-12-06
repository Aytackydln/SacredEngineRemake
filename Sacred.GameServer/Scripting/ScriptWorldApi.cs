using Lua;
using static Sacred.GameServer.Scripting.ScriptLuaValues;

namespace Sacred.GameServer.Scripting;

internal static class ScriptWorldApi
{
    public static void Register(LuaTable server, IScriptServer game)
    {
        server["sector_cell"] = Fn("sector_cell", c =>
        {
            var id = c.GetArgument<double>(0);
            return id >= 0 && id <= ushort.MaxValue && game.SectorCell((uint)id) is { } cell ? c.Return(new LuaTable(0, 2) { ["x"] = cell.X, ["y"] = cell.Y }) : c.Return(LuaValue.Nil);
        });
        server["sector_owner"] = Fn("sector_owner", c =>
        {
            var sector = c.GetArgument<double>(0);
            return sector >= 1 && sector <= ushort.MaxValue && game.SectorOwner((int)sector) is var slot and > 0 ? c.Return(slot) : c.Return(LuaValue.Nil);
        });
        server["sector_region"] = Fn("sector_region", c =>
        {
            var sector = c.GetArgument<double>(0);
            return sector >= 1 && sector <= ushort.MaxValue && game.SectorRegion((int)sector) is var region and > 0 ? c.Return(region) : c.Return(LuaValue.Nil);
        });
        server["regions"] = Fn("regions", c =>
        {
            var regions = game.Regions();
            var table = new LuaTable(regions.Count, 0);
            for (var i = 0; i < regions.Count; i++)
                table[i + 1] = new LuaTable(0, 6) { ["id"] = regions[i].Id, ["key"] = regions[i].Key, ["name"] = regions[i].Name, ["sectors"] = regions[i].SectorCount, ["kills"] = regions[i].KillsNeeded, ["boss"] = regions[i].Boss };
            return c.Return(table);
        });
        server["region_sectors"] = Fn("region_sectors", c =>
        {
            var sectors = game.RegionSectors((int)c.GetArgument<double>(0));
            var table = new LuaTable(sectors.Count, 0);
            for (var i = 0; i < sectors.Count; i++) table[i + 1] = sectors[i];
            return c.Return(table);
        });
        server["sector_at"] = Fn("sector_at", c =>
            c.Return(game.SectorAt((int)c.GetArgument<double>(0), (int)c.GetArgument<double>(1)) is var id and not 0 ? (LuaValue)id : LuaValue.Nil));
        server["creature_name"] = Fn("creature_name", c => c.Return(TypeOf(c) is { } t && game.CreatureName(t) is { } n ? n : LuaValue.Nil));
        server["item_name"] = Fn("item_name", c => c.Return(TypeOf(c) is { } t && game.ItemName(t) is { } n ? n : LuaValue.Nil));
    }
}
