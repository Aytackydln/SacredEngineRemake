using Sacred.Core.GameBin.Scripts;
using Sacred.GameplayHost.Scripting;

namespace Sacred.GameplayHost.Networking;

/// <summary>The interpreter +364 source for one explicit fresh-world operation.
/// Engine clears it before StartCode. The ordinary deferred CreateObj branch
/// appends descriptors in script order and retains them after sector entry.</summary>
public sealed class WorldHostSectorRestoreSource
{
    private readonly WorldHostStartupRequest _request;
    internal IReadOnlyList<SacredScriptSectorRestoreRecord> Records { get; private set; } = [];
    public int Count => Records.Count;

    private WorldHostSectorRestoreSource(WorldHostStartupRequest request)
    {
        request.RequireFreshWorld();
        _request = request;
    }

    internal static WorldHostSectorRestoreSource FromFreshWorld(WorldHostStartupRequest request) => new(request);

    internal void CaptureDeferredContainers(WorldScriptObjectWorld objects, WorldScriptTriggerRegistry triggers)
    {
        var records = new List<SacredScriptSectorRestoreRecord>();
        foreach (var container in objects.Objects)
        {
            var creation = container.Creation;
            if (creation.TakeScript is not { Length: > 0 } take || creation.TriggerReference is not { Length: > 0 } suffix ||
                creation.TilePosition is not { } tile) continue;
            var name = SacredScriptTriggerOpcodes.NamePrefix + suffix;
            if (triggers.Find(name) is null) continue;
            records.Add(new(creation.TypeId, tile.X, tile.Y, tile.Z, container.BaseState.Sector,
                creation.FacingDegrees is { } angle ? angle : -1, SacredScriptObjectCallbackLayout.TakePrefix + take, name));
        }
        Records = records.AsReadOnly();
    }

    internal byte[] WriteBankSection() => Records.SelectMany(row => row.ToPayload()).ToArray();

    internal void RequireFreshSource(WorldHostStartupRequest? request)
    {
        if (!ReferenceEquals(_request, request))
            throw new InvalidOperationException("Sector restoration requires the same explicit startup operation that reset its source.");
        _request.RequireFreshWorld();
    }
}
