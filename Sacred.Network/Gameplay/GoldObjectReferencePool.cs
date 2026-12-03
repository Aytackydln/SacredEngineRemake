namespace Sacred.Network.Gameplay;

/// <summary>Session-local ordered 0x153 reservations. The host, hero and item producers must
/// consume one shared pool. Unpublished equipment probes return their grant at the tail.</summary>
public sealed class GoldObjectReferencePool
{
    private readonly Queue<uint> _available = [];
    private readonly HashSet<uint> _issued = [];
    private readonly Dictionary<uint, int> _allocated = [];
    private readonly HashSet<uint> _temporary = [];
    private int _allocationOrder;
    public int Available => _available.Count;
    public int Issued => _issued.Count;
    /// <summary>True only for an actual received reservation already consumed
    /// by this lifetime. Saved-object construction reuses its prepared IDs.</summary>
    public bool IsAllocated(uint reference) => _allocated.ContainsKey(reference);

    /// <summary>FIFO allocation order of an object from the currently consumed grant prefix.</summary>
    public int GetAllocationOrder(uint reference) => _allocated.TryGetValue(reference, out var order) ? order :
        throw new InvalidDataException($"Object {reference} has no consumed GameServer grant.");

    public void Apply(GoldReferenceBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var pending = new HashSet<uint>();
        foreach (var reference in batch.References)
            if (_issued.Contains(reference) || !pending.Add(reference))
                throw new InvalidDataException($"Repeated object reservation {reference}; the session's ownership is unresolved.");
        foreach (var reference in batch.References)
        {
            _issued.Add(reference);
            _available.Enqueue(reference);
        }
    }

    public bool TryAllocate(out uint reference)
    {
        if (!_available.TryDequeue(out reference)) return false;
        _allocated.Add(reference, _allocationOrder++);
        return true;
    }

    public bool TryAllocateProbe(out uint reference)
    {
        if (!TryAllocate(out reference)) return false;
        _temporary.Add(reference);
        return true;
    }

    public bool IsAllocatedProbe(uint reference) => _temporary.Contains(reference);

    public void ReturnProbe(uint reference)
    {
        if (!_temporary.Remove(reference)) throw new InvalidOperationException("Only an allocated equipment probe can return its reservation.");
        _allocated.Remove(reference);
        _available.Enqueue(reference);
    }
    /// <summary>Inspect a prospective character allocation without consuming it.
    /// The complete import validates before Consume commits this same prefix.</summary>
    public uint[] PeekAvailable(int count)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (count > Available) throw new InvalidDataException($"Character import needs {count} actual object references; only {Available} are available.");
        return _available.Take(count).ToArray();
    }
    /// <summary>Consume an already validated saved-character plan in native grant order.
    /// Validation precedes mutation so an inconsistent plan cannot partly drain the pool.</summary>
    public void Consume(ReadOnlySpan<uint> references)
    {
        if (!_available.Take(references.Length).SequenceEqual(references.ToArray()))
            throw new InvalidDataException("Saved-character references differ from the available native reservation order.");
        foreach (var reference in references) _ = TryAllocate(out _);
    }
    public void Clear() { _available.Clear(); _issued.Clear(); _allocated.Clear(); _temporary.Clear(); _allocationOrder = 0; }
}
