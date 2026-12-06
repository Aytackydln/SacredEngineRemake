using Sacred.GameServer.Web;

namespace Sacred.GameServer.Session;

/// <summary>Copies game-loop state into the overview and player list read by web threads.</summary>
internal sealed class GameServerAdminSnapshot(object gate, int maxSlots)
{
    private struct PlayerSnapshot
    {
        public bool Present;
        public byte Slot;
        public string Name, Address, Transport;
        public bool IsHost, InGame, Ready, PasswordAccepted;
        public uint LatencyMs;
        public long JoinedMs;
    }

    private readonly PlayerSnapshot[] _players = new PlayerSnapshot[maxSlots + 1];
    private readonly (PlayerSession? Owner, string Address, long JoinedMs)[] _addresses =
        new (PlayerSession?, string, long)[maxSlots + 1];
    private ServerOverview _overview =
        new("", 0, 0, 0, 0, 0, 0, false, false, false, false, 0, 0, 0, false, false, null, "remake");

    public void Publish(ReadOnlySpan<PlayerSession?> slots, long now, ServerOverview overview)
    {
        lock (gate)
        {
            for (var slot = 1; slot < _players.Length; slot++)
            {
                ref var entry = ref _players[slot];
                if (slots[slot] is not { } player || player.State < SessionState.SlotAssigned)
                {
                    entry.Present = false;
                    continue;
                }

                ref var cache = ref _addresses[slot];
                if (!ReferenceEquals(cache.Owner, player))
                {
                    var remote = player.Connection.RemoteEndPoint?.Address;
                    if (remote is { IsIPv4MappedToIPv6: true }) remote = remote.MapToIPv4();
                    cache = (player, remote?.ToString() ?? "?", now);
                }

                entry = new PlayerSnapshot
                {
                    Present = true,
                    Slot = (byte)slot,
                    Name = player.Name,
                    Address = cache.Address,
                    Transport = player.Connection.Transport,
                    IsHost = player.IsHost,
                    InGame = player.InGame,
                    Ready = player.Ready,
                    PasswordAccepted = player.PasswordAccepted,
                    LatencyMs = player.LatencyMs,
                    JoinedMs = cache.JoinedMs,
                };
            }
            _overview = overview;
        }
    }

    public ServerOverview Overview()
    {
        lock (gate) return _overview;
    }

    public IReadOnlyList<PlayerInfo> Players(long now)
    {
        var players = new List<PlayerInfo>(maxSlots);
        lock (gate)
        {
            foreach (var player in _players)
            {
                if (player.Present)
                    players.Add(new PlayerInfo(player.Slot, player.Name, player.Address, player.Transport, player.IsHost,
                        player.InGame, player.Ready, player.PasswordAccepted, player.LatencyMs, (now - player.JoinedMs) / 1000.0));
            }
        }
        return players;
    }
}
