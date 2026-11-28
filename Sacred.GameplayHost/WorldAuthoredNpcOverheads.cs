using Sacred.Assets.Executable;
using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Creature;
using Sacred.GameplayHost.Scripting;

namespace Sacred.GameplayHost;

/// <summary>Default overhead state for authored models before the scene has creature replicas.</summary>
internal sealed class WorldAuthoredNpcOverheads
{
    private readonly IReadOnlyList<SacredScriptDialog> _dialogs;
    private readonly SacredCreatureScriptServiceDefinitions? _services;
    private readonly Dictionary<string, SacredScriptDialogSelection> _startup;
    private readonly Dictionary<string, SacredScriptDialogSelection> _campaign;

    public WorldAuthoredNpcOverheads(IReadOnlyList<SacredScriptDialog> dialogs,
        IEnumerable<SacredScriptCommand> startup, IEnumerable<SacredScriptCommand> campaign,
        SacredCreatureScriptServiceDefinitions? services)
    {
        _dialogs = dialogs;
        _services = services;
        _startup = ReadDialogAssignments(startup);
        _campaign = ReadDialogAssignments(campaign);
    }

    public SacredAuthoredNpcOverheads? Read(SacredScriptCommand command)
    {
        var operands = SacredScriptOperandReader.Read(command);
        var name = operands.LastOrDefault(operand => operand.Kind == SacredScriptArgumentKind.NullTerminatedString).Text;
        var dialog = Resolve(ReadDialogSelection(operands));
        var services = 0u;
        if (_services is { } definitions)
        {
            foreach (var operand in operands)
            {
                switch (operand.Kind)
                {
                    case SacredScriptArgumentKind.CreatureTrader: services |= definitions.TraderFlags; break;
                    case SacredScriptArgumentKind.CreatureSmith: services |= definitions.SmithFlags; break;
                    case SacredScriptArgumentKind.CreatureComboMaster: services |= definitions.ComboMasterFlags; break;
                    case SacredScriptArgumentKind.CreatureHorseMerchant:
                        services |= definitions.HorseMerchantFlags;
                        dialog = definitions.HorseMerchantDialog;
                        break;
                }
            }
        }

        var flags = dialog > 0 ? SacredNpcOverheadState.DialogObjectFlag : 0;
        if (services != 0) flags |= _services!.DialogObjectFlags;
        var state = new SacredNpcOverheadState(flags, 0, services, dialog, 0);
        var offline = ApplyAssignment(state, name, _startup);
        var hosted = ApplyAssignment(offline, name, _campaign);
        if (offline.ObjectFlags == 0 && hosted.ObjectFlags == 0 && services == 0) return null;
        return new(CreateOverhead(offline), CreateOverhead(hosted));
    }

    private SacredAuthoredNpcOverhead CreateOverhead(SacredNpcOverheadState state) =>
        new(state, state.DialogIndex < _dialogs.Count ? _dialogs[(int)state.DialogIndex].Icon : null);

    private SacredNpcOverheadState ApplyAssignment(SacredNpcOverheadState state, string? name,
        Dictionary<string, SacredScriptDialogSelection> assignments)
    {
        if (name is null || !assignments.TryGetValue(name, out var selection)) return state;
        var dialog = Resolve(selection);
        var flags = dialog > 0 ? state.ObjectFlags | SacredNpcOverheadState.DialogObjectFlag
            : state.ObjectFlags & ~SacredNpcOverheadState.DialogObjectFlag;
        return state with { ObjectFlags = flags, DialogIndex = dialog };
    }

    private uint Resolve(SacredScriptDialogSelection? selection)
    {
        if (selection is null || selection.Number == 0) return 0;
        for (var slot = 0; slot < _dialogs.Count; slot++)
        {
            var record = _dialogs[slot];
            if (selection.Number is { } number ? record.Number == number
                : WorldScriptNameComparer.Instance.Equals(record.Name, selection.Name))
                return (uint)slot;
        }
        return 0;
    }

    private static Dictionary<string, SacredScriptDialogSelection> ReadDialogAssignments(IEnumerable<SacredScriptCommand> commands)
    {
        var assignments = new Dictionary<string, SacredScriptDialogSelection>(WorldScriptNameComparer.Instance);
        foreach (var command in commands)
        {
            if (command.Opcode != SacredScriptCommandHeaderLayout.SetCreatureStateOpcode) continue;
            IReadOnlyList<SacredScriptOperand> operands;
            try { operands = SacredScriptOperandReader.Read(command); }
            catch (InvalidDataException) { continue; }
            if (operands.Count > 0 && operands[0] is { Kind: SacredScriptArgumentKind.NullTerminatedString, Text: { } target } &&
                !target.Contains('$') && !WorldScriptNameComparer.Instance.Equals(target, "NON_UNIQUE") &&
                ReadDialogSelection(operands) is { } selection)
                assignments[target] = selection;
        }
        return assignments;
    }

    private static SacredScriptDialogSelection? ReadDialogSelection(IReadOnlyList<SacredScriptOperand> operands)
    {
        var operand = operands.LastOrDefault(value => value.Kind is SacredScriptArgumentKind.DialogRegistrationName
            or SacredScriptArgumentKind.DialogRegistrationNumber);
        return operand.Kind switch
        {
            SacredScriptArgumentKind.DialogRegistrationName => new(operand.Text, null),
            SacredScriptArgumentKind.DialogRegistrationNumber => new(null, checked((ushort)operand.Integer!.Value)),
            _ => null
        };
    }
}
