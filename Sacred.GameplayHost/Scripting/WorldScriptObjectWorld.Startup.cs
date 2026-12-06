using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pak.Items;

namespace Sacred.GameplayHost.Scripting;

public sealed partial class WorldScriptObjectWorld
{
    private void CreateStartupObject(WorldScriptExecutionContext context, SacredScriptCommand command)
    {
        if (!context.IsExecutingStartup) throw new InvalidDataException("Live CreateObj requires sector/ownership dispatch.");
        if (_triggers is not WorldScriptTriggerRegistry startupTriggers)
            throw new InvalidOperationException("Startup CreateObj requires the host trigger registry.");
        var creation = SacredScriptObjectCreationReader.Read(command,
            name => context.Definitions.ResolvePosition(name, context.Random, context.PositionAllowed));
        if (creation.SecondaryName is not null && (context.ObjectActionFlags & 1) != 0)
            throw new InvalidDataException("CreateObj secondary-name association requires its native target lookup/deferred lifecycle before construction.");
        if (context.DeferredObjectStates.FindForCreation(creation.Name) is not null)
            throw new NotSupportedException($"CreateObj '{creation.Name}' requires queued open/lock target effects before construction.");
        // Native returns without creating anything if no type/placement was supplied.
        if (creation.TypeId == 0 || creation.TilePosition is null && creation.WorldPosition is null) return;
        var item = _templates.GetItem(creation.TypeId);
        if (item.ModelDesc.Category is SacredItemCategory.QuestItem or SacredItemCategory.Book or SacredItemCategory.Weapon or SacredItemCategory.Shield)
        {
            CreateStartupItem(context, command, creation, item);
            return;
        }
        if (item.ModelDesc.Category == SacredItemCategory.Effect)
        {
            CreateStartupEffect(context, command, creation, item);
            return;
        }
        if (creation.SecondaryName is not null)
            throw new InvalidDataException("CreateObj secondary-name association requires its compared category caller.");
        if (item.ModelDesc.Category != SacredItemCategory.Container)
            throw new InvalidDataException($"CreateObj type {creation.TypeId} requires the native {item.ModelDesc.Category} factory.");
        CreateStartupContainer(context, command, creation, item, startupTriggers);
    }

    private void CreateStartupItem(WorldScriptExecutionContext context, SacredScriptCommand command,
        SacredScriptCreateObject creation, ItemsPakEntry item)
    {
        if (_hasActiveHero && (item.ModelDesc.Category is not (SacredItemCategory.QuestItem or SacredItemCategory.Book or SacredItemCategory.Weapon) || Creatures?.Items.HasCurrentValueSource != true))
            throw new InvalidDataException("CreateObj item needs its compared current active-hero value source.");
        if (_hasActiveHero && item.ModelDesc.Category == SacredItemCategory.Weapon && context.CurrentSector is not null)
            throw new NotSupportedException("CreateObj weapon needs its current sector-callback environment lifecycle.");
        if (_hasActiveHero && (item.ModelDesc.Category is SacredItemCategory.QuestItem or SacredItemCategory.Book) &&
            creation.TilePosition is { } questTile && Creatures!.Terrain?.Tiles.IsLoaded(_sectors.GetSector(questTile.X, questTile.Y)) == true)
            throw new NotSupportedException("CreateObj item in a loaded sector requires its actual creation/placement lifecycle.");
        if ((item.ModelDesc.Category is SacredItemCategory.Weapon or SacredItemCategory.Shield) &&
            creation.TilePosition is { X: >= 0, Y: >= 0 } equipmentTile &&
            Creatures?.Terrain?.Tiles.IsLoaded(_sectors.GetSector(equipmentTile.X, equipmentTile.Y)) == true)
            throw new InvalidDataException("CreateObj ground equipment in a loaded sector requires its compared placement lifecycle.");
        var items = Creatures?.Items ?? throw new InvalidDataException("CreateObj item needs the shared initial item factory.");
        var itemCreation = items.Create(command, creation, item, Creatures!.ItemResources);
        foreach (var callback in itemCreation.Callbacks) AppendCallback(context, callback);
    }

    private void CreateStartupEffect(WorldScriptExecutionContext context, SacredScriptCommand command,
        SacredScriptCreateObject creation, ItemsPakEntry item)
    {
        var effects = Creatures?.Effects ?? throw new InvalidDataException("CreateObj Effect requires original definitions and an explicitly compared projection context.");
        if (creation.TilePosition is { X: >= 0, Y: >= 0 } effectTile &&
            Creatures?.Terrain?.Tiles.IsLoaded(_sectors.GetSector(effectTile.X, effectTile.Y)) == true)
            throw new InvalidDataException("CreateObj Effect in a loaded sector requires its compared tile-placement lifecycle.");
        effects.Create(command,creation,item,Creatures!.ItemResources,context.ObjectActionFlags,key=>Creatures.FindObject(key,context));
    }
}
