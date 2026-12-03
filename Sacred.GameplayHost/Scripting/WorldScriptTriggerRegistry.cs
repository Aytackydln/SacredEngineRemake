using System.Collections.ObjectModel;
using Sacred.Assets.World;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Scripting;

/// <summary>File-derived trigger state and granted SetTrigger registrations.</summary>
public sealed class WorldScriptTriggerRegistry : IWorldScriptTriggerRegistry
{
    private readonly Dictionary<uint, GoldWorldTriggerState> _records = [];
    private readonly Dictionary<string, uint> _names = new(WorldScriptNameComparer.Instance);
    private readonly GoldTriggerReferencePool _grants;
    private readonly SacredSectorGrid? _sectors;
    private readonly Dictionary<uint, uint> _patches = [];
    private readonly List<(ushort Sector, SacredScriptPosition Position)> _pendingPositions = [];
    private readonly List<GoldMessage> _publications = [];
    private uint? _initialGrantGap;
    public IReadOnlyList<GoldMessage> Publications => _publications.AsReadOnly();
    internal uint AvailableReferences => _grants.Available;
    public WorldScriptTriggerRegistry(SacredWorldTriggerArchive source, GoldTriggerReferencePool grants, SacredSectorGrid? sectors = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _grants = grants ?? throw new ArgumentNullException(nameof(grants));
        _sectors = sectors;
        AuthoredTableBound = source.Header.TriggerCount;
        Count = AuthoredTableBound;
        for (uint i = 0; i < source.Records.Count; i++)
        {
            var row = source.Records[(int)i];
            _records.Add(i, new(row.Reference, row.Flags, row.State, row.Referent, row.Parameter));
        }
        Records = new ReadOnlyDictionary<uint, GoldWorldTriggerState>(_records);
        Patches = new ReadOnlyDictionary<uint, uint>(_patches);
        PendingPositions = _pendingPositions.AsReadOnly();
    }
    public uint AuthoredTableBound { get; }
    public uint Count { get; private set; }
    public uint UnknownSlotCount => Count - (uint)_records.Count;
    public IReadOnlyDictionary<uint, GoldWorldTriggerState> Records { get; }
    public IReadOnlyDictionary<uint, uint> Patches { get; }
    public IReadOnlyList<(ushort Sector, SacredScriptPosition Position)> PendingPositions { get; }
    public uint? Find(string name) => _names.TryGetValue(name, out var reference) ? reference : null;

    /// <summary>Only bank 1 section 6, in runtime slot order. Gold 0x63C910
    /// writes every slot, including opaque Reference values from original data.
    /// Missing growth slots cannot be filled from unproven caller scratch.</summary>
    public byte[] WriteBankSection() => WriteSection(null);

    internal byte[] WriteInitialHostBankSection()
    {
        // The first-host grant starts one past the installed table. Original uploads
        // serialize that unallocated slot as an empty record and keep all grants at their indices.
        var gap = _initialGrantGap is { } slot && UnknownSlotCount == 1 && !_records.ContainsKey(slot)
            ? _initialGrantGap : null;
        return WriteSection(gap);
    }

    private byte[] WriteSection(uint? emptySlot)
    {
        if (UnknownSlotCount != (emptySlot.HasValue ? 1u : 0u))
            throw new InvalidDataException($"Trigger bank section has {UnknownSlotCount} slots without native Reference provenance.");
        if (Count > int.MaxValue / SacredWorldTriggerLayout.SerializedSize)
            throw new InvalidDataException("Trigger bank section exceeds managed storage bounds.");
        var bytes = new byte[checked((int)Count * SacredWorldTriggerLayout.SerializedSize)];
        for (uint slot = 0; slot < Count; slot++)
        {
            var row = slot == emptySlot ? new GoldWorldTriggerState(0, 0, 0, 0, 0) : _records[slot];
            row.ToPayload().CopyTo(bytes, checked((int)slot * SacredWorldTriggerLayout.SerializedSize));
        }
        return bytes;
    }

    /// <summary>Gold CreateObj links the named trigger to the new object. It keeps the trigger
    /// name/reference and replaces its referent; repeated attachments therefore target the latest object.</summary>
    internal uint AttachObject(string suffix, uint objectReference)
    {
        var name = SacredScriptTriggerOpcodes.NamePrefix + suffix;
        if (!_names.TryGetValue(name, out var reference) || !_records.TryGetValue(reference, out var state)) return 0;
        _records[reference] = state with { Referent = objectReference };
        return reference;
    }

    internal void DetachObject(uint trigger, uint reference)
    {
        if (_records.TryGetValue(trigger, out var state) && state.Referent == reference)
            _records[trigger] = state with { Referent = 0 };
    }

    internal bool PrepareContainerAnimation(uint reference)
    {
        if (!_records.TryGetValue(reference, out var state) || (state.State & 0x8000) == 0) return false;
        // CreateObj with no explicit on/off operands sends animation event 0xAB.
        // Native 0x415F00 ORs the supplied mask, so bit 0 stays set when already present.
        return true;
    }

    public void Create(SacredScriptTriggerCreation creation, byte? publishingOwner)
    {
        if (creation.Name.Length >= 64) throw new InvalidDataException("Trigger name exceeds the native 64-byte registration storage.");
        if (!_grants.TryAllocate(out var reference))
            throw new InvalidDataException($"Trigger '{creation.Name}' needs a 0x154 grant using original Triggers.PAK bound {AuthoredTableBound}.");
        if (reference == uint.MaxValue) throw new InvalidDataException("Trigger reference cannot grow the native vector.");
        if (Count == AuthoredTableBound && reference > Count && reference - Count == 1)
            _initialGrantGap = Count;
        _records[reference] = new(reference, creation.NativeFlags, creation.State, 0, 0);
        Count = Math.Max(Count, reference + 1);
        // Native 0x464760 keeps an existing nonzero reference even though SetTrigger allocated another trigger.
        if (!_names.TryGetValue(creation.Name, out var current) || current == 0) _names[creation.Name] = reference;
        if (publishingOwner is { } owner)
            _publications.Add(GoldWorldTriggerCodec.Create(owner,reference,creation.NativeFlags,creation.State,creation.Name));
    }

    /// <summary>Gold startup 0x463F50: replace the packed cell mapping and queue tile positions.
    /// Duplicate mapping or queued XYZ ends the entire current command, including its remaining cells.</summary>
    public void Patch(SacredScriptTriggerPatch patch, Action<SacredScriptPosition>? markTile)
    {
        if (_sectors is null) throw new InvalidDataException("TriggerPatch requires the authored KEYX sector lookup.");
        if (!_names.TryGetValue(patch.Name, out var reference))
            throw new InvalidDataException($"Unresolved trigger '{patch.Name}'.");
        foreach (var cell in patch.Cells)
        {
            var surface = cell.Z < 2 ? 0u : unchecked((uint)cell.Z);
            var key = unchecked(((uint)cell.X << 14 | (uint)cell.Y) << 4 | surface);
            if (_patches.TryGetValue(key, out var current) && current == reference) return;
            _patches[key] = reference;
            if (_pendingPositions.Any(position => position.Position.X == cell.X && position.Position.Y == cell.Y &&
                unchecked((byte)position.Position.Z) == unchecked((byte)cell.Z))) return;
            _pendingPositions.Add((unchecked((ushort)_sectors.GetSector(cell.X, cell.Y)), cell with { Z = unchecked((byte)cell.Z) }));
            markTile?.Invoke(cell);
        }
    }

    internal void PatchAndPublish(SacredScriptTriggerPatch patch, byte owner, Action<SacredScriptPosition> markTile)
    {
        Patch(patch,markTile);
        // 49718C submits after 463F50, including its duplicate-cell early return.
        var reference = Find(patch.Name) ?? throw new InvalidDataException("Patch publication lost its registered trigger.");
        _publications.Add(GoldTriggerPatchCodec.CreateNormalized(owner,reference,
            patch.Cells.Select(cell => new GoldTriggerPatchCell(cell.X,cell.Y,cell.Z)).ToArray()));
    }
}
