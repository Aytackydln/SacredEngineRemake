using Lua;

namespace Sacred.GameServer.Scripting;

/// <summary>Converts shared Lua API arguments and script storage values.</summary>
internal static class ScriptLuaValues
{
    public static LuaFunction Fn(string name, Func<LuaFunctionExecutionContext, int> body) =>
        new(name, (context, _) => new ValueTask<int>(body(context)));

    /// <summary>First argument as a type number (a number, or a table with "type" such as a monster or item), else null.</summary>
    public static uint? TypeOf(LuaFunctionExecutionContext c)
    {
        var value = c.HasArgument(0) ? c.GetArgument(0) : LuaValue.Nil;
        if (value.Type == LuaValueType.Table) value = value.Read<LuaTable>()["type"];
        return value.Type == LuaValueType.Number && value.Read<double>() is var d && d >= 0 && d <= uint.MaxValue ? (uint)d : null;
    }

    public static int SlotOf(LuaValue value) => value.Type switch
    {
        LuaValueType.Number => (int)value.Read<double>(),
        LuaValueType.Table when value.Read<LuaTable>()["slot"] is { Type: LuaValueType.Number } slot => (int)slot.Read<double>(),
        _ => 0,
    };

    /// <summary>The per-hero owner key of a player table, or null for the mod's plain keys.</summary>
    public static string? OwnerOf(LuaValue value) =>
        value.Type == LuaValueType.Table && value.Read<LuaTable>()["uid"] is { Type: LuaValueType.String } uid ? uid.Read<string>() : null;

    public static string? CharacterOf(LuaValue value) =>
        value.Type == LuaValueType.Table && value.Read<LuaTable>()["character"] is { Type: LuaValueType.String } name ? name.Read<string>() : null;

    /// <summary>A Lua value as storage model: numbers, strings, booleans, lists (a table with only a sequence part) and maps.</summary>
    public static object? Model(LuaValue value, int depth = 0) => value.Type switch
    {
        LuaValueType.Number => value.Read<double>(),
        LuaValueType.Boolean => value.Read<bool>(),
        LuaValueType.String => value.Read<string>(),
        LuaValueType.Table when depth < 32 => ModelTable(value.Read<LuaTable>(), depth + 1),
        LuaValueType.Nil => null,
        _ => throw new ArgumentException($"a {value.Type} cannot be stored"),
    };

    private static object ModelTable(LuaTable table, int depth)
    {
        if (table.HashMapCount == 0)
        {
            var length = table.ArrayLength;
            var list = new List<object?>(length);
            for (var i = 1; i <= length; i++) list.Add(Model(table[i], depth));
            return list;
        }
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        var key = LuaValue.Nil;
        while (table.TryGetNext(key, out var pair))
        {
            key = pair.Key;
            map[pair.Key.Type == LuaValueType.Number ? ModStore.Format(pair.Key.Read<double>()) : pair.Key.ToString()] = Model(pair.Value, depth);
        }
        return map;
    }

    public static LuaValue ToLua(object? value) => value switch
    {
        double d => d, bool b => b, string s => s,
        List<object?> list => ListTable(list),
        Dictionary<string, object?> map => MapTable(map),
        _ => LuaValue.Nil,
    };

    private static LuaTable ListTable(List<object?> list)
    {
        var table = new LuaTable(list.Count, 0);
        for (var i = 0; i < list.Count; i++) table[i + 1] = ToLua(list[i]);
        return table;
    }

    private static LuaTable MapTable(Dictionary<string, object?> map)
    {
        var table = new LuaTable(0, map.Count);
        foreach (var (key, item) in map) table[key] = ToLua(item);
        return table;
    }

    public static long Size(object value)
    {
        using var stream = new MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream)) ModStore.Write(writer, value, 0);
        return stream.Length;
    }
}
