using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Applies authored trigger registration and patches through the current initialization services.</summary>
internal static class WorldScriptTriggerCommands
{
    public static void Register(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (SacredScriptTriggerCreationReader.Read(command) is { } creation)
        {
            if (creation.Name.Contains('$') || creation.Name.StartsWith(SacredScriptTriggerOpcodes.NamePrefix + "res:", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Trigger '{creation.Name}' requires native name resolution.");
            if (context.WorldTriggers is null)
                throw new InvalidDataException($"World-trigger allocation/registration is required for '{creation.Name}' (scope {creation.Scope}, state 0x{creation.State:X4}); load the original trigger table and use granted 0x154 IDs.");
            if (!context.IsExecutingStartup && !context.IsInitializingSector && !context.IsInitializingRegion)
                throw new NotSupportedException("SetTrigger publication requires its compared initialization scope.");
            context.WorldTriggers.Create(creation, context.IsExecutingStartup ? null :
                checked((byte)(context.LocalPlayerSlot ?? throw new InvalidDataException("Sector trigger publication needs the actual owner."))));
            if (context.CreatureWorld is WorldScriptCreatureWorld world)
            {
                var reference = context.WorldTriggers.Find(creation.Name) ??
                                throw new InvalidDataException("SetTrigger lost its registered trigger name.");
                world.Resources.RegisterTrigger(creation.Name, reference);
            }
            // Gold 0x49655B clears the live name buffer across the following
            // variable suffix. The supported registry limits names to 63 bytes.
            if (creation.Name.Length < 64) WorldScriptVariableCallerEffects.EstablishZero(context);
        }
    }

    public static void Patch(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (SacredScriptTriggerPatchReader.Read(command) is { } patch)
        {
            if (patch.Name.Contains('$') || patch.Name.StartsWith(SacredScriptTriggerOpcodes.NamePrefix + "res:", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Trigger '{patch.Name}' requires native name resolution.");
            if (context.WorldTriggers is null)
                throw new InvalidDataException("TriggerPatch requires world registration and the appropriate startup/live tile mutation handler.");
            if (context.IsExecutingStartup) context.WorldTriggers.Patch(patch, null);
            else if (context.IsInitializingSector && context.QueueSectorTriggerPatch is { } queuePatch)
                queuePatch(context, patch);
            else
            {
                if ((!context.IsInitializingSector && !context.IsInitializingRegion) || context.WorldTriggers is not WorldScriptTriggerRegistry registry ||
                    context.CreatureWorld is not WorldScriptCreatureWorld { Terrain: { } terrain })
                    throw new NotSupportedException("TriggerPatch requires its bound initialization terrain and publication services.");
                registry.PatchAndPublish(patch,checked((byte)(context.LocalPlayerSlot ??
                    throw new InvalidDataException("Trigger patch needs the actual owner."))), cell => terrain.MarkInitializingTrigger(context,cell));
            }
        }
    }
}
