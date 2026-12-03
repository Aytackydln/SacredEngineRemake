using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;

namespace Sacred.GameplayHost.Scripting;

internal static class WorldScriptSectorHandlers
{
    public static bool Execute(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (command.Opcode == SacredScriptExecutionOpcodes.AddEquipmentPoolType)
        { context.EquipmentPools.Apply(command); return true; }
        if (command.Opcode == SacredScriptSpawnEquipmentLayout.Opcode)
        {
            context.AddSpawnEquipment(SacredScriptSpawnEquipment.Read(command));
            return true;
        }
        if (command.Opcode != SacredScriptExecutionOpcodes.SetSectorMonsterParameters) return false;
        var (count, minimum, maximum) = ReadMonsterParameters(command,
            operand => WorldScriptDefinitionHandlers.Integer(context, operand));
        // Native still parses operands when no current sector environment can be resolved.
        context.CurrentSector?.SetMonsterParameters(count, minimum, maximum);
        return true;
    }

    internal static bool HasLiteralMonsterParameters(SacredScriptCommand command) =>
        command.Opcode == SacredScriptExecutionOpcodes.SetSectorMonsterParameters &&
        SacredScriptOperandReader.Read(command).All(value => value.Kind == SacredScriptArgumentKind.Integer && value.Integer is not null);

    internal static (int Count, int Min, int Max) ReadMonsterParameters(SacredScriptCommand command,
        Func<SacredScriptOperand, int> resolve)
    {
        // Native clears the argument words, then uses the first three integer operands.
        var values = SacredScriptOperandReader.Read(command).Where(operand => operand.Kind == SacredScriptArgumentKind.Integer)
            .Select(resolve).ToArray();
        return (values.ElementAtOrDefault(0), values.ElementAtOrDefault(1), values.ElementAtOrDefault(2));
    }
}
