using Lua;

namespace Sacred.GameServer.Scripting;

public sealed partial class ScriptHost
{
    /// <summary>server.endpoint / server.page while a script loads: path, HTML string or handler, options.</summary>
    private int Register(LuaFunctionExecutionContext c, bool page)
    {
        var path = ScriptEndpoints.Normalize(c.GetArgument(0).ToString());
        var source = c.GetArgument(1);
        var options = c.HasArgument(2) && c.GetArgument(2).Type == LuaValueType.Table ? c.GetArgument(2).Read<LuaTable>() : null;
        var mod = ScriptEndpoints.ModName(_currentFile);
        if (mod.Length == 0) throw new InvalidOperationException("endpoints and pages are registered while the script loads");
        var function = source.Type == LuaValueType.Function ? source.Read<LuaFunction>() : null;
        var html = page && source.Type == LuaValueType.String ? source.Read<string>() : null;
        if (function is null && html is null) throw new ArgumentException(page ? "a page needs HTML text or a function" : "an endpoint needs a function");
        var description = options?["description"] is { Type: LuaValueType.String } d ? d.Read<string>() : options?["title"] is { Type: LuaValueType.String } t ? t.Read<string>() : null;
        var endpoint = new ScriptEndpoints.Endpoint(mod, path, function, _currentFile, options?["public"].ToBoolean() == true, description, page, html);
        _endpoints[ScriptEndpoints.Key(mod, path)] = endpoint;
        Volatile.Write(ref _endpointList, _endpoints.Values.ToArray());
        return c.Return();
    }

    private int DescribeMod(LuaFunctionExecutionContext context)
    {
        var text = context.GetArgument(0).ToString().Trim();
        if (_currentFile.Length > 0) _descriptions[ScriptEndpoints.ModName(_currentFile)] = text.Length > 200 ? text[..197] + "..." : text;
        return context.Return();
    }
}
