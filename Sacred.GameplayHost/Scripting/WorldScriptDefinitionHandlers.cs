using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Native definitions, variables and movement callback registration; object creation has a separate handler boundary.</summary>
internal static class WorldScriptDefinitionHandlers
{
    public static bool Execute(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        switch (command.Opcode)
        {
            case SacredScriptRegionLayout.SetOpcode:
            case SacredScriptRegionLayout.RemoveOpcode:
                (context.ScriptRegions ?? throw new InvalidDataException("SetRG requires original sector/resource services."))
                    .Apply(command,context.IsExecutingStartup,context.Multiplayer);
                return true;
            case SacredScriptExecutionOpcodes.StartPosition:
                _ = SacredScriptOperandReader.Read(command);
                if (!context.Multiplayer) throw new NotSupportedException("StartPosition requires its native single-player hero teleport lifecycle.");
                return true;
            case SacredScriptExecutionOpcodes.RandomVariable:
                WorldScriptRandomVariableHandler.Apply(context, command);
                return true;
            case SacredScriptExecutionOpcodes.SetVariableBits:
                WorldScriptBitVariableHandler.Apply(context, command);
                return true;
            case SacredScriptExecutionOpcodes.ClearVariableBits:
                WorldScriptEnteredVariableBits.Apply(context,command);
                return true;
            case SacredScriptExecutionOpcodes.AssociateDialog:
                context.DialogAssociations.Apply(context,command);
                return true;
            case SacredScriptExecutionOpcodes.CreateHideouts:
                if (context.Hideouts is null) throw new InvalidDataException("Hideout generation requires native resource and sector services.");
                context.Hideouts.Apply(context,command);
                return true;
            case WorldScriptMouseovers.Opcode:
                if (context.Mouseovers is null) throw new InvalidDataException("Mouseover registration requires original resources and startup terrain.");
                context.Mouseovers.Apply(context, command);
                return true;
            case SacredScriptPortalOpcodes.SetMapIcon:
                if (context.MapIcons is null) throw new InvalidDataException("SetMapIcon requires original resource lookup and world sector mapping.");
                context.MapIcons.Apply(command, context.IsExecutingStartup);
                return true;
            case SacredScriptExecutionOpcodes.SetStartupParameters:
                var values = SacredScriptOperandReader.Read(command).Where(operand => operand.Kind == SacredScriptArgumentKind.Integer)
                    .Select(operand => WorldScriptOperands.Integer(context, operand)).ToArray();
                context.StartupParameters.Set(values);
                return true;
            case SacredScriptRegistrationLayout.Opcode:
                context.Registrations.Append(command);
                return true;
            case SacredScriptTriggerOpcodes.SetTrigger:
                WorldScriptTriggerCommands.Register(context, command);
                return true;
            case SacredScriptTriggerOpcodes.TriggerPatch:
                WorldScriptTriggerCommands.Patch(context, command);
                return true;
            case SacredScriptExecutionOpcodes.SetVariable:
            case SacredScriptExecutionOpcodes.DefineVariable:
            case SacredScriptExecutionOpcodes.AddVariable:
                WorldScriptVariableCommands.Apply(context, command);
                return true;
            case SacredScriptExecutionOpcodes.DefinePosition:
            case SacredScriptExecutionOpcodes.DefinePoolPosition:
                WorldScriptPositionCommands.Define(context, command);
                return true;
            case SacredScriptPortalOpcodes.SetBaseTrigger:
                WorldScriptMovementCommands.DefineTrigger(context, command);
                return true;
            case SacredScriptPortalOpcodes.OnMoveOver:
                WorldScriptMovementCommands.RegisterCallback(context, command);
                return true;
            default:
                return false;
        }
    }
}
