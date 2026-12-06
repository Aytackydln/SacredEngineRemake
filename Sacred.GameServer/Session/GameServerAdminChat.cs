using System.Buffers.Binary;
using Sacred.GameServer.Web;

namespace Sacred.GameServer.Session;

/// <summary>Fixed-size chat history written by the game loop and read by the web UI.</summary>
internal sealed class GameServerAdminChat(object gate)
{
    private const int RingSize = 512;
    private const int TextChars = 128;
    private const int NameChars = 32;

    private sealed class ChatSlot
    {
        public long Id, TimeMs;
        public ChatKind Kind;
        public int From, To;
        public int NameLength, TextLength;
        public readonly char[] Name = new char[NameChars];
        public readonly char[] Text = new char[TextChars];
    }

    private readonly ChatSlot[] _entries = CreateRing();
    private long _head;

    public long Head => Volatile.Read(ref _head);

    /// <summary>Copies UTF-16LE chat from a packet into the ring without allocating.</summary>
    public void Record(ChatKind kind, int from, string name, int to, ReadOnlySpan<byte> utf16Text)
    {
        lock (gate)
        {
            var slot = NextSlot(kind, from, to);
            var count = 0;
            for (var i = 0; i + 1 < utf16Text.Length && count < TextChars; i += 2)
            {
                var c = BinaryPrimitives.ReadUInt16LittleEndian(utf16Text[i..]);
                if (c == 0) break;
                slot.Text[count++] = char.IsControl((char)c) ? ' ' : (char)c;
            }
            slot.TextLength = count;
            SetName(slot, name);
        }
    }

    public void Record(ChatKind kind, int from, string name, int to, string text)
    {
        lock (gate)
        {
            var slot = NextSlot(kind, from, to);
            slot.TextLength = Math.Min(text.Length, TextChars);
            text.CopyTo(0, slot.Text, 0, slot.TextLength);
            SetName(slot, name);
        }
    }

    public IReadOnlyList<ChatEntry> Since(long afterId, int max)
    {
        var entries = new List<ChatEntry>();
        lock (gate)
        {
            var head = _head;
            for (var id = Math.Max(afterId + 1, head - RingSize + 1); id <= head && entries.Count < max; id++)
            {
                var slot = _entries[(int)((id - 1) % RingSize)];
                entries.Add(new ChatEntry(slot.Id, slot.TimeMs, slot.Kind, slot.From,
                    new string(slot.Name, 0, slot.NameLength), slot.To, new string(slot.Text, 0, slot.TextLength)));
            }
        }
        return entries;
    }

    private ChatSlot NextSlot(ChatKind kind, int from, int to)
    {
        var id = _head + 1;
        var slot = _entries[(int)((id - 1) % RingSize)];
        slot.Id = id;
        slot.TimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        slot.Kind = kind;
        slot.From = from;
        slot.To = to;
        Volatile.Write(ref _head, id);
        return slot;
    }

    private static void SetName(ChatSlot slot, string name)
    {
        slot.NameLength = Math.Min(name.Length, NameChars);
        name.CopyTo(0, slot.Name, 0, slot.NameLength);
    }

    private static ChatSlot[] CreateRing()
    {
        var ring = new ChatSlot[RingSize];
        for (var i = 0; i < ring.Length; i++) ring[i] = new ChatSlot();
        return ring;
    }
}
