using System.Text;
using System.Text.Json;
using Lua;
using Lua.Standard;
using static Sacred.GameServer.Scripting.ScriptLuaValues;

namespace Sacred.GameServer.Scripting;

/// <summary>
/// The Lua side of server scripts, on LuaCSharp (pure managed Lua 5.2, Native AOT safe). One <see cref="LuaState"/> holds every
/// <c>*.lua</c> file of the scripts folder; they register handlers on the <c>server</c> table:
/// <code>
/// server.on("join"|"enter"|"leave", function(player) end)
/// server.on("chat", function(player, text) return true end)   -- true: the line is not relayed
/// server.on("drop", function(item, reporter) end)             -- a new item on the ground: item = { ref, type, level, rarity, sockets, price, name, sector, x, y }; reporter = the player whose client created it
/// server.on("kill", function(player, monster) end)            -- monster = { ref, type, level, name } (name nil without --game-dir)
/// server.on("sector", function(player, sector) end)           -- the hero moved into another sector (player.sector is the same number)
/// server.every(seconds, fn) / server.after(seconds, fn)
/// server.broadcast(text) / server.message(player or slot, text) / server.kick(player or slot, reason)
/// server.players() / server.player(slot) / server.time() / server.log(text)
/// server.save(key, value) / server.load(key [, default]) / server.delete(key) / server.keys([prefix])   -- the mod's own file
/// server.get(player or nil, key [, default]) / server.set(player or nil, key, value) / server.add(player or nil, key, n)
/// server.drop_item(player, { quality = 0..14, category = "ring", level = n, class = n, seed = n })  -- returns item or nil, error
/// server.drop_gold(player, amount)                    -- returns { ref, type, amount } or nil, error
/// server.random([m [, n]])
/// server.top(key, n) -> { { name, value }, ... }   (per-hero numbers of this mod, also offline heroes; names are safe)
/// server.creature_name(type) / server.item_name(type)  -- the game's names for a type number, or nil
/// server.hero(player or slot) -> table or nil, message  -- the server's view of a hero: skills, equipment, quest pairs (needs the web UI or --authoritative)
/// server.sector_cell(id) -> { x, y } / server.sector_at(x, y) -> id  -- the sector grid (needs --game-dir), or nil
/// server.sector_region(sector) -> region id or nil  -- the game region the sector lies in (needs --game-dir)
/// server.regions() -> { {id, key, name, sectors = count, kills, boss}, ... };  server.region_sectors(id) -> { sector ids }
/// server.sector_owner(sector) -> slot or nil  -- the player whose game owns the sector
/// server.endpoint(path, fn [, { public = true, description = "..." }])  -- GET /mods/{script}/{path} (ScriptEndpoints.cs)
/// server.page(path, html or fn [, { public = true, title = "..." }])  -- a sandboxed single-file HTML page at the same address
/// server.describe(text)  -- the mod's short description for the web UI (default: the first sentence of the file's leading comment)
/// server.file(name) / server.html(text) / server.render(template, values) / server.csv(rows [, columns]) / server.json(table)
/// Every mod (script file) has its own storage, <c>{data folder}/{mod}.json</c> (<see cref="ModStore"/>); the game server
/// keeps no state for mods.
/// </code>
/// Sandbox: basic (without dofile/loadfile/load), string, table, math and bit32 libraries only; no io, os, require or debug.
/// Every handler or timer call gets an instruction budget (<see cref="ScriptOptions.InstructionBudget"/>) enforced through a
/// count hook, so an endless loop is stopped with an error instead of freezing the server. Scripts are the server owner's
/// own code: the sandbox guards against mistakes, not against a hostile script author.
/// </summary>
public sealed partial class ScriptHost
{
    private const int HookInterval = 1000, MaxConsecutiveErrors = 20;
    private readonly ScriptOptions _options;
    private readonly IScriptServer _server;
    private readonly Dictionary<string, ModStore> _stores = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Handler>> _handlers = new(StringComparer.Ordinal);
    private readonly List<Timer> _timers = new();
    private readonly List<Timer> _newTimers = new();
    private readonly LuaValue[] _one = new LuaValue[1], _two = new LuaValue[2];
    private LuaState? _state;
    private long _budget, _nextBudget;
    private bool _exhausted;
    private string _currentFile = "";
    private FileSystemWatcher? _watcher;
    private volatile bool _changed;
    private long _reloadDueMs;

    private readonly Dictionary<string, ScriptEndpoints.Endpoint> _endpoints = new(StringComparer.Ordinal);
    private ScriptEndpoints.Endpoint[] _endpointList = [];

    /// <summary>Endpoints of the loaded scripts (any thread: an immutable array replaced on every change).</summary>
    public IReadOnlyList<ScriptEndpoints.Endpoint> Endpoints => Volatile.Read(ref _endpointList);

    /// <summary>Runs the endpoint <paramref name="mod"/>/<paramref name="path"/>; 404 when there is none (or it is not public and
    /// <paramref name="publicOnly"/> is set), 500 when the script fails.</summary>
    public ScriptResponse HandleRequest(string mod, string path, IReadOnlyList<KeyValuePair<string, string>> query, bool publicOnly)
    {
        if (_state is null || !_endpoints.TryGetValue(ScriptEndpoints.Key(mod, path), out var endpoint) || (publicOnly && !endpoint.Public))
            return new(404, "text/plain; charset=utf-8", "no such endpoint");
        var parameters = new LuaTable(0, query.Count);
        foreach (var (key, value) in query) parameters[key] = value;
        var request = new LuaTable(0, 2) { ["path"] = endpoint.Path, ["query"] = parameters };
        try
        {
            _currentFile = endpoint.File;
            if (endpoint.Html is { } html) return ScriptEndpoints.Page(html, _options.MaxResponseChars);
            var values = Run(_state.CallAsync(endpoint.Function!, One(request)));
            return endpoint.Page ? ScriptEndpoints.Page(values.Length > 0 && values[0].Type == LuaValueType.String ? values[0].Read<string>() : "", _options.MaxResponseChars)
                : ScriptEndpoints.Response(values, _options.MaxResponseChars);
        }
        catch (Exception e) when (Contained(e))
        {
            Errors++;
            Log.Info($"SCRIPT: {endpoint.File}: endpoint {endpoint.Mod}/{endpoint.Path}: {Describe(e)}");
            return new(500, "text/plain; charset=utf-8", "script error");
        }
        finally { _currentFile = ""; }
    }

    private sealed class Handler { public required LuaFunction Function; public required string File; public int Errors; }
    private sealed class Timer { public required LuaFunction Function; public required string File; public long DueMs; public long IntervalMs; public int Errors; }

    public ScriptHost(ScriptOptions options, IScriptServer server) { _options = options; _server = server; }

    private static readonly System.Text.RegularExpressions.Regex StoreKey = new("^[a-z0-9_.-]{1,64}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// The admin's access to a mod's storage (game loop thread). GET: <paramref name="key"/> as JSON. POST (<paramref name="body"/>):
    /// <c>{"mod":..., "set":{key: value, ...}, "delete":[key, ...]}</c>; each key written gets a companion <c>{key}_rev</c> (previous + 1)
    /// that a script can poll to notice the change. Keys are 1..64 of <c>a-z 0-9 _ . -</c>; per-hero data (the "@" keys) is out of reach.
    /// Only a mod (script) that is loaded; the storage limits apply (413).
    /// </summary>
    public ScriptResponse StoreRequest(string mod, string? key, string? body)
    {
        mod = ScriptEndpoints.ModName(mod);
        if (!Mods.Any(m => m.Mod == mod)) return new(404, "text/plain; charset=utf-8", "no such mod");
        var store = StoreOf(mod);
        if (body is null)
        {
            if (key is null || !StoreKey.IsMatch(key)) return new(400, "text/plain; charset=utf-8", "bad key");
            if (!store.TryGet(key, out var value)) return new(404, "text/plain; charset=utf-8", "no such key");
            return new(200, "application/json; charset=utf-8", WriteJson(value));
        }
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(400, "text/plain; charset=utf-8", "an object is expected");
            var revisions = new Dictionary<string, double>();
            var writes = new List<(string Key, JsonElement Value)>();
            var deletes = new List<string>();
            if (root.TryGetProperty("set", out var set) && set.ValueKind == JsonValueKind.Object)
                foreach (var property in set.EnumerateObject())
                {
                    if (!StoreKey.IsMatch(property.Name) || property.Name.EndsWith("_rev", StringComparison.Ordinal)) return new(400, "text/plain; charset=utf-8", $"bad key '{property.Name}'");
                    writes.Add((property.Name, property.Value));
                }
            if (root.TryGetProperty("delete", out var delete) && delete.ValueKind == JsonValueKind.Array)
                foreach (var item in delete.EnumerateArray())
                {
                    var name = item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
                    if (!StoreKey.IsMatch(name)) return new(400, "text/plain; charset=utf-8", $"bad key '{name}'");
                    deletes.Add(name);
                }
            foreach (var (name, value) in writes)
            {
                store.Set(name, ModStore.FromJson(value));
                var rev = (store.TryGet(name + "_rev", out var old) && old is double d ? d : 0) + 1;
                store.Set(name + "_rev", rev);
                revisions[name] = rev;
            }
            foreach (var name in deletes) { store.Set(name, null); store.Set(name + "_rev", null); }
            Log.Info($"SCRIPT: the admin wrote {writes.Count} key(s) and removed {deletes.Count} in the storage of {mod}.");
            return new(200, "application/json; charset=utf-8", WriteJson(new Dictionary<string, object?> { ["ok"] = true, ["revisions"] = revisions.ToDictionary(p => p.Key, p => (object?)p.Value) }));
        }
        catch (JsonException) { return new(400, "text/plain; charset=utf-8", "invalid JSON"); }
        catch (InvalidOperationException e) { return new(413, "text/plain; charset=utf-8", e.Message); }
    }

    private static string WriteJson(object? value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) ModStore.Write(writer, value, 0);
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>The storage of <paramref name="mod"/> (script file name without .lua), opened on first use.</summary>
    public ModStore StoreOf(string mod)
    {
        mod = ScriptEndpoints.ModName(mod);
        if (!_stores.TryGetValue(mod, out var store))
            _stores[mod] = store = new ModStore(Path.Combine(_options.DataDirectory, mod + ".json"))
            {
                MaxChars = _options.MaxModStoreChars,
                BeforeGrow = growth =>
                {
                    var total = _stores.Values.Sum(s => s.Size) + growth;
                    if (total > _options.MaxTotalStoreChars)
                        throw new InvalidOperationException($"all mods' storage full: {total:N0} of {_options.MaxTotalStoreChars:N0} bytes");
                },
            };
        return store;
    }

    private ModStore CurrentStore => _currentFile.Length > 0 ? StoreOf(_currentFile) : throw new InvalidOperationException("storage is only available inside a script");

    /// <summary>Writes every changed mod file (temporary file + move).</summary>
    public void FlushStores(bool wait = false) { foreach (var store in _stores.Values) store.Flush(wait); }

    /// <summary>Loaded files and their load errors (diagnostics, web UI).</summary>
    public IReadOnlyList<(string File, string? Error)> Files => _files;
    private readonly List<(string File, string? Error)> _files = new();
    private readonly Dictionary<string, string> _descriptions = new(StringComparer.Ordinal);

    /// <summary>One installed mod: name (file without .lua), description, load error.</summary>
    public sealed record ModEntry(string Mod, string? Description, string? Error);
    private ModEntry[] _mods = [];

    /// <summary>Every script file of the last load (any thread: an immutable array replaced on every load).</summary>
    public IReadOnlyList<ModEntry> Mods => Volatile.Read(ref _mods);

    /// <summary>The first sentence of the comment block a script starts with (lines beginning with "--"), at most 200 characters.</summary>
    public static string? LeadingComment(string source)
    {
        var text = new System.Text.StringBuilder();
        foreach (var raw in source.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 && text.Length == 0) continue;
            if (!line.StartsWith("--", StringComparison.Ordinal) || line.StartsWith("--[[", StringComparison.Ordinal)) break;
            var content = line.TrimStart('-').Trim();
            if (content.Length == 0) { if (text.Length > 0) break; continue; }
            if (text.Length > 0) text.Append(' ');
            text.Append(content);
        }
        if (text.Length == 0) return null;
        var all = text.ToString();
        var end = all.IndexOf(". ", StringComparison.Ordinal);
        var sentence = end > 0 ? all[..(end + 1)] : all;
        return sentence.Length > 200 ? sentence[..197] + "..." : sentence;
    }
    public long Errors { get; private set; }
    public int HandlerCount => _handlers.Values.Sum(h => h.Count);

    /// <summary>(Re)creates the Lua state and runs every script file, then fires "start". A running state first gets "unload" ("reload").</summary>
    public void Load()
    {
        if (_state is not null) FireUnloadAll("reload");
        _handlers.Clear(); _timers.Clear(); _newTimers.Clear(); _files.Clear(); _endpoints.Clear(); _descriptions.Clear(); DropDeclarations(null);
        lock (_changeLock) { _reloadAll = false; _changedFiles = null; }
        ResetNet();
        _state = CreateState();
        var files = Directory.Exists(_options.Directory)
            ? Directory.GetFiles(_options.Directory, "*.lua").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray() : [];
        foreach (var path in files)
        {
            var name = Path.GetFileName(path);
            var error = RunFile(path);
            _files.Add((name, error));
            Log.Info(error is null ? $"SCRIPT: loaded {name}." : $"SCRIPT: {name} failed to load: {error}");
        }
        Publish();
        Fire("start");
        Log.Info($"SCRIPT: {files.Length} file(s), {HandlerCount} handler(s), {_timers.Count + _newTimers.Count} timer(s).");
    }

    /// <summary>Watches the folder: a changed, added or removed script reloads that mod half a second later (<see cref="ScriptHost.Reload"/>).</summary>
    public void Watch()
    {
        if (_watcher is not null || !Directory.Exists(_options.Directory)) return;
        _watcher = new FileSystemWatcher(_options.Directory, "*.lua") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        _watcher.Changed += (_, e) => Touched(e.Name);
        _watcher.Created += (_, e) => Touched(e.Name);
        _watcher.Deleted += (_, e) => Touched(e.Name);
        _watcher.Renamed += (_, e) => { Touched(e.OldName); Touched(e.Name); };
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Requests a full reload (every mod, a fresh Lua state) at the next pump.</summary>
    public void RequestReload() => Touched(null);

    /// <summary>Game loop: timers and pending reloads.</summary>
    public void Pump(long nowMs)
    {
        if (_changed) { _changed = false; _reloadDueMs = nowMs + 500; }
        if (_reloadDueMs != 0 && nowMs >= _reloadDueMs) { _reloadDueMs = 0; ApplyPendingReload(); }
        PumpDurable();                                                      // server.flush callbacks (ScriptHost.Durable.cs)
        if (_newTimers.Count > 0) { _timers.AddRange(_newTimers); _newTimers.Clear(); }
        for (var i = _timers.Count - 1; i >= 0; i--)
        {
            var timer = _timers[i];
            if (nowMs < timer.DueMs) continue;
            if (timer.IntervalMs > 0) timer.DueMs = nowMs + timer.IntervalMs; else _timers.RemoveAt(i);
            if (!Call(timer.Function, timer.File, default, ref timer.Errors, out _)) { if (timer.Errors >= MaxConsecutiveErrors) _timers.Remove(timer); }
        }
    }

    public void Dispose() { _watcher?.Dispose(); _watcher = null; }

    // ---- events ---------------------------------------------------------------------------------------------------------

    public bool Has(string name) => _handlers.TryGetValue(name, out var list) && list.Count > 0;

    /// <summary>Calls every handler of <paramref name="name"/>; true when one returned true (for "chat": swallow the line).</summary>
    public bool Fire(string name, LuaValue first = default, LuaValue second = default, int count = 0)
    {
        if (!_handlers.TryGetValue(name, out var list) || list.Count == 0) return false;
        ReadOnlySpan<LuaValue> args = count switch { 0 => default, 1 => One(first), _ => Two(first, second) };
        var consumed = false;
        for (var i = 0; i < list.Count; i++)
        {
            var handler = list[i];
            if (Call(handler.Function, handler.File, args, ref handler.Errors, out var result)) consumed |= result.ToBoolean();
            else if (handler.Errors >= MaxConsecutiveErrors)
            {
                Log.Info($"SCRIPT: {handler.File}: '{name}' handler disabled after {MaxConsecutiveErrors} errors in a row.");
                list.RemoveAt(i--);
            }
        }
        return consumed;
    }

    public bool FirePlayer(string name, ScriptPlayer player) => Has(name) && Fire(name, PlayerTable(player), default, 1);
    public bool FireSector(ScriptPlayer player) => Has("sector") && Fire("sector", PlayerTable(player), player.Sector, 2);
    public bool FireChat(ScriptPlayer player, string text) => Has("chat") && Fire("chat", PlayerTable(player), text, 2);
    public bool FireKill(ScriptPlayer player, ScriptMonster monster)
    {
        if (!Has("kill")) return false;
        var table = new LuaTable(0, 7) { ["ref"] = monster.Reference, ["type"] = monster.Type, ["level"] = monster.Level };
        if (monster.Name is { } name) table["name"] = name;
        if (monster.Sector != 0) { table["sector"] = monster.Sector; table["x"] = monster.X; table["y"] = monster.Y; }
        return Fire("kill", PlayerTable(player), table, 2);
    }

    /// <summary>A player's hero died; <paramref name="killer"/> is another player or null, <paramref name="monster"/> the creature that
    /// killed it when known.</summary>
    public bool FireDeath(ScriptPlayer player, ScriptPlayer? killer, ScriptMonster? monster)
    {
        if (!Has("death")) return false;
        var by = new LuaTable(0, 4);
        if (killer is not null) by["player"] = PlayerTable(killer);
        if (monster is { } m) { by["ref"] = m.Reference; by["type"] = m.Type; by["level"] = m.Level; if (m.Name is { } name) by["name"] = name; }
        return Fire("death", PlayerTable(player), by, 2);
    }

    /// <summary>A new item object lay on the ground (reported by <paramref name="reporter"/>'s client: the sector owner, which is not always the killer).</summary>
    public bool FireDrop(ScriptPlayer reporter, ScriptItem item)
    {
        if (!Has("drop")) return false;
        var table = new LuaTable(0, 10)
        {
            ["ref"] = item.Reference, ["type"] = item.Type, ["level"] = item.Level, ["rarity"] = item.Rarity, ["sockets"] = item.Sockets,
            ["price"] = (double)item.Price, ["sector"] = item.Sector, ["x"] = item.X, ["y"] = item.Y,
        };
        if (item.Name is { } name) table["name"] = name;
        return Fire("drop", table, PlayerTable(reporter), 2);
    }

    private ReadOnlySpan<LuaValue> One(LuaValue a) { _one[0] = a; return _one; }
    private ReadOnlySpan<LuaValue> Two(LuaValue a, LuaValue b) { _two[0] = a; _two[1] = b; return _two; }

    private bool Call(LuaFunction function, string file, ReadOnlySpan<LuaValue> args, ref int errors, out LuaValue result)
    {
        result = LuaValue.Nil;
        if (_state is null) return false;
        try
        {
            _currentFile = file;
            _budget = Math.Max(1, (_nextBudget > 0 ? _nextBudget : _options.InstructionBudget) / HookInterval); _exhausted = false; _nextBudget = 0;   // every entry call gets a fresh budget
            var values = Run(_state.CallAsync(function, args));
            result = values.Length > 0 ? values[0] : LuaValue.Nil;
            errors = 0;
            return true;
        }
        catch (Exception e) when (Contained(e))
        {
            errors++; Errors++;
            Log.Info($"SCRIPT: {file}: {Describe(e)}");
            return false;
        }
        finally { _currentFile = ""; }
    }

    /// <summary>Runs one Lua entry with a fresh instruction budget. Our functions never await, so the call completes synchronously.</summary>
    private T Run<T>(ValueTask<T> task)
    {
        if (!task.IsCompleted) throw new InvalidOperationException("a script call did not finish synchronously");
        return task.Result;
    }

    private void Run(Func<ValueTask<LuaValue[]>> start)
    {
        _budget = Math.Max(1, _options.InstructionBudget / HookInterval); _exhausted = false;
        Run(start());
    }

    /// <summary>A script must never take the server down: every failure of a script call (Lua errors, the budget, and any .NET
    /// exception a server function or the interpreter throws) is logged and contained. Only out-of-memory is not swallowed.</summary>
    private static bool Contained(Exception e) => e is not OutOfMemoryException;

    private static bool IsScriptError(Exception e) => e is LuaRuntimeException or LuaParseException or LuaCompileException or LuaStackOverflowException
        or LuaCanceledException or ScriptBudgetException or InvalidCastException;

    private static string Describe(Exception e) => e switch
    {
        ScriptBudgetException => e.Message,
        LuaRuntimeException { InnerException: ScriptBudgetException inner } => inner.Message,
        _ when e.InnerException is ScriptBudgetException inner => inner.Message,
        _ when IsScriptError(e) => e.Message,
        _ => $"{e.GetType().Name}: {e.Message}",
    };

    // ---- the Lua state ----------------------------------------------------------------------------------------------------

    private LuaState CreateState()
    {
        var state = LuaState.Create();
        state.OpenBasicLibrary(); state.OpenStringLibrary(); state.OpenTableLibrary(); state.OpenMathLibrary(); state.OpenBitwiseLibrary();
        foreach (var name in (ReadOnlySpan<string>)["dofile", "loadfile", "load", "collectgarbage"]) state.Environment[name] = LuaValue.Nil;
        // string.rep can build a huge string in one instruction: cap its result (the budget cannot see it).
        var strings = state.Environment["string"].Read<LuaTable>();
        var rep = strings["rep"].Read<LuaFunction>();
        strings["rep"] = new LuaFunction("rep", async (c, ct) =>
        {
            var length = c.HasArgument(0) ? c.GetArgument(0).ToString().Length : 0;
            var count = c.HasArgument(1) && c.GetArgument(1).Type == LuaValueType.Number ? c.GetArgument<double>(1) : 0;
            var separator = c.HasArgument(2) ? c.GetArgument(2).ToString().Length : 0;
            if (count > 0 && (length + (double)separator) * count > _options.MaxStringChars)
                throw new ScriptBudgetException($"string.rep result larger than {_options.MaxStringChars:N0} characters");
            var results = await c.State.CallAsync(rep, c.Arguments, ct).ConfigureAwait(false);
            return c.Return(results);
        });
        state.Environment["print"] = Fn("print", c =>
        {
            var parts = new string[c.ArgumentCount];
            for (var i = 0; i < parts.Length; i++) parts[i] = c.GetArgument(i).ToString();
            Log.Info($"SCRIPT {_currentFile}: {string.Join('\t', parts)}");
            return c.Return();
        });
        // The budget: every HookInterval instructions; once exhausted it keeps failing until the entry call returns, so a pcall
        // around an endless loop cannot swallow it for long.
        state.SetHook(Fn("budget", c =>
        {
            if (_exhausted || --_budget < 0)
            {
                _exhausted = true;
                throw new ScriptBudgetException(BudgetMessage);
            }
            return c.Return();
        }), "", HookInterval);
        // pcall/xpcall must not swallow the budget: once it is exhausted they rethrow instead of returning false.
        foreach (var name in (ReadOnlySpan<string>)["pcall", "xpcall"])
        {
            var original = state.Environment[name].Read<LuaFunction>();
            state.Environment[name] = new LuaFunction(name, async (c, ct) =>
            {
                if (_exhausted) throw new ScriptBudgetException(BudgetMessage);
                var results = await c.State.CallAsync(original, c.Arguments, ct).ConfigureAwait(false);
                if (_exhausted) throw new ScriptBudgetException(BudgetMessage);
                return c.Return(results);
            });
        }
        state.Environment["server"] = ServerTable();
        state.Environment["net"] = NetTable();
        return state;
    }

    private string BudgetMessage => $"stopped: more than {_options.InstructionBudget:N0} instructions in one call (endless loop?)";

    private LuaTable ServerTable()
    {
        var server = new LuaTable();
        server["on"] = Fn("on", c =>
        {
            var name = c.GetArgument<string>(0);
            var function = c.GetArgument<LuaFunction>(1);
            if (!_handlers.TryGetValue(name, out var list)) _handlers[name] = list = new();
            list.Add(new Handler { Function = function, File = _currentFile });
            return c.Return();
        });
        server["every"] = Fn("every", c => AddTimer(c, repeat: true));
        server["after"] = Fn("after", c => AddTimer(c, repeat: false));
        ScriptMessagingApi.Register(server, _server, () => _currentFile);
        ScriptPlayerApi.Register(server, _server, PlayerTable);
        ScriptStorageApi.Register(server, () => CurrentStore, _options);
        ScriptWorldApi.Register(server, _server);
        ScriptLootApi.Register(server, _server);
        ScriptWebApi.Register(server, _options, Register, DescribeMod);
        ScriptStorageApi.RegisterLeaderboard(server, () => CurrentStore);
        server["random"] = Fn("random", c =>
        {
            if (!c.HasArgument(0)) return c.Return(Random.Shared.NextDouble());
            var low = c.HasArgument(1) ? (int)c.GetArgument<double>(0) : 1;
            var high = (int)c.GetArgument<double>(c.HasArgument(1) ? 1 : 0);
            return c.Return(high < low ? low : Random.Shared.Next(low, high + 1));
        });
        AddEvents(server);                                                  // server.emit, server.events (ScriptHost.Events.cs)
        AddDurable(server);                                                 // server.flush (ScriptHost.Durable.cs)
        return server;
    }

    private int AddTimer(LuaFunctionExecutionContext c, bool repeat)
    {
        var seconds = Math.Max(0.05, c.GetArgument<double>(0));
        var interval = (long)(seconds * 1000);
        _newTimers.Add(new Timer { Function = c.GetArgument<LuaFunction>(1), File = _currentFile, DueMs = _server.NowMs + interval, IntervalMs = repeat ? interval : 0 });
        return c.Return();
    }

    /// <summary>A player for Lua: no account name, no lobby id, no owner key. <c>uid</c> is an HMAC of the hero's identity with this
    /// server's own secret: stable across sessions on this server, useless anywhere else.</summary>
    private LuaTable PlayerTable(ScriptPlayer p)
    {
        var character = ModStore.DisplayName(p.Character ?? p.Name);
        return new(0, 13)
        {
            ["slot"] = p.Slot, ["name"] = character, ["character"] = character, ["uid"] = Uid(p.Key), ["class"] = p.Class, ["level"] = p.Level,
            ["in_game"] = p.InGame, ["host"] = p.IsHost, ["online"] = p.OnlineSeconds, ["sector"] = p.Sector, ["x"] = p.X, ["y"] = p.Y,
            // the lobby account (all heroes of it share it), opaque like uid; absent for players without a lobby identity
            ["account"] = p.LobbyId is not (0 or -1) ? Uid("acct:" + p.LobbyId) : LuaValue.Nil,
        };
    }

    private byte[]? _uidSecret;

    /// <summary>The opaque per-server identity of a hero: HMAC-SHA256(server secret, owner key), 16 bytes as hex. The secret is
    /// created once in the data folder (<c>.uid-secret</c>), so ids stay stable across restarts of this server.</summary>
    public string Uid(string key)
    {
        _uidSecret ??= LoadSecret();
        var hash = System.Security.Cryptography.HMACSHA256.HashData(_uidSecret, System.Text.Encoding.UTF8.GetBytes(key));
        return Convert.ToHexStringLower(hash.AsSpan(0, 16));
    }

    private byte[] LoadSecret()
    {
        var path = Path.Combine(_options.DataDirectory, ".uid-secret");
        try
        {
            if (File.Exists(path) && Convert.FromHexString(File.ReadAllText(path).Trim()) is { Length: >= 32 } existing) return existing;
            var created = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
            ModStore.EnsureFolder(_options.DataDirectory);
            // Owner-only on Unix (0600); Windows gives the file the folder's ACL.
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(path, options)) stream.Write(System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(created)));
            return created;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            Log.Info($"SCRIPT: uid secret not stored ({e.Message}); player uids change at the next start.");
            return System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        }
    }
}

/// <summary>A script call ran out of its instruction budget.</summary>
public sealed class ScriptBudgetException(string message) : Exception(message);
