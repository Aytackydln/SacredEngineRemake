namespace Sacred.GameServer.Scripting;

/// <summary>A game region as scripts see it (server.regions()).</summary>
public sealed record ScriptRegion(int Id, string Key, string Name, int SectorCount, int KillsNeeded, bool Boss);

/// <summary>A player as scripts see it.</summary>
/// <remarks><see cref="Name"/> is the FIRSTCONTACT name and <see cref="Key"/>/<see cref="LobbyId"/> hold lobby identities: they never
/// reach Lua. Scripts get <see cref="Character"/> (the host strips the "account." prefix of lobby names) and an opaque per-server
/// <c>uid</c> derived from <see cref="Key"/>.</remarks>
public sealed record ScriptPlayer(int Slot, string Name, string Key, int Class, int Level, bool InGame, bool IsHost, int LobbyId, double OnlineSeconds = 0,
    string? Character = null, int Sector = 0, int X = 0, int Y = 0);

/// <summary>A defeated creature: its object reference, its type (Items.pak type), level and name (the game's text: the creature's own
/// name, else its type's; null without --game-dir) when the server knows them.</summary>
public readonly record struct ScriptMonster(uint Reference, uint Type, int Level, string? Name = null, int Sector = 0, int X = 0, int Y = 0);

/// <summary>An item that appeared on the ground (<c>server.on("drop")</c>): reference, type, level, rarity tier (0..15), filled sockets, price,
/// name (the item's own name, else its type's; null without --game-dir) and where (sector, x, y).</summary>
public readonly record struct ScriptItem(uint Reference, uint Type, int Level, int Rarity, int Sockets, long Price, string? Name, ushort Sector, int X, int Y);

/// <summary>What a script asked for with <c>server.drop_item</c>.</summary>
public readonly record struct ScriptLootRequest(int Level, int HeroClass, uint? Quality, Sacred.Core.Pak.Items.SacredItemCategory? Category, uint Seed);

/// <summary>An item a script dropped: reference, type, quality, generated name and category.</summary>
public sealed record ScriptDrop(uint Reference, uint Type, uint Quality, string Name, string Category);

/// <summary>A hero as <c>server.hero</c> gives it to scripts: the server's own view (<see cref="Sacred.GameServer.Web.HeroInfo"/>, the
/// same data as the web UI's /api/heroes) and the hero's quest pairs (the inventory stream's <c>[key][word04]</c> records).</summary>
public sealed record ScriptHero(Sacred.GameServer.Web.HeroInfo Info, (uint Key, uint Value)[] QuestPairs);
