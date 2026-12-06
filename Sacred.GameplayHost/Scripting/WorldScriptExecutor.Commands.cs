using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;

namespace Sacred.GameplayHost.Scripting;

public sealed partial class WorldScriptExecutor
{
    private void Dispatch(SacredScriptCommand command, CancellationToken cancellationToken)
    {
        switch (command.Opcode)
        {
            case SacredScriptControlOpcodes.Nop: break;
            case SacredScriptCommandHeaderLayout.CreateObjectOpcode when _context.ObjectWorld is not null:
                _context.ObjectWorld.Create(_context, command);
                break;
            case SacredScriptCreateCreature.Opcode when _context.CreatureWorld is not null:
                _context.CreatureWorld.Create(_context, command);
                WorldScriptVariableCallerEffects.CompleteCreature(_context, command);
                break;
            case SacredScriptDoorOpcodes.SetObjectState when _context.CreatureWorld is IWorldScriptObjectStateWorld objectState:
                objectState.SetObjectState(_context,command);
                break;
            case SacredScriptCommandHeaderLayout.SetCreatureStateOpcode when _context.CreatureWorld is IWorldScriptCreatureStateWorld state:
                state.SetState(_context,command);
                break;
            case SacredScriptExecutionOpcodes.SetCreatureBaseAttribute when _context.CreatureWorld is IWorldScriptCreatureAttributeWorld attributes:
                attributes.SetBaseAttribute(_context, command);
                break;
            case SacredScriptExecutionOpcodes.SetCreatureHitPoints when _context.CreatureWorld is IWorldScriptCreatureHealthWorld health:
                health.SetHitPoints(_context, command);
                break;
            case SacredScriptCommandHeaderLayout.EquipItemOpcode when _context.CreatureWorld is IWorldScriptEquipmentWorld equipment:
                equipment.Equip(_context, command);
                break;
            case SacredScriptExecutionOpcodes.QuestBook:
                WorldScriptQuestBook.Apply(_context,command);
                break;
            case SacredScriptExecutionOpcodes.QuestCompassPosition:
                WorldScriptQuestCompass.Apply(_context, command);
                break;
            case SacredScriptExecutionOpcodes.QuestCompassObject:
                WorldScriptQuestObjectCompass.Apply(_context, command);
                break;
            case SacredScriptExecutionOpcodes.PlayerInformation:
                WorldScriptPlayerInformation.Apply(_context, command);
                break;
            case SacredScriptExecutionOpcodes.Popup:
                WorldScriptPopup.Apply(_context, command);
                break;
            case SacredScriptExecutionOpcodes.TriggerQuest:
                WorldScriptQuestTrigger.Apply(_context,command,
                    index=>WorldScriptEmptyFunctionResult.Invoke(_context,index,callback=>Invoke(callback,cancellationToken)),
                    index=>Invoke(index,cancellationToken));
                break;
            case SacredScriptExecutionOpcodes.ActivateQuest:
                if (_context.Quests is null) throw new InvalidDataException("Quest activation requires the original quest table.");
                if (_context.IsInitializingRegion)
                {
                    _context.Quests.ExecuteRegion(command, _context, index =>
                    {
                        // Native false returns for zero/out-of-range
                        // callbacks are ignored by quest activation.
                        if (index != 0 && (uint)index < _context.Functions.Count) Invoke(index, cancellationToken);
                    });
                    break;
                }
                _context.Quests.ExecuteAssociated(command, _context.IsExecutingStartup, _context.AssociatedCreatureReference,
                    (index, reference) =>
                    {
                        if (reference == 0) Invoke(index, cancellationToken);
                        else InvokeAssociatedCreature(index, reference, cancellationToken);
                    });
                break;
            case SacredScriptExecutionOpcodes.CallFunction:
                Call(command, cancellationToken);
                break;
            default:
                if (!WorldScriptSectorHandlers.Execute(_context, command) &&
                    !WorldScriptDefinitionHandlers.Execute(_context, command) && _worldHandler?.Invoke(_context, command) != true)
                    throw new InvalidDataException($"Missing world handler for opcode {command.Opcode}.");
                break;
        }
    }

    private void Call(SacredScriptCommand command, CancellationToken cancellationToken)
    {
        var operands = SacredScriptOperandReader.Read(command);
        if (operands.Count != 1 || operands[0].Kind != SacredScriptArgumentKind.NullTerminatedString)
            throw new InvalidDataException("Function call requires native object/resource association semantics for these operands.");
        Invoke(_context.FindFunction(WorldScriptOperands.Text(operands[0])), cancellationToken);
    }
}
