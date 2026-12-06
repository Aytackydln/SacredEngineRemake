using Lua;
using static Sacred.GameServer.Scripting.ScriptLuaValues;

namespace Sacred.GameServer.Scripting;

internal static class ScriptMessagingApi
{
    public static void Register(LuaTable server, IScriptServer game, Func<string> currentFile)
    {
        server["broadcast"] = Fn("broadcast", c => { game.Broadcast(c.GetArgument(0).ToString()); return c.Return(); });
        server["message"] = Fn("message", c => { if (SlotOf(c.GetArgument(0)) is var slot and > 0) game.Message(slot, c.GetArgument(1).ToString()); return c.Return(); });
        server["kick"] = Fn("kick", c => { if (SlotOf(c.GetArgument(0)) is var slot and > 0) game.Kick(slot, c.HasArgument(1) ? c.GetArgument(1).ToString() : ""); return c.Return(); });
        server["log"] = Fn("log", c => { Log.Info($"SCRIPT {currentFile()}: {c.GetArgument(0)}"); return c.Return(); });
        server["time"] = Fn("time", c => c.Return(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0));
    }
}
