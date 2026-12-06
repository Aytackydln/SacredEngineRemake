using System.Text;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Applies movement trigger definitions and callback registration.</summary>
internal static class WorldScriptMovementCommands
{
    public static void DefineTrigger(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        string? name = null;
        SacredScriptPosition? first = null, last = null;
        foreach (var operand in SacredScriptOperandReader.Read(command))
        {
            if (operand.Kind == SacredScriptArgumentKind.NullTerminatedString) name = WorldScriptOperands.Text(operand);
            else if (operand.Kind is SacredScriptArgumentKind.TilePosition or SacredScriptArgumentKind.TriggerFirstCorner)
            {
                first = Position(operand);
                last ??= first;
            }
            else if (operand.Kind == SacredScriptArgumentKind.TriggerLastCorner)
            {
                last = Position(operand);
                first ??= new(last.Value.X, last.Value.Y, 0);
            }
        }
        if (string.IsNullOrEmpty(name) || first is null) return;
        var trigger = new SacredBaseTriggerDefinition(Encoding.Latin1.GetBytes(name), first.Value, last ?? first.Value) { SourceOffset = command.FileOffset };
        if (context.IsInitializingRegion && context.Multiplayer && context.HasActiveHero == true && context.LocalPlayerSlot is >= 1 and <= 16)
        {
            if (context.CreatureWorld is not WorldScriptCreatureWorld creatures ||
                creatures.GetLiveRegionMovementTriggerSector(trigger.First, trigger.Last) is not { } sector)
                throw new NotSupportedException("Region movement-trigger publication requires a compared single-sector rectangle.");
            context.RegionScriptPublications.Add(GoldMovementTriggerInsertionCodec.Create((byte)context.LocalPlayerSlot.Value, sector, trigger));
        }
        context.AddTrigger(trigger);
        SacredScriptPosition Position(SacredScriptOperand operand) => operand.Position ??
            context.Definitions.ResolvePosition(WorldScriptOperands.Text(operand), context.Random, context.PositionAllowed);
    }

    public static void RegisterCallback(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        string? name = null;
        int? function = null;
        foreach (var operand in SacredScriptOperandReader.Read(command))
        {
            if (operand.Kind == SacredScriptArgumentKind.NullTerminatedString) name = WorldScriptOperands.Text(operand);
            else if (operand.Kind == SacredScriptArgumentKind.Integer) function = WorldScriptOperands.Integer(context, operand);
        }
        if (string.IsNullOrEmpty(name) || function is null) return;
        context.RegisterMovement(name, function.Value);
        // Gold OnMoveOver 0x4918DF clears 128 name bytes. Its byte 99 aliases
        // the next variable caller's suffix; no supplied name may overwrite it.
        if (SacredScriptOperandReader.Read(command)
            .Where(operand => operand.Kind == SacredScriptArgumentKind.NullTerminatedString)
            .All(operand => operand.Text!.Length < 100)) WorldScriptVariableCallerEffects.EstablishZero(context);
    }
}
