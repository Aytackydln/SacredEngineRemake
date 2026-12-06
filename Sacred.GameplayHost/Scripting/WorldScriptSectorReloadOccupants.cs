using Sacred.Core.Pak.Items;
using Sacred.GameplayHost.Equipment;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Collects retained world objects and rejects unmatched occupants before the reload mutates tiles.</summary>
internal sealed record WorldScriptSectorReloadOccupants(Dictionary<uint, WorldEquipmentInitialItem> QuestItems,
    Dictionary<uint, WorldScriptCreatedObject> Containers, Dictionary<uint, WorldScriptCreatedEffect> FixedEffects)
{
    public static WorldScriptSectorReloadOccupants Capture(uint sector, WorldScriptCreatureWorld world,
        WorldScriptCreatureAssets assets, WorldScriptExecutionContext context)
    {
        var items = world.EquipmentFactory.Items.Values.Where(item => item.Physical.Base.Sector == sector &&
            item.Physical.Base.Flags == 0x201 && item.Physical.Base.Surface == 0 && !item.Node.Active &&
            assets.Objects.GetItem(item.Physical.Base.ObjectType).ModelDesc.Category == SacredItemCategory.QuestItem)
            .ToDictionary(item => item.Physical.Base.ObjectReference);
        var containers = ((context.ObjectWorld as WorldScriptObjectWorld)?.Objects ?? [])
            .Where(value => value.BaseState.Sector == sector &&
                assets.Objects.GetItem(value.BaseState.ObjectType).ModelDesc.Category == SacredItemCategory.Container &&
                (WorldScriptGroundObjectSectorReload.Supports(value.BaseState) ||
                 (value.BaseState.Flags & ~0x10000u) == 0x201))
            .ToDictionary(value => value.BaseState.ObjectReference);
        var fixedEffects = world.Effects?.Created.Where(effect => effect.BaseState.Sector == sector &&
                world.Effects.IsGroundReloadEffect(effect))
            .ToDictionary(effect => effect.BaseState.ObjectReference) ?? [];
        var others = (context.ObjectWorld as WorldScriptObjectWorld)?.Objects.Select(value => value.BaseState)
            ?? Enumerable.Empty<GoldObjectBaseState>();
        others = others.Concat(world.EquipmentFactory.Items.Values.Select(value => value.Physical.Base));
        if (world.Effects is { } effects) others = others.Concat(effects.Created.Select(value => value.BaseState));
        var unsupported = others.Where(value => value.Sector == sector && (value.Flags & 2) == 0 &&
            !items.ContainsKey(value.ObjectReference) && !containers.ContainsKey(value.ObjectReference) &&
            !fixedEffects.ContainsKey(value.ObjectReference)).ToArray();
        if (unsupported.Length != 0)
            throw new NotSupportedException($"Script-position sector loading requires non-creature object re-placement in sector {sector}: " +
                string.Join(", ", unsupported.Select(value => $"ref {value.ObjectReference}/type {value.ObjectType}/surface {value.Surface}/flags 0x{value.Flags:X}")));
        return new(items, containers, fixedEffects);
    }
}
