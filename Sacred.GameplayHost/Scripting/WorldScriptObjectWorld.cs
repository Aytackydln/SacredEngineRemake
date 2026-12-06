using Sacred.Assets.Paks.Weapon;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Startup construction of container objects from original templates and granted IDs.
/// Unsupported families/effects fail before allocation; callbacks are retained in native use/take order.</summary>
public sealed partial class WorldScriptObjectWorld : IWorldScriptObjectWorld
{
    private readonly SacredObjectTemplateArchive _templates;
    private readonly GoldObjectReferencePool _references;
    private readonly SacredSectorGrid _sectors;
    private readonly IWorldScriptTriggerRegistry _triggers;
    private readonly byte _owner;
    private readonly WorldObjectAllocationCounter _allocationCounter;
    private readonly bool _hasActiveHero;
    private readonly List<WorldScriptCreatedObject> _objects = [];
    private readonly List<GoldObjectScriptCallback> _callbacks = [];
    public WorldScriptObjectWorld(SacredObjectTemplateArchive templates, GoldObjectReferencePool references,
        SacredSectorGrid sectors, WorldScriptTriggerRegistry triggers, byte owner, byte initialAllocationCounter, bool hasActiveHero)
        : this(templates, references, sectors, triggers, owner, new WorldObjectAllocationCounter(initialAllocationCounter), hasActiveHero) { }

    public WorldScriptObjectWorld(SacredObjectTemplateArchive templates, GoldObjectReferencePool references,
        SacredSectorGrid sectors, WorldScriptTriggerRegistry triggers, byte owner, WorldObjectAllocationCounter allocationCounter, bool hasActiveHero)
        : this(templates, references, sectors, (IWorldScriptTriggerRegistry)triggers, owner, allocationCounter, hasActiveHero) { }

    internal WorldScriptObjectWorld(SacredObjectTemplateArchive templates, GoldObjectReferencePool references,
        SacredSectorGrid sectors, IWorldScriptTriggerRegistry triggers, byte owner, WorldObjectAllocationCounter allocationCounter, bool hasActiveHero)
    {
        _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        _references = references ?? throw new ArgumentNullException(nameof(references));
        _sectors = sectors ?? throw new ArgumentNullException(nameof(sectors));
        _triggers = triggers ?? throw new ArgumentNullException(nameof(triggers));
        if (owner is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(owner));
        _owner = owner;
        _allocationCounter = allocationCounter ?? throw new ArgumentNullException(nameof(allocationCounter));
        _hasActiveHero = hasActiveHero;
        Objects = _objects.AsReadOnly();
        Callbacks = _callbacks.AsReadOnly();
    }
    public bool HasActiveHero => _hasActiveHero;
    public IReadOnlyList<WorldScriptCreatedObject> Objects { get; }
    public IReadOnlyList<GoldObjectScriptCallback> Callbacks { get; }
    /// <summary>Share this same session counter with NPC/equipment factories.</summary>
    public WorldObjectAllocationCounter AllocationCounter => _allocationCounter;
    public WorldScriptCreatureWorld? Creatures { get; set; }

    public void Create(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (context.IsEnteringSector)
        {
            var enteredSector = context.CurrentSector ?? throw new InvalidOperationException("Entered CreateObj needs its current sector.");
            if (TryGetEnteredDoor(command, out var door, out var descriptor))
                CreateEnteredDoor(context, command, enteredSector, door, descriptor);
            else
            {
                PrepareEntered(context, command, enteredSector);
                Creatures!.Effects!.CreateEntered(context, command, Creatures);
            }
            return;
        }
        CreateStartupObject(context, command);
    }

    internal void PrepareEntered(WorldScriptExecutionContext context, SacredScriptCommand command, WorldScriptSectorEnvironment environment)
    {
        if (TryGetEnteredDoor(command, out var door, out var descriptor))
        {
            _ = PrepareEnteredDoor(context, environment, door, descriptor);
            return;
        }
        var creation = WorldScriptEnteredFixedEffect.Read(command);
        if (_templates.GetItem(creation.TypeId).ModelDesc.Category != SacredItemCategory.Effect ||
            Creatures is not { Effects: { } effects } world)
            throw new NotSupportedException("Entered CreateObj requires its compared fixed Effect factory.");
        _ = effects.PrepareEntered(context, command, environment, world);
    }

    private void AppendCallback(WorldScriptExecutionContext context, GoldObjectScriptCallback callback)
    {
        _callbacks.Add(callback);
        context.ObjectCallbacks.Append(callback);
    }
}
