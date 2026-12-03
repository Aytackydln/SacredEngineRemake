using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Protocol;

namespace Sacred.GameplayHost.Networking;

/// <summary>One first-instruction Enter callback, distinct from the complete
/// native EnterSector operation and its post-callback population/patch work.</summary>
public sealed class WorldHostSectorEntry
{
    private readonly WorldSectorPopulationCommand _population;
    private readonly WorldHostStartupState _startup;
    private readonly List<(int Offset, IReadOnlyList<GoldMessage> Messages)> _fills = [];
    private CancellationToken _token;
    private uint _callbackMilliseconds;
    public bool IsCompleted { get; private set; }
    public string? Blocker { get; private set; }
    public ushort? FunctionIndex { get; private set; }
    public int PopulationCommands => _population.ExecutedCommands;
    public int ClearedSchedules => _population.ClearedSchedules;
    public int FillActors => _fills.Sum(fill => fill.Messages.Count(message => message.Opcode == 0x16F));
    public IReadOnlyList<GoldMessage> Publications { get; private set; } = [];
    public int SentPublications { get; internal set; }
    internal int RequestedAtIssued { get; set; } = -1;
    internal int NeededReferences { get; private set; }

    internal WorldHostSectorEntry(WorldHostStartupState startup)
    {
        _startup = startup;
        _population = new(startup.PopulationDefinitions.Value, startup.PopulationBalance.Value)
        {
            ClockMilliseconds = () => _callbackMilliseconds,
            Fill = (context, command, input, weights) =>
            {
                var world = (WorldScriptCreatureWorld)context.CreatureWorld!;
                var messages = new List<GoldMessage>();
                world.FillPopulation(context, input, weights, _startup.PopulationBalance.Value, messages, _token);
                _fills.Add((command.FileOffset, messages));
            }
        };
    }

    internal bool TryRun(WorldScriptExecutionContext context, WorldScriptSectorEnvironment environment,
        uint setting, Func<string, uint?> bindings, int availableReferences, CancellationToken token)
    {
        if (IsCompleted) return true;
        token.ThrowIfCancellationRequested();
        _callbackMilliseconds = WorldSectorPopulationCommand.ReadPerformanceClock();
        _token = token;
        Blocker = null;
        NeededReferences = 0;
        FunctionIndex = WorldScriptSectorEntryCallback.Select(context, environment, bindings);
        if (FunctionIndex is { } index && index > 0 && index < context.Functions.Count)
        {
            var preview = environment.Snapshot();
            var function = context.Functions[index];
            foreach (var command in SacredCompiledScriptReader.Read(context.FunctionCode.Slice(function.Start, function.ByteLength)))
            {
                try
                {
                    if (command.Opcode is SacredScriptControlOpcodes.Stop or SacredScriptControlOpcodes.Nop) continue;
                    if (WorldScriptSectorHandlers.HasLiteralMonsterParameters(command))
                    {
                        var (density, min, max) = WorldScriptSectorHandlers.ReadMonsterParameters(command, operand => operand.Integer!.Value);
                        preview.SetMonsterParameters(density, min, max);
                        continue;
                    }
                    if (command.Opcode == SacredScriptSpawnEquipmentLayout.Opcode) { _ = SacredScriptSpawnEquipment.Read(command); continue; }
                    if (command.Opcode == SacredScriptCreateCreature.Opcode && context.CreatureWorld is WorldScriptCreatureWorld creatures)
                    {
                        if (!WorldScriptEnteredCreatureGate.CanSkip(context, command, setting, creatures.Resources, creatures.ResourceText))
                        {
                            NeededReferences += SacredScriptOperandReader.Read(command)
                                .Count(operand => operand.Kind == SacredScriptArgumentKind.TypeId && operand.Integer is > 0);
                            creatures.PrepareEnteredCreature(context, command, environment);
                        }
                        continue;
                    }
                    if (command.Opcode == SacredScriptPopulation.Opcode)
                    {
                        if (_population.SupportsEntry(command, setting, preview))
                        {
                            NeededReferences += _population.ReserveForEntry(command, setting, preview,
                                () => (WorldScriptCreatureWorld)context.CreatureWorld!);
                            continue;
                        }
                        Blocker = _population.EntryBlocker(command, setting, preview);
                    }
                    if (command.Opcode == 8 && context.ObjectWorld is WorldScriptObjectWorld objects)
                    { objects.PrepareEntered(context, command, environment); NeededReferences++; continue; }
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                { Blocker = error.Message; }
                Blocker = $"Sector Enter '{function.Name}' needs opcode {command.Opcode} at 0x{function.Start + command.FileOffset:X}; no body executed. {Blocker}";
                return false;
            }
        }
        if (availableReferences < NeededReferences)
        {
            Blocker = $"Sector Enter needs up to {NeededReferences} granted references; {availableReferences} available.";
            return false;
        }
        try
        {
            var creatures = context.CreatureWorld as WorldScriptCreatureWorld;
            var effects = creatures?.Effects;
            var priorCreatures = creatures?.Prepared.Count ?? 0;
            var priorEffects = effects?.Created.Count ?? 0;
            var objects = context.ObjectWorld as WorldScriptObjectWorld;
            var priorObjects = objects?.Objects.Count ?? 0;
            IsCompleted = WorldScriptSectorEntryCallback.TryInvoke(context, environment, setting, FunctionIndex, selected =>
            {
                if (selected == 0 || selected >= context.Functions.Count) return true;
                new WorldScriptExecutor(context, (state, command) =>
                {
                    if (command.Opcode != SacredScriptPopulation.Opcode) return false;
                    _population.Execute(state, command, setting); return true;
                }).Invoke(selected, token);
                return true;
            });
            if (IsCompleted)
            {
                var creaturePublications = creatures?.Prepared.Skip(priorCreatures)
                    .Select(value => (Offset: value.Blueprint.SourceOffset, Messages: value.Publications)) ?? [];
                var effectPublications = effects?.Created.Skip(priorEffects)
                    .Select(value => (Offset: value.SourceOffset, Messages: (IReadOnlyList<GoldMessage>)[value.Publication])) ?? [];
                var objectPublications = objects?.Objects.Skip(priorObjects)
                    .Select(value => (Offset: value.SourceOffset, Messages: value.EnteredPublications)) ?? [];
                Publications = creaturePublications.Concat(effectPublications).Concat(objectPublications).Concat(_fills).OrderBy(value => value.Offset)
                    .SelectMany(value => value.Messages).ToArray();
            }
            return IsCompleted;
        }
        catch { context.IsInvalidated = true; throw; }
    }
}
