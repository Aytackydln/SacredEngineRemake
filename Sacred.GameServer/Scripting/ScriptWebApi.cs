using Lua;
using static Sacred.GameServer.Scripting.ScriptLuaValues;

namespace Sacred.GameServer.Scripting;

internal static class ScriptWebApi
{
    public static void Register(LuaTable server, ScriptOptions options,
        Func<LuaFunctionExecutionContext, bool, int> registerEndpoint, Func<LuaFunctionExecutionContext, int> describe)
    {
        server["endpoint"] = Fn("endpoint", c => registerEndpoint(c, false));
        server["page"] = Fn("page", c => registerEndpoint(c, true));
        server["describe"] = Fn("describe", describe);
        server["file"] = Fn("file", c => c.Return(ReadScriptFile(options.Directory, c.GetArgument(0).ToString())));
        server["html"] = Fn("html", c => c.Return(System.Net.WebUtility.HtmlEncode(c.HasArgument(0) ? c.GetArgument(0).ToString() : "")));
        server["render"] = Fn("render", c => c.Return(ScriptEndpoints.Render(c.GetArgument(0).ToString(),
            c.HasArgument(1) && c.GetArgument(1).Type == LuaValueType.Table ? c.GetArgument(1).Read<LuaTable>() : new LuaTable())));
        server["csv"] = Fn("csv", c => c.Return(ScriptEndpoints.Csv(c.GetArgument<LuaTable>(0),
            c.HasArgument(1) && c.GetArgument(1).Type == LuaValueType.Table ? c.GetArgument(1).Read<LuaTable>() : null)));
        server["json"] = Fn("json", c => c.Return(ScriptEndpoints.Json(c.GetArgument<LuaTable>(0))));
    }

    /// <summary>server.file(name): a text file next to the scripts (pages, templates). Plain file names only, no folders, 2 MB.</summary>
    private static string ReadScriptFile(string directory, string name)
    {
        if (name.Length == 0 || name.Length > 100 || name[0] == '.' || name.AsSpan().IndexOfAny("/\\:") >= 0 || name.Contains(".."))
            throw new ArgumentException("server.file takes a plain file name from the scripts folder");
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".html" or ".htm" or ".css" or ".js" or ".txt" or ".json" or ".csv" or ".svg"))
            throw new ArgumentException("server.file reads .html, .htm, .css, .js, .txt, .json, .csv or .svg files");
        var path = Path.Combine(Path.GetFullPath(directory), name);
        var info = new FileInfo(path);
        if (!info.Exists) throw new ArgumentException("no file " + name + " in the scripts folder");
        if (info.Length > 2 * 1024 * 1024) throw new ArgumentException(name + " is larger than 2 MB");
        return File.ReadAllText(path);
    }

}
