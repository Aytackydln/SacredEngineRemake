using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Retains ordered Init trigger commands while the participant waits for native grants and sends.</summary>
internal sealed class WorldParticipantSectorTriggers(GoldWorldReplica replicas) : IWorldScriptTriggerRegistry
{
    private readonly List<(SacredScriptTriggerCreation? Creation, SacredScriptTriggerPatch? Patch)> _commands = [];
    private bool _requested;
    private bool _sending;
    public bool HasPending => _commands.Count != 0;
    public Action? Staged { get; init; }
    public IReadOnlyDictionary<uint, GoldWorldTriggerState> Records => replicas.WorldTriggers.Records;
    public IReadOnlyDictionary<uint, uint> Patches => replicas.WorldBanks.TriggerPatches.Mappings;
    public IReadOnlyList<(ushort Sector, SacredScriptPosition Position)> PendingPositions =>
        replicas.WorldBanks.TriggerPatches.Positions.Select(row => (row.Sector, new SacredScriptPosition(row.X, row.Y, row.Surface))).ToArray();
    public uint? Find(string name) => replicas.ScriptResources.FindName(name)?.TriggerReference;

    public void Create(SacredScriptTriggerCreation creation, byte? publishingOwner)
    {
        if (publishingOwner != replicas.LocalPlayerSlot || creation.NativeFlags != 0x81 || creation.State != 0 ||
            creation.Name.Length >= 64 || creation.Name.Any(value => value == 0 || value > byte.MaxValue))
            throw new NotSupportedException("Participant Init requires its authored closed trigger and current slot.");
        _commands.Add((creation, null));
        Staged?.Invoke();
    }

    public void StagePatch(WorldScriptExecutionContext context, SacredScriptTriggerPatch patch)
    {
        var coord = context.CurrentSector?.Coordinate ?? throw new InvalidOperationException("Trigger patch needs the executing Init sector.");
        if (patch.Cells.Count > GoldTriggerPatchCodec.Capacity || patch.Cells.Any(cell =>
                cell.Z != 0 || cell.X < 0 || cell.Y < 0 ||
                cell.X / Sector.TileCount != coord.X || cell.Y / Sector.TileCount != coord.Y))
            throw new NotSupportedException("Participant Init requires its compared outdoor trigger cells in the current sector.");
        if (Find(patch.Name) is null or 0 or uint.MaxValue &&
            !_commands.Any(command => command.Creation is { } creation && WorldScriptNameComparer.Instance.Equals(creation.Name, patch.Name)))
            throw new InvalidDataException($"Trigger patch '{patch.Name}' has no received or queued trigger.");
        _commands.Add((null, patch));
        Staged?.Invoke();
    }

    public void Patch(SacredScriptTriggerPatch patch, Action<SacredScriptPosition>? markTile) =>
        throw new InvalidOperationException("Participant trigger patches require the active Init callback.");

    public bool CompleteBatch(WorldParticipantPublications publications, int count)
    {
        if (_sending)
        {
            if (!publications.IsComplete || replicas.WorldBanks.TriggerPatches.PendingTileCount != 0) return false;
            _sending = false;
            return true;
        }
        var owner = replicas.LocalPlayerSlot;
        var grants = replicas.TriggerReferences;
        var commands = _commands.GetRange(0, count);
        if (grants.Available < commands.Count(command => command.Creation is not null))
        {
            if (!_requested)
            {
                publications.Send(grants.CreateRequest(owner, replicas.WorldTriggers.TableBound));
                _requested = true;
            }
            _ = publications.IsComplete;
            return false;
        }
        if (replicas.WorldTriggers.Pending.Count != 0)
            throw new NotSupportedException("Participant trigger creation requires committed preceding trigger effects.");
        foreach (var command in commands)
        {
            if (command.Creation is { } creation)
            {
                if (!grants.TryAllocate(out var reference)) throw new InvalidDataException("SetTrigger requires an actual trigger grant.");
                publications.Send(GoldWorldTriggerCodec.Create(owner, reference, creation.NativeFlags, creation.State, creation.Name), applyLocally: true);
                if (!Records.ContainsKey(reference)) throw new InvalidOperationException("Granted trigger did not register in the current world.");
            }
            else if (command.Patch is { } patch)
            {
                var reference = Find(patch.Name) ?? throw new InvalidDataException("Trigger patch lost its registered name.");
                var cells = patch.Cells.Select(cell => new GoldTriggerPatchCell(cell.X, cell.Y, cell.Z)).ToArray();
                publications.Send(GoldTriggerPatchCodec.CreateNormalized(owner, reference, cells), applyLocally: true);
            }
        }
        _commands.RemoveRange(0, count);
        _requested = false;
        _sending = true;
        return false;
    }
}
