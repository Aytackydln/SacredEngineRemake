using Sacred.Core.GameBin.Scripts;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Applies received script banks to the retained participant context before sector work.</summary>
internal sealed class WorldParticipantScriptBanks(GoldWorldReplica replicas, WorldScriptExecutionContext context)
{
    private long _functionRevision = -1;

    public void Configure(ReadOnlySpan<byte> vectors, ReadOnlySpan<byte> definitions)
    {
        replicas.WorldBanks.Functions.Configure(vectors);
        // Received host definitions override the original DefPos baseline.
        replicas.WorldBanks.Definitions.Configure(WorldScriptDefinitions.Read(definitions)
            .Records.Select(row => SacredScriptDefinition.FromPayload(row.ToPayload())));
    }

    public void ApplyPending()
    {
        var functions = replicas.WorldBanks.Functions;
        if (_functionRevision != functions.Revision)
        {
            WorldNetworkScriptFunctions.Apply(functions, context);
            _functionRevision = functions.Revision;
        }
        WorldNetworkScriptDefinitions.ApplyPending(replicas.WorldBanks.Definitions, context.Definitions);
        WorldNetworkMovementCallbacks.ApplyPending(replicas.WorldBanks.MovementCallbacks, context);
    }

    public void ImportVariables()
    {
        if (replicas.ScriptVariables.UnknownSlotCount != 0)
            throw new InvalidDataException("Native script-variable state has unknown slots; callback predicates cannot be resolved.");
        context.Variables.Import(replicas.ScriptVariables.Records.OrderBy(pair => pair.Key).Select(pair => pair.Value));
    }
}
