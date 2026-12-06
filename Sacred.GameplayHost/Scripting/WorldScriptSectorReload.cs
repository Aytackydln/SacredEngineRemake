using System.Buffers.Binary;
using Sacred.Core.World;
using Sacred.Core.World.Sector;
using Sacred.GameplayHost.Equipment;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Reinserts supported objects into the loaded tile chains in native reference order.</summary>
internal sealed class WorldScriptSectorReload(WorldScriptCreatureWorld world, WorldScriptCreatureAssets assets,
    WorldScriptIndoorSurfaces? surfaces, WorldCreatureSectorMembership membership,
    Dictionary<uint, WorldScriptCreatedObject> groundObjects)
{
    public (SectorCoord Coordinate, int Actors, int QuestItems, int Containers) Reinsert(
        uint sector, byte[] tiles, WorldScriptExecutionContext context)
    {
        var (items, containers, fixedEffects) = WorldScriptSectorReloadOccupants.Capture(sector, world, assets, context);
        if (WorldScriptSectorReloadCells.HasWorldObjectLinks(tiles))
            throw new NotSupportedException("Initial script-position tiles require original authored dynamic-chain restoration.");
        if (!assets.Sectors.TryGetSector(sector, out var entry))
            throw new InvalidDataException("Loaded script-position sector is missing its KEYX record.");
        var actors = world.Factory.Actors.Values.Where(value => value.Base.Sector == sector && (value.Base.Flags & 2) == 0)
            .OrderBy(value => value.Base.ObjectReference).ToDictionary(value => value.Base.ObjectReference);

        foreach (var reference in actors.Keys.Concat(items.Keys).Concat(containers.Keys).Concat(fixedEffects.Keys).Order())
        {
            if (fixedEffects.TryGetValue(reference, out var effect))
                ReinsertEffect(reference, effect, entry, tiles);
            else if (items.TryGetValue(reference, out var item))
                ReinsertQuestItem(item, entry, tiles);
            else if (containers.TryGetValue(reference, out var container))
                ReinsertContainer(reference, container, entry, tiles);
            else
                ReinsertActor(actors[reference], entry, tiles);
        }
        return (SacredSectorCoordinates.ToGrid(entry), actors.Count, items.Count, containers.Count);
    }

    private void ReinsertEffect(uint reference, WorldScriptCreatedEffect effect, in KeyxSectorRecord entry, byte[] tiles)
    {
        var x = SacredWorldCoordinates.WorldToTile(effect.BaseState.X);
        var y = SacredWorldCoordinates.WorldToTile(effect.BaseState.Y);
        var offset = WorldScriptSectorReloadCells.OutdoorOffset(x, y, entry, "Reloaded fixed Effect is outside its original sector.");
        var tile = WldxTileRecord.FromBytes(tiles.AsSpan(offset));
        if (tile.Properties.Behavior != WldxTileBehavior.None)
            throw new NotSupportedException($"Reloaded fixed Effect requires its ground tile, found {tile.Properties.Behavior}.");
        world.Effects!.ReinsertGroundEffect(reference, tile.WorldObjectChainHeadId);
        WriteHead(tiles, offset, reference);
    }

    private static void ReinsertQuestItem(WorldEquipmentInitialItem item, in KeyxSectorRecord entry, byte[] tiles)
    {
        var x = SacredWorldCoordinates.WorldToTile(item.Physical.Base.X);
        var y = SacredWorldCoordinates.WorldToTile(item.Physical.Base.Y);
        var offset = WorldScriptSectorReloadCells.OutdoorOffset(x, y, entry, "Reloaded QuestItem is outside its sector.");
        var tile = WldxTileRecord.FromBytes(tiles.AsSpan(offset));
        var head = WorldScriptQuestItemSectorReload.Reinsert(item, tile, tile.WorldObjectChainHeadId);
        WriteHead(tiles, offset, head);
    }

    private void ReinsertContainer(uint reference, WorldScriptCreatedObject container, in KeyxSectorRecord entry, byte[] tiles)
    {
        var x = SacredWorldCoordinates.WorldToTile(container.BaseState.X);
        var y = SacredWorldCoordinates.WorldToTile(container.BaseState.Y);
        var offset = WorldScriptSectorReloadCells.OutdoorOffset(x, y, entry, "Reloaded Container is outside its sector.");
        var ground = WldxTileRecord.FromBytes(tiles.AsSpan(offset));
        var basis = WorldScriptElevatedObjectSectorReload.ResolveGroundSurface(container.BaseState, ground, surfaces, x, y);
        if (basis.Surface == 0)
        {
            container.NextOnTile = WorldScriptGroundObjectSectorReload.Next(basis, ground, ground.WorldObjectChainHeadId);
            WriteHead(tiles, offset, reference);
        }
        else
        {
            var indoor = surfaces ?? throw new NotSupportedException("Elevated Container reload requires original static/indoor grids.");
            var floor = indoor.ResolveFloor(x, y, basis.Surface);
            var cell = indoor.IndoorCell(x, y, floor) ?? throw new NotSupportedException("Elevated Container reload requires an original indoor cell.");
            var tile = WldxTileRecord.FromBytes(cell.Bytes.AsSpan(cell.Offset));
            var links = WorldScriptElevatedObjectSectorReload.Reinsert(basis, container.StaticSurfaceReference, tile, tile.WorldObjectChainHeadId, floor);
            container.StaticSurfaceReference = links.Floor;
            container.NextOnTile = links.NextOnTile;
            WriteHead(cell.Bytes, cell.Offset, links.TileHead);
        }
        container.BaseState = basis;
        groundObjects[reference] = container;
    }

    private void ReinsertActor(WorldCreatureInitialActor actor, in KeyxSectorRecord entry, byte[] tiles)
    {
        var x = SacredWorldCoordinates.WorldToTile(actor.Base.X);
        var y = SacredWorldCoordinates.WorldToTile(actor.Base.Y);
        var offset = WorldScriptSectorReloadCells.OutdoorOffset(x, y, entry, "Reloaded NPC is outside its sector.");
        WorldCreatureGroundPlacementResult result;
        if (actor.Base.Surface == 0)
        {
            var tile = WldxTileRecord.FromBytes(tiles.AsSpan(offset));
            if (actor.Base.ObjectReference == world.LocalPlayerSlot && actor.CampaignEntryPlaced)
            {
                var detached = actor with { Base = actor.Base with { Flags = actor.Base.Flags | 2u, Sector = 0 }, NextOnTile = 0 };
                var placed = WorldCreatureHostGroundPlacement.Place(detached,
                    new(actor.Base.X, actor.Base.Y, 0, actor.Base.Sector), tile, tile.WorldObjectChainHeadId);
                result = new(placed, placed.Base.ObjectReference, true);
            }
            else result = WorldCreatureSectorReload.Reinsert(actor, tile, tile.WorldObjectChainHeadId);
            WriteHead(tiles, offset, result.TileHead);
        }
        else
        {
            var indoor = surfaces ?? throw new NotSupportedException("Elevated reload requires original static/indoor grids.");
            var floor = indoor.ResolveFloor(x, y, actor.Base.Surface);
            var cell = indoor.IndoorCell(x, y, floor) ?? throw new NotSupportedException("Elevated reload requires an original indoor tile.");
            var tile = WldxTileRecord.FromBytes(cell.Bytes.AsSpan(cell.Offset));
            result = WorldCreatureSectorReload.ReinsertIndoor(actor, tile, tile.WorldObjectChainHeadId, floor);
            WriteHead(cell.Bytes, cell.Offset, result.TileHead);
        }
        membership.Move(actor.Base.ObjectReference, actor.Base.Sector, 0);
        membership.RegisterUnenteredReload(result.Actor);
        world.UpdateScriptActor(result.Actor);
    }

    private static void WriteHead(byte[] tiles, int offset, uint head) =>
        BinaryPrimitives.WriteUInt32LittleEndian(tiles.AsSpan(offset + WldxTileRecord.WorldObjectChainHeadOffset), head);
}
