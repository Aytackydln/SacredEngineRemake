using Lua;
using static Sacred.GameServer.Scripting.ScriptLuaValues;

namespace Sacred.GameServer.Scripting;

internal static class ScriptPlayerApi
{
    public static void Register(LuaTable server, IScriptServer game, Func<ScriptPlayer, LuaTable> playerTable)
    {
        server["players"] = Fn("players", c =>
        {
            var players = game.Players();
            var table = new LuaTable(players.Count, 0);
            for (var i = 0; i < players.Count; i++) table[i + 1] = playerTable(players[i]);
            return c.Return(table);
        });
        server["player"] = Fn("player", c => c.Return(game.Player((int)c.GetArgument<double>(0)) is { } p ? playerTable(p) : LuaValue.Nil));
        server["hero"] = Fn("hero", c =>
        {
            if (SlotOf(c.GetArgument(0)) is not (var slot and > 0)) return c.Return(LuaValue.Nil, "a player or a slot is needed");
            return game.Hero(slot) is { } hero ? c.Return(HeroTable(hero))
                : c.Return(LuaValue.Nil, "no hero data (the server keeps it with the web UI or --authoritative, once the client sent its hero)");
        });
    }

    /// <summary>A hero for Lua (read only: a fresh copy on every call). No account name; names are the game's text or absent.</summary>
    private static LuaTable HeroTable(ScriptHero hero)
    {
        var h = hero.Info;
        var table = new LuaTable(0, 16)
        {
            ["character"] = ModStore.DisplayName(h.Character), ["class"] = h.Class, ["level"] = h.Level, ["experience"] = (double)h.Experience,
            ["gold"] = (double)h.Gold, ["skill_points"] = h.SkillPointsLeft, ["combos"] = h.Combos, ["in_game"] = h.InGame,
        };
        var skills = new LuaTable(h.Skills.Length, 0);
        for (var i = 0; i < h.Skills.Length; i++)
        {
            var s = h.Skills[i];
            var row = new LuaTable(0, 4) { ["id"] = s.Id, ["level"] = s.Level, ["bonus"] = s.Bonus };
            if (s.Name is { } name) row["name"] = name;
            skills[i + 1] = row;
        }
        table["skills"] = skills;
        var spent = new LuaTable(h.AttributePoints.Length, 0);
        for (var i = 0; i < h.AttributePoints.Length; i++) spent[i + 1] = h.AttributePoints[i];
        table["attribute_points"] = spent;
        if (h.Attributes is { } attributes)
        {
            var total = new LuaTable(attributes.Length, 0);
            for (var i = 0; i < attributes.Length; i++) total[i + 1] = attributes[i];
            table["attributes"] = total;
        }
        var arts = new LuaTable(h.CombatArts.Length, 0);
        for (var i = 0; i < h.CombatArts.Length; i++)
        {
            var a = h.CombatArts[i];
            var row = new LuaTable(0, 4) { ["kind"] = a.Kind, ["id"] = a.Id, ["rank"] = a.Rank };
            if (a.Name is { } name) row["name"] = name;
            arts[i + 1] = row;
        }
        table["arts"] = arts;
        var equipment = new LuaTable(h.Equipment.Length, 0);
        for (var i = 0; i < h.Equipment.Length; i++)
        {
            var e = h.Equipment[i];
            var row = new LuaTable(0, 6) { ["slot"] = e.Slot, ["type"] = e.Item.Type, ["level"] = e.Item.Level, ["rarity"] = e.Item.Rarity, ["sockets"] = e.Item.Sockets };
            if (e.Item.Name is { } name) row["name"] = name;
            equipment[i + 1] = row;
        }
        table["equipment"] = equipment;
        table["inventory_items"] = h.Inventory.Length;
        var quests = new LuaTable(hero.QuestPairs.Length, 0);
        for (var i = 0; i < hero.QuestPairs.Length; i++) quests[i + 1] = new LuaTable(0, 2) { ["key"] = (double)hero.QuestPairs[i].Key, ["value"] = (double)hero.QuestPairs[i].Value };
        table["quest_pairs"] = quests;
        return table;
    }

}
