using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.World.Stairs;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Applies position definitions and publishes supported region updates.</summary>
internal static class WorldScriptPositionCommands
{
    public static void Define(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        string? name = null;
        var parameters = new[] { -1, -1, -1, -1 };
        foreach (var operand in SacredScriptOperandReader.Read(command))
        {
            if (operand.Kind == SacredScriptArgumentKind.NullTerminatedString)
            {
                if (name is null or "") name = WorldScriptOperands.Text(operand);
                else
                {
                    var copy = context.Definitions.Find(WorldDefinitionKind.Position, WorldScriptOperands.Text(operand)) ??
                        throw new InvalidDataException($"Unresolved source position '{operand.Text}'.");
                    for (var i = 0; i < 3; i++) parameters[i] = copy.Parameter(i);
                }
            }
            else if (operand.Kind == SacredScriptArgumentKind.Integer)
            {
                var index = Array.IndexOf(parameters, -1);
                if (index >= 0) parameters[index] = WorldScriptOperands.Integer(context, operand);
            }
        }
        if (name is null) return;
        if (command.Opcode == SacredScriptExecutionOpcodes.DefinePosition)
        {
            var publish = context.IsInitializingRegion && context.Multiplayer && context.HasActiveHero == true &&
                context.LocalPlayerSlot is >= 1 and <= 16 && name.Length > 0 && parameters[0] != -1 && parameters[1] != -1;
            var wireIndex = publish ? context.Definitions.FindPositionIndex(name) : -1;
            context.Definitions.DefinePosition(name, parameters[0], parameters[1], parameters[2], parameters[3]);
            if (publish)
            {
                var row = context.Definitions.Records[wireIndex < 0 ? context.Definitions.Records.Count - 1 : wireIndex];
                context.RegionScriptPublications.Add(GoldScriptDefinitionCodec.CreateUpdate((byte)context.LocalPlayerSlot!.Value,
                    wireIndex < 0 ? GoldScriptDefinitionCodec.AppendIndex : (uint)wireIndex, SacredScriptDefinition.FromPayload(row.ToPayload())));
            }
            // Gold 0x4787C3/0x478812 writes the first Int32 parameter over the
            // following variable caller's +4..+7. Only a proven nonnumeric +7
            // byte closes atoi without needing the following scratch bytes.
            var operands = SacredScriptOperandReader.Read(command);
            if (name.Length < 64 && operands.Count > 0 &&
                operands[0].Kind == SacredScriptArgumentKind.NullTerminatedString &&
                operands.Skip(1).All(operand => operand.Kind == SacredScriptArgumentKind.Integer && operand.Integer is not null))
            {
                var first = unchecked((byte)(parameters[0] >> 24));
                if (first is not (>= (byte)'0' and <= (byte)'9') && first is not ((byte)'+' or (byte)'-' or (byte)' ') &&
                    first is not (>= 9 and <= 13)) WorldScriptVariableCallerEffects.EstablishZero(context);
            }
        }
        else context.Definitions.AppendPoolPosition(name, parameters[0], parameters[1], parameters[2], parameters[3]);
    }

    public static bool TryPreviewRegion(SacredScriptCommand command, WorldScriptDefinitions definitions)
    {
        var operands = SacredScriptOperandReader.Read(command);
        if (operands.Count is < 3 or > 5 || operands[0] is not
            { Kind: SacredScriptArgumentKind.NullTerminatedString, Text: { Length: > 0 and < 64 } name } ||
            name.Contains('$') || name.Contains("+Var(", StringComparison.Ordinal) || name.StartsWith("res:", StringComparison.OrdinalIgnoreCase) ||
            operands.Skip(1).Any(operand => operand.Kind != SacredScriptArgumentKind.Integer || operand.Integer is null or -1))
            return false;
        definitions.DefinePosition(name, operands[1].Integer!.Value, operands[2].Integer!.Value,
            operands.Count > 3 ? operands[3].Integer!.Value : -1, operands.Count > 4 ? operands[4].Integer!.Value : -1);
        return true;
    }
}
