namespace Sacred.GameplayHost.Networking;

/// <summary>One private, independently produced bank source. Null section means
/// an uncounted bank-1 global block. This is not a complete bank or upload.</summary>
public sealed record WorldHostBankSource(string Name, ushort Bank, int? Section,
    uint Count, ReadOnlyMemory<byte> Bytes, string? Blocker)
{
    internal static WorldHostBankSource Capture(string name, ushort bank, int? section, uint count, Func<byte[]> write)
    {
        try
        {
            return new(name, bank, section, count, write(), null);
        }
        catch (InvalidDataException error)
        {
            return new(name, bank, section, count, ReadOnlyMemory<byte>.Empty, error.Message);
        }
    }

    internal WorldHostBankSource RequireComplete() =>
        Blocker is { } blocker ? throw new InvalidDataException(blocker) : this;
}
