using Sacred.Assets.GameBin;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Original post-StartCode campaign selection and actor scope. A non-null
/// argument requires the actual entered factory owner and retained initialization
/// inputs. Other caller/handler profiles remain guarded independently.</summary>
public sealed class WorldScriptPostStartup(WorldScriptExecutionContext context)
{
    public const string CampaignCallback = "MultiCampaign";
    private WorldScriptPostStartupInputs? _inputs;
    public WorldScriptPostStartupInvocation? Invocation { get; private set; }
    public bool IsCompleted { get; private set; }
    internal Func<IDisposable>? EnterBoundActorScope { get; set; }
    public bool RequiresActorBinding => Invocation is { RequiresActorBinding: true } && !IsCompleted;

    /// <summary>Gold 0x470BBE..0x470CBF. First complete C-locale name match wins;
    /// missing names and a false connection/campaign gate select no invocation.</summary>
    public static WorldScriptPostStartupInvocation? Resolve(bool multiplayer,
        WorldScriptPostStartupInputs inputs, IReadOnlyList<SacredScriptFunction> functions)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(functions);
        if (!multiplayer || !inputs.ConnectionPresent || !inputs.Connected || !GoldSessionGameFlagsCodec.IsCampaignGame(inputs.GameFlags)) return null;
        var index = WorldScriptFunctionLookup.FindFirst(functions, CampaignCallback);
        return index < 0 ? null : new(index, inputs.LocalActorReference);
    }

    public bool TryExecute(WorldScriptPostStartupInputs inputs, CancellationToken cancellationToken = default) =>
        TryExecute(inputs, cancellationToken, Console.WriteLine);

    internal bool TryExecute(WorldScriptPostStartupInputs inputs, CancellationToken cancellationToken, Action<string> log)
    {
        if (context.IsInvalidated) throw new InvalidOperationException("Discard the invalidated script context before post-startup work.");
        if (!context.StartupCompleted) throw new InvalidOperationException("Post-startup work requires completed StartCode and pool reload.");
        if (IsCompleted) throw new InvalidOperationException("Post-startup callback stage already completed.");
        if (cancellationToken.IsCancellationRequested)
        {
            context.IsInvalidated = true;
            cancellationToken.ThrowIfCancellationRequested();
        }
        if (_inputs is not null && _inputs != inputs)
            throw new InvalidOperationException("Post-startup inputs changed after invocation capture; discard stale work.");
        if (_inputs is null)
        {
            _inputs = inputs;
            Invocation = Resolve(context.Multiplayer, inputs, context.Functions);
        }
        if (Invocation is { RequiresActorBinding: true } pending && context.IsEnteredHeroReference?.Invoke(pending.ActorReference) != true)
        {
            log($"Post-startup campaign callback pending: function {pending.FunctionIndex}, actor {pending.ActorReference} needs native caller binding.");
            return false;
        }
        var previousStartup = context.IsExecutingStartup;
        using var boundInputs = Invocation is { ActorReference: not 0 } ? EnterBoundActorScope?.Invoke() : null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Invocation is { } invocation) InvokeSelectedCallback(invocation, cancellationToken, log);
            IsCompleted = true;
            log("Post-startup campaign callback stage complete; sector work and host readiness remain separate.");
            return true;
        }
        catch { context.IsInvalidated = true; throw; }
        finally { context.IsExecutingStartup = previousStartup; }
    }

    private void InvokeSelectedCallback(WorldScriptPostStartupInvocation invocation, CancellationToken cancellationToken,
        Action<string> log)
    {
        // Native multiplayer loader retains interpreter +0x14 through this call.
        context.IsExecutingStartup = true;
        log($"Post-startup campaign callback: function {invocation.FunctionIndex}, actor {invocation.ActorReference}.");
        var executor = new WorldScriptExecutor(context);
        if (invocation.ActorReference == 0) executor.Invoke(invocation.FunctionIndex, cancellationToken);
        else executor.InvokeAssociatedCreature(invocation.FunctionIndex, invocation.ActorReference, cancellationToken);
    }
}
