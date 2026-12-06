using Lua;
using static Sacred.GameServer.Scripting.ScriptLuaValues;

namespace Sacred.GameServer.Scripting;

internal static class ScriptLootApi
{
    public static void Register(LuaTable server, IScriptServer game)
    {
        server["drop_item"] = Fn("drop_item", c =>
        {
            var target = c.GetArgument(0);
            var slot = SlotOf(target);
            var options = c.HasArgument(1) && c.GetArgument(1).Type == LuaValueType.Table ? c.GetArgument(1).Read<LuaTable>() : null;
            var player = game.Player(slot);
            if (player is null) return c.Return(LuaValue.Nil, "no such player");
            double Number(string key, double fallback) => options?[key] is { Type: LuaValueType.Number } n ? n.Read<double>() : fallback;
            Sacred.Core.Pak.Items.SacredItemCategory? category = null;
            if (options?["category"] is { Type: LuaValueType.String } name)
            {
                if (!LootService.Categories.TryGetValue(name.Read<string>(), out var known)) return c.Return(LuaValue.Nil, "unknown category " + name.Read<string>());
                category = known;
            }
            uint? quality = options?["quality"] is { Type: LuaValueType.Number } q ? (uint)Math.Clamp(q.Read<double>(), 0, 14) : null;
            var request = new ScriptLootRequest((int)Number("level", Math.Max(1, player.Level)), (int)Number("class", player.Class), quality, category,
                (uint)Number("seed", Random.Shared.Next()));
            var drop = game.DropItem(slot, request, out var error);
            if (drop is null) return c.Return(LuaValue.Nil, error ?? "failed");
            return c.Return(new LuaTable(0, 5) { ["ref"] = drop.Reference, ["type"] = drop.Type, ["quality"] = drop.Quality, ["name"] = drop.Name, ["category"] = drop.Category });
        });
        server["drop_gold"] = Fn("drop_gold", c =>
        {
            var slot = SlotOf(c.GetArgument(0));
            if (game.Player(slot) is null) return c.Return(LuaValue.Nil, "no such player");
            var requested = c.HasArgument(1) && c.GetArgument(1).Type == LuaValueType.Number ? Math.Floor(c.GetArgument(1).Read<double>()) : double.NaN;
            if (!(requested >= 1)) return c.Return(LuaValue.Nil, "amount must be at least 1");
            var amount = (uint)Math.Min(requested, GoldPile.MaximumAmount);
            var drop = game.DropGold(slot, amount, out var error);
            if (drop is null) return c.Return(LuaValue.Nil, error ?? "failed");
            return c.Return(new LuaTable(0, 3) { ["ref"] = drop.Reference, ["type"] = drop.Type, ["amount"] = amount });
        });
    }
}
