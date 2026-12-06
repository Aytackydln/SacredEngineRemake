using Lua;
using static Sacred.GameServer.Scripting.ScriptLuaValues;

namespace Sacred.GameServer.Scripting;

internal static class ScriptStorageApi
{
    public static void Register(LuaTable server, Func<ModStore> currentStore, ScriptOptions options)
    {
        server["get"] = Fn("get", c =>
        {
            var key = c.GetArgument(1).ToString();
            var store = currentStore();
            var found = OwnerOf(c.GetArgument(0)) is { } owner ? store.TryGetHero(owner, key, out var value) : store.TryGet(key, out value);
            return c.Return(found ? ToLua(value) : c.HasArgument(2) ? c.GetArgument(2) : LuaValue.Nil);
        });
        server["set"] = Fn("set", c =>
        {
            var key = c.GetArgument(1).ToString();
            var value = Model(c.HasArgument(2) ? c.GetArgument(2) : LuaValue.Nil);
            if (OwnerOf(c.GetArgument(0)) is { } owner) currentStore().SetHero(owner, CharacterOf(c.GetArgument(0)), key, value);
            else currentStore().Set(key, value);
            return c.Return();
        });
        server["add"] = Fn("add", c =>
        {
            var key = c.GetArgument(1).ToString();
            var amount = c.HasArgument(2) ? c.GetArgument<double>(2) : 1;
            var store = currentStore();
            double total;
            if (OwnerOf(c.GetArgument(0)) is { } owner)
            {
                total = (store.TryGetHero(owner, key, out var value) && value is double d ? d : 0) + amount;
                store.SetHero(owner, CharacterOf(c.GetArgument(0)), key, total);
            }
            else
            {
                total = (store.TryGet(key, out var value) && value is double d ? d : 0) + amount;
                store.Set(key, total);
            }
            return c.Return(total);
        });
        server["save"] = Fn("save", c =>
        {
            var key = c.GetArgument(0).ToString();
            if (key.StartsWith(ModStore.HeroPrefix, StringComparison.Ordinal)) throw new ArgumentException("keys starting with @ are the per-hero values");
            var value = Model(c.HasArgument(1) ? c.GetArgument(1) : LuaValue.Nil);
            if (value is not null && Size(value) > options.MaxStoreChars) throw new ArgumentException($"value larger than {options.MaxStoreChars:N0} bytes");
            currentStore().Set(key, value);
            return c.Return();
        });
        server["load"] = Fn("load", c => c.Return(currentStore().TryGet(c.GetArgument(0).ToString(), out var value) && value is not null
            ? ToLua(value) : c.HasArgument(1) ? c.GetArgument(1) : LuaValue.Nil));
        server["delete"] = Fn("delete", c => { currentStore().Set(c.GetArgument(0).ToString(), null); return c.Return(); });
        server["keys"] = Fn("keys", c =>
        {
            var keys = currentStore().Keys(c.HasArgument(0) ? c.GetArgument(0).ToString() : "").ToList();
            var table = new LuaTable(keys.Count, 0);
            for (var k = 0; k < keys.Count; k++) table[k + 1] = keys[k];
            return c.Return(table);
        });
    }

    public static void RegisterLeaderboard(LuaTable server, Func<ModStore> currentStore)
    {
        server["top"] = Fn("top", c =>
        {
            var key = c.GetArgument(0).ToString();
            var count = c.HasArgument(1) ? Math.Clamp((int)c.GetArgument<double>(1), 1, 1000) : 10;
            var rows = currentStore().Top(key, count);
            var table = new LuaTable(rows.Count, 0);
            for (var k = 0; k < rows.Count; k++) table[k + 1] = new LuaTable(0, 2) { ["name"] = rows[k].Name, ["value"] = rows[k].Value };
            return c.Return(table);
        });
    }
}
