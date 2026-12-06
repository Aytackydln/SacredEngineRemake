namespace Sacred.GameServer.Scripting;

/// <summary>What scripts can do on the server. Implemented by the game server; called on the game loop thread only.</summary>
public partial interface IScriptServer
{
    long NowMs { get; }
    IReadOnlyList<ScriptPlayer> Players();
    ScriptPlayer? Player(int slot);
    /// <summary>Server chat line to everybody.</summary>
    void Broadcast(string text);
    /// <summary>Private server chat line to one player.</summary>
    void Message(int slot, string text);
    /// <summary>Runs after the current script call returns (removing a player fires "leave" itself).</summary>
    void Kick(int slot, string reason);
    /// <summary>Generates equipment for the player and drops it next to its hero; null with <paramref name="error"/> on failure.</summary>
    ScriptDrop? DropItem(int slot, in ScriptLootRequest request, out string? error);
    /// <summary>The game's name of a creature type, null when unknown or the game's tables were not read.</summary>
    string? CreatureName(uint type) => null;
    /// <summary>The game's (base) name of an item type, null when unknown or the game's tables were not read.</summary>
    string? ItemName(uint type) => null;
    /// <summary>The sector grid cell (x, y) of a sector id from the game's sector index; null without --game-dir or for an unknown id.</summary>
    (int X, int Y)? SectorCell(uint id) => null;
    /// <summary>The sector id at a grid cell, 0 for none (or without --game-dir).</summary>
    uint SectorAt(int cellX, int cellY) => 0;
    /// <summary>The id of the game region (0: none) the sector lies in, from the game files (sectors.keyx and bin/Balance.bin).</summary>
    int SectorRegion(int sector) => 0;
    /// <summary>The game's regions (id, name, sector count); empty without --game-dir.</summary>
    IReadOnlyList<ScriptRegion> Regions() => [];
    /// <summary>The sector ids of a region, ascending.</summary>
    IReadOnlyList<uint> RegionSectors(int region) => [];
    /// <summary>The slot of the player whose game owns the sector (the one that runs its monsters), 0 for none.</summary>
    int SectorOwner(int sector) => 0;
    /// <summary>Drops a gold pile of <paramref name="amount"/> (1..<see cref="GoldPile.MaximumAmount"/>) next to the player's hero.</summary>
    ScriptDrop? DropGold(int slot, uint amount, out string? error);
    /// <summary>The server's view of the hero in <paramref name="slot"/> (skills, equipment, quest pairs); null when the server does not keep
    /// hero state (it needs the web UI or --authoritative) or has nothing of this hero yet.</summary>
    ScriptHero? Hero(int slot) => null;
    // ---- custom net messages (the net table; the defaults: not available) ----------------------------------------------------
    /// <summary>Registers a channel for scripts; returns its id. Throws ArgumentException for a bad name or an id collision.</summary>
    uint NetRegister(string name, bool serverOnly) => throw new NotSupportedException("custom net messages are not available");
    /// <summary>The scripts reloaded: forget the channels they registered.</summary>
    void NetReset() { }
    bool NetSupports(int slot) => false;
    /// <summary>"custom", "chat" or null: how net channel messages reach the player.</summary>
    string? NetTransport(int slot) => null;
    /// <summary>Sends a message to the player in <paramref name="slot"/> (0: every player that supports them); the number of players reached.</summary>
    int NetSend(int slot, uint channel, bool json, byte[] data, out string? error) { error = "custom net messages are not available"; return 0; }
    /// <summary>Lua instructions one net handler may run.</summary>
    int NetHandlerBudget => 200_000;
}
