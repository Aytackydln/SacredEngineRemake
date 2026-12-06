using System.Buffers.Binary;
using Sacred.Core.Pak.Items;
using Sacred.Core.World;
using Sacred.Core.World.Pathing;
using Sacred.Network.Gameplay;
using Sacred.World;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Compared initial sector demand-loading for script sampling. Startup
/// sectors with non-creature occupants or queued script tile patches still need
/// their native callbacks before their tiles may be used.</summary>
public sealed partial class WorldScriptStartupTerrain
{
    private readonly WorldScriptCreatureWorld _world;
    private readonly WorldScriptCreatureAssets _assets;
    private readonly SacredSectorGrid _grid;
    private readonly Action<string> _log;
    private readonly WorldScriptSectorReload _reload;
    private WorldScriptExecutionContext? _context;
    private readonly Dictionary<uint,WorldScriptCreatedObject> _groundObjects = [];
    private readonly Dictionary<uint,WldxSectorPayload> _payloads;
    public WorldScriptIndoorSurfaces? Surfaces { get; }
    public WorldCreatureSectorMembership Membership { get; }
    public WorldScriptPositionTiles Tiles { get; }

    public WorldScriptStartupTerrain(WorldScriptCreatureWorld world, WorldScriptCreatureAssets assets,
        Func<uint, KeyxSectorRecord, byte[]> read, Action<string> log)
    {
        (_world, _assets, _log) = (world, assets, log);
        _payloads = [];
        Membership = new();
        _grid=assets.Sectors.CreateGrid();
        Tiles = new(assets.Sectors,(id,entry)=>
        {
            if (assets.ReadSectorTiles is not { } readSector) return read(id,entry);
            var payload=readSector(id,entry);_payloads.Add(id,payload);return payload.OutdoorTiles;
        }, Initialize);
        Tiles.Evicted += id => { _payloads.Remove(id); _log($"Startup sector tiles evicted: sector {id}; actors retained for re-placement."); };
        if (assets.ReadSectorTiles is not null && assets.ReadStaticObject is { } readStatic)
            Surfaces = new(Tiles.GetTile, GetPayload, readStatic) { TriggerWalkability = TriggerWalkability };
        _reload = new(world, assets, Surfaces, Membership, _groundObjects);
    }

    internal WorldScriptStartupTerrain(WorldScriptCreatureWorld world, WorldScriptCreatureAssets assets,
        WorldScriptPositionTiles tiles, WorldScriptIndoorSurfaces surfaces, WorldCreatureSectorMembership membership,
        Dictionary<uint,WldxSectorPayload> payloads, Action<string> log)
    {
        (_world, _assets, _log) = (world, assets, log);
        _grid = assets.Sectors.CreateGrid();
        (Tiles, Surfaces, Membership, _payloads) = (tiles, surfaces, membership, payloads);
        surfaces.TriggerWalkability = TriggerWalkability;
        _reload = new(world, assets, surfaces, membership, _groundObjects);
    }

    // Gold 0x636C55 normalizes surfaces 0 and 1 to the same patch key,
    // then reads the trigger state bit at 0x636D09. A missing row keeps tile walkability.
    private bool? TriggerWalkability(int x, int y, byte surface)
    {
        var triggers = _context?.WorldTriggers;
        var key = SacredWorldTriggerPatchKey.Pack(x, y, surface);
        return triggers is not null && triggers.Patches.TryGetValue(key, out var reference) &&
            triggers.Records.TryGetValue(reference, out var record)
            ? (record.State & SacredWorldTriggerLayout.OpenStateMask) != 0 : null;
    }

    private WldxSectorPayload GetPayload(uint sector)
    {
        if (!_assets.Sectors.TryGetSector(sector,out var entry)) throw new InvalidDataException("Static floor has no original sector.");
        _=Tiles.GetTile(SacredSectorCoordinates.ToTileOrigin(entry.RawX),SacredSectorCoordinates.ToTileOrigin(entry.RawY));
        return _payloads[sector];
    }

    public WorldCreatureLoadedPlacementPlan PreparePlacement(WorldScriptExecutionContext context,GoldObjectPosition position)
    {
        _context=context;
        if (Surfaces is not { } surfaces)
            throw new NotSupportedException("CreateNPC positioned factory requires original static records and complete indoor sector grids before allocation.");
        var resolved=surfaces.ResolveFactoryPosition(position);
        var x=SacredWorldCoordinates.WorldToTile(resolved.X);var y=SacredWorldCoordinates.WorldToTile(resolved.Y);
        var parent=resolved.Surface==0 ? 0 : surfaces.FindParent(x,y);
        var floor=resolved.Surface==0 ? 0 : surfaces.Child(parent,checked((ushort)resolved.Surface));
        if (resolved.Surface!=0 && (surfaces.GetStatic(floor) is not { } child || child.ContainerId!=parent || child.HeightLevelId==0))
            throw new NotSupportedException("CreateNPC positioned factory requires its resolved indoor floor chain.");
        var tile=surfaces.GetTile(x,y,floor);
        if (tile is not { } destination)
            throw new NotSupportedException("CreateNPC positioned factory requires an original destination tile.");
        if (!WorldCreatureLoadedPlacement.SupportsTile(destination,resolved,floor))
            throw new NotSupportedException($"CreateNPC positioned factory requires its remaining special-tile placement branch: behavior {destination.Properties.Behavior}, flags {destination.PathFlags}, tile {x},{y}, surface {resolved.Surface}, floor {floor}, sector {resolved.Sector}.");
        var trigger=surfaces.GetStatic(parent)?.TriggerId ?? 0;
        if (trigger==0 || context.WorldTriggers?.Records.ContainsKey(trigger)!=true) trigger=0;
        Action<uint> commit;
        if (floor==0) commit=reference=>Tiles.SetHead(x,y,reference);
        else
        {
            var cell=surfaces.IndoorCell(x,y,floor)!.Value;
            commit = reference => BinaryPrimitives.WriteUInt32LittleEndian(
                cell.Bytes.AsSpan(cell.Offset + WldxTileRecord.WorldObjectChainHeadOffset), reference);
        }
        return new(resolved,floor,trigger,destination,commit);
    }

    public WorldCreatureInitialActor Place(WorldCreatureInitialActor actor,WorldCreatureLoadedPlacementPlan plan)
    {
        var placed=WorldCreatureLoadedPlacement.Place(actor,plan,_world.Factory.Activation);
        Membership.Move(actor.Base.ObjectReference,actor.Base.Sector,placed.Base.Sector);
        _log($"Startup positioned NPC: ref {placed.Base.ObjectReference}, sector {placed.Base.Sector}, surface {placed.Base.Surface}, static floor {placed.StaticSurfaceReference}, trigger {placed.Base.TriggerReference}.");
        return placed;
    }

    internal void RegisterCreatedContainer(WorldScriptCreatedObject value) =>
        _groundObjects.Add(value.BaseState.ObjectReference, value);

    internal void RegisterEnteredDoor(WorldScriptCreatedObject value) =>
        _groundObjects.Add(value.BaseState.ObjectReference, value);

    internal WldxTileRecord? GetEnteredDoorTile(WorldScriptExecutionContext context, int x, int y)
    {
        _context = context;
        return Tiles.GetTile(x, y);
    }

    internal Sacred.Core.World.Pathing.WorldPathTile? GetPopulationTile(WorldScriptExecutionContext context, int x, int y)
    {
        _context = context;
        return Tiles.GetTile(x, y) is { } tile ? new(tile.PathFlags, tile.Properties) : null;
    }

    internal IEnumerable<WorldScriptCreatedObject> PlacedContainers(uint sector) => _groundObjects.Values
        .Where(value => value.BaseState.Sector == sector &&
            _assets.Objects.GetItem(value.BaseState.ObjectType).ModelDesc.Category == SacredItemCategory.Container)
        .OrderBy(value => value.BaseState.ObjectReference);

    internal WorldCreatureLoadedPlacementPlan PrepareContainerPlacement(WorldScriptExecutionContext context, GoldObjectPosition position)
    {
        _context = context;
        var x = SacredWorldCoordinates.WorldToTile(position.X);
        var y = SacredWorldCoordinates.WorldToTile(position.Y);
        var surfaces = Surfaces ?? throw new NotSupportedException("Loaded Container requires original static/floor records.");
        var parent = position.Surface == 0 ? 0 : surfaces.FindParent(x, y);
        var floor = position.Surface == 0 ? 0 : surfaces.Child(parent, checked((ushort)position.Surface));
        if (position.Surface != 0 && (surfaces.GetStatic(floor) is not { } child || child.ContainerId != parent || child.HeightLevelId == 0))
            throw new NotSupportedException("Loaded Container requires its resolved original indoor floor.");
        var tile = surfaces.GetTile(x, y, floor) ?? throw new InvalidDataException("Loaded Container destination has no original cell.");
        var trigger = surfaces.GetStatic(parent)?.TriggerId ?? 0;
        if (trigger == 0 || context.WorldTriggers?.Records.ContainsKey(trigger) != true) trigger = 0;
        Action<uint> commit;
        if (floor == 0) commit = reference => Tiles.SetHead(x, y, reference);
        else
        {
            var cell = surfaces.IndoorCell(x, y, floor)!.Value;
            commit = reference => BinaryPrimitives.WriteUInt32LittleEndian(
                cell.Bytes.AsSpan(cell.Offset + WldxTileRecord.WorldObjectChainHeadOffset), reference);
        }
        var plan = new WorldCreatureLoadedPlacementPlan(position, floor, trigger, tile, commit);
        WorldScriptContainerPlacement.Require(plan);
        return plan;
    }

    private void MarkTile(int x,int y,ushort surface,byte flag)
    {
        (byte[] Bytes,int Offset)? cell;
        if (surface == 0) cell=Tiles.GetCell(x,y);
        else
        {
            var surfaces=Surfaces ?? throw new NotSupportedException("Sector patches require original indoor grids.");
            var floor = surfaces.ResolveFloor(x, y, surface);
            if (floor==0) return;
            cell=surfaces.GetStatic(floor)?.HeightLevelId==0 ? Tiles.GetCell(x,y) : surfaces.IndoorCell(x,y,floor);
        }
        if (cell is { } target) target.Bytes[target.Offset + WldxTileRecord.PathFlagsOffset] |= flag;
    }

    internal void MarkInitializingTrigger(WorldScriptExecutionContext context, Sacred.Core.GameBin.Scripts.SacredScriptPosition cell)
    {
        if (context.IsInitializingRegion && !context.IsInitializingSector && cell.Z == 0)
        {
            // 0x4640D9 sends the authored position to 0x634AF0, which can load
            // a different sector before marking its outdoor cell.
            _context = context;
            MarkTile(cell.X, cell.Y, 0, (byte)WorldPathFlags.Trigger);
            return;
        }
        if (!context.IsInitializingSector || context.CurrentSector is not { } sector || cell.Z != 0 ||
            _grid.GetSector(cell.X,cell.Y) != sector.Sector || !Tiles.IsLoaded(sector.Sector))
            throw new NotSupportedException("Initial-sector trigger marking needs its real loaded outdoor cell and callback scope.");
        _context = context;
        _ = Tiles.GetCell(cell.X,cell.Y) ?? throw new InvalidDataException("Initial-sector trigger tile is missing.");
        MarkTile(cell.X, cell.Y, 0, (byte)WorldPathFlags.Trigger);
    }

    /// <summary>493440 after completed EnterSector restoration, on the SAME
    /// loaded outdoor/indoor cells and pending mouseover/trigger sources used
    /// during startup reload. Registration retains the existing active registry.</summary>
    internal void ApplyEnteredPatches(WorldScriptExecutionContext context, WorldScriptSectorEnvironment sector)
    {
        if (!Tiles.IsLoaded(sector.Sector)) throw new InvalidOperationException("Final sector patches require the actual loaded terrain.");
        var mouseovers = context.Mouseovers ?? throw new NotSupportedException("Final sector patches require the actual pending mouseover source and active registry.");
        var triggers = context.WorldTriggers ?? throw new NotSupportedException("Final sector patches require the actual pending trigger positions.");
        _context = context;
        WorldScriptSectorTilePatches.Apply(sector.Coordinate.X, sector.Coordinate.Y, mouseovers.Pending,
            triggers.PendingPositions.Select(value => (value.Position.X, value.Position.Y, unchecked((byte)value.Position.Z))),
            MarkTile, mouseovers.Active.Register);
    }

    /// <summary>This initial no-player profile has no entered/initialized script-sector flags.
    /// The separately compared tile load contributes only runtime 0x10000.</summary>
    public uint GetInitialSectorFlags(int x,int y) => Tiles.IsLoaded(_grid.GetSector(x,y)) ? 0x10000u : 0;

    public void MarkMouseover(WorldScriptExecutionContext context, WorldScriptMouseoverCreation creation)
    {
        _context = context;
        WorldScriptMouseoverTileMarks.Mark(creation,Tiles.GetCell,(x,y,level) =>
        {
            var surfaces = Surfaces ?? throw new NotSupportedException("Mouseover indoor marks require original floor grids.");
            var floor = surfaces.ResolveFloor(x, y, level);
            if (floor == 0) return null;
            return surfaces.GetStatic(floor)?.HeightLevelId == 0 ? Tiles.GetCell(x,y) : surfaces.IndoorCell(x,y,floor);
        });
    }

    public bool IsAllowed(WorldScriptExecutionContext context, int x, int y)
    {
        if ((!context.IsExecutingStartup && !(context.IsInitializingRegion && context.HasActiveHero == true)) || context.WorldTriggers is null)
            throw new NotSupportedException("Script-position demand-loading requires initial startup and known trigger patch state.");
        _context = context;
        return WorldScriptPositionValidity.IsAllowed(Tiles.GetTile(x,y), reference =>
        {
            if (_world.Factory.Actors.TryGetValue(reference,out var actor))
                return new WorldScriptPositionOccupant(actor.NextOnTile,_assets.Objects.GetItem(actor.Base.ObjectType).ModelDesc.IsCreature);
            if (_world.EquipmentFactory.Items.TryGetValue(reference,out var item))
                return new WorldScriptPositionOccupant(item.NextOnTile,_assets.Objects.GetItem(item.Physical.Base.ObjectType).ModelDesc.IsCreature);
            if (_groundObjects.TryGetValue(reference,out var ground))
                return new WorldScriptPositionOccupant(ground.NextOnTile,false);
            if (_world.Effects?.Created.FirstOrDefault(effect => effect.BaseState.ObjectReference == reference) is { } effect)
                return new WorldScriptPositionOccupant(effect.NextOnTile, false);
            return null;
        });
    }

    internal void Initialize(uint sector, byte[] tiles)
    {
        var context = _context ?? throw new InvalidOperationException("No startup tile query is active.");

        var loaded = _reload.Reinsert(sector, tiles, context);
        WorldScriptSectorTilePatches.Apply(loaded.Coordinate.X, loaded.Coordinate.Y, context.Mouseovers?.Pending ?? [],
            context.WorldTriggers!.PendingPositions.Select(value => (value.Position.X, value.Position.Y, unchecked((byte)value.Position.Z))),
            MarkTile, patch => context.Mouseovers?.Active.Register(patch));
        _log($"Startup sector tiles loaded: sector {sector}, {loaded.Actors} dormant NPCs and {loaded.QuestItems} QuestItems / {loaded.Containers} reinserted; script-position validation ready.");
    }
}
