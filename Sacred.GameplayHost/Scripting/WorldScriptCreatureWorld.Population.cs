using Sacred.Assets.GameBin;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.GameplayHost.Networking;
using Sacred.GameplayHost.Equipment;
using Sacred.GameplayHost.Runtime;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World;

namespace Sacred.GameplayHost.Scripting;

public sealed partial class WorldScriptCreatureWorld
{
    internal uint PopulationPlayers => _runtime.EnteredPlayerCount?.Invoke() ??
        throw new InvalidOperationException("Weighted population requires the current player count.");

    internal SacredCreatureClass? PopulationClass(uint type) =>
        _assets.Objects.Items.TryGetValue(type, out var item) && item.ModelDesc.IsCreature
            ? _assets.Creatures.ResolveTemplate(item)?.Class : null;

    internal IEnumerable<GoldObjectBaseState> EnteredObjects =>
        Factory.Actors.Values.Select(actor => actor.Base).Concat(Effects?.Created.Select(effect => effect.BaseState) ?? []);

    internal void RetireEnteredActors(WorldScriptExecutionContext context, ushort sector)
    {
        var terrain = Terrain ?? throw new InvalidOperationException("Sector departure requires shared terrain.");
        var retiring = Factory.Actors.Values.Where(actor => actor.Base.Sector == sector &&
            WorldSectorDeparture.IsTransient(actor.Base)).ToArray();
        foreach (var retired in retiring)
        {
            var reference = retired.Base.ObjectReference;
            var actor = Factory.Actors[reference];
            terrain.UnlinkEnteredObject(actor.Base, actor.StaticSurfaceReference, actor.NextOnTile);
            terrain.Membership.Move(reference, sector, 0);
            foreach (var item in actor.EquipmentReferences.Where(value => value != 0))
                EquipmentFactory.RetireAttached(item, reference);
            context.Groups.Remove(actor);
            _prepared.RemoveAll(value => value.Actor?.Base.ObjectReference == reference);
            Factory.RetireEnteredActor(actor);
        }
        Effects?.RetireEnteredEffects(terrain, sector);
    }

    internal void FillPopulation(WorldScriptExecutionContext context, SacredScriptPopulation input,
        WorldPopulationWeights weights, Sacred.Assets.GameBin.Balance.SacredPopulationBalance balance,
        List<GoldMessage> publications, CancellationToken token)
    {
        var sector = context.CurrentSector ?? throw new InvalidOperationException("Weighted population requires EnterSector.");
        if ((_activeHero is null && _runtime.RequireParticipantInitialization is null) || Terrain is not { } terrain || _runtime.Owned ||
            context.CurrentSectorRuntimeFlags is not { } flags || (flags & GoldSectorEntryRuntime.EnteredFlag) == 0)
            throw new InvalidOperationException("Weighted population requires the admitted local hero, entered sector and shared terrain.");
        _activeHero?.RequireCurrent();
        _runtime.RequireParticipantInitialization?.Invoke(sector);
        var parameters = sector.Value;
        var inputs = _runtime.EnteredAutomaticLevelInputs!(sector);
        var players = PopulationPlayers;
        var highest = inputs.TeamLevels.Aggregate((int)inputs.HeroLevel, (level, member) => Math.Max(level, member ?? 0));
        var minimum = parameters.MonsterMinLevel > 0 ? parameters.MonsterMinLevel : Math.Max(1, input.MinimumLevel);
        var maximum = parameters.MonsterMaxLevel > 0 ? parameters.MonsterMaxLevel : Math.Max(minimum, input.MaximumLevel);
        var fill = new WorldCampaignPopulationFill(input, parameters.MonsterMaxCount, minimum, maximum);
        var equipment = new WorldPopulationEquipment(_assets, EquipmentFactory, _runtime, Random);
        var generator = new WorldWeightedPopulation(PopulationClass,
            (x, y) => terrain.GetPopulationTile(context, x, y),
            (x, y) => false);
        var created = 0;
        generator.Generate(sector.Coordinate, sector.IsDungeon, fill, weights, highest, balance, players, Random,
            (spawn, level) =>
            {
                token.ThrowIfCancellationRequested();
                var (x, y) = spawn.Cell;
                var placement = terrain.PreparePlacement(context, new(SacredWorldCoordinates.TileCenterToWorldStartup(x),
                    SacredWorldCoordinates.TileCenterToWorldStartup(y), 0, sector.Sector));
                var descriptor = _assets.Objects.GetItem(spawn.Type.Type);
                var template = _assets.Creatures.ResolveTemplate(descriptor)!;
                var clock = _runtime.Clock();
                var actor = Factory.Create(template, descriptor, clock, clock / 1000d, true, true);
                actor = WorldCreatureAmbientPlacement.Place(actor, placement);
                terrain.Membership.RegisterAmbient(actor, flags);
                actor = WorldCreatureScriptPose.Apply(actor, (ushort)(Random.Next() % 361));
                actor = WorldCreatureScriptLevel.ApplyAutomaticRequested(actor, template, level, _assets.Results,
                    _assets.Levels, _assets.Progression, _assets.LevelDefinitions, _runtime.Difficulty, _runtime.Owner,
                    true, parameters.MonsterMaxLevel, players);
                var behavior = spawn.Type.IsHostile ? actor.BehaviorFlags | 1u : actor.BehaviorFlags & ~1u;
                actor = WorldCreatureScriptControl.Apply(actor, behavior, spawn.Type.IsHostile ? 1 :
                    template.Class == SacredCreatureClass.Animal ? -1 : 0, -1);
                actor = context.Groups.AssignInitial(actor, spawn.Group);
                actor = equipment.Apply(context, actor, descriptor, level);
                actor = actor with
                {
                    Base = actor.Base with { Flags = actor.Base.Flags | 0x80000000u },
                    RuntimeFlags = actor.RuntimeFlags | (template.Class == SacredCreatureClass.Animal
                        ? GoldCreatureStateLayout.AmbientOwnershipFlag : 0u),
                    Flags2B7 = (ushort)(actor.Flags2B7 | GoldCreatureStateLayout.SectorFillFlag)
                };
                actor = WorldCreatureEquippedResults.Apply(actor, template, _assets.Results, _assets.Equipment!,
                    EquipmentFactory.Items, _runtime.Difficulty, _runtime.Owner, true, players);
                var state = WorldCreatureInitialSerialization.Write(actor, descriptor, EquipmentFactory.Items, _assets.Objects.GetItem);
                actor = actor with { Base = actor.Base with { Flags = actor.Base.Flags & ~0x10000u } };
                Factory.Update(actor);
                if (spawn.Group != 0)
                    publications.Add(GoldScriptGroupCodec.CreateInsert(_runtime.Owner, actor.ScriptGroup, actor.Base.ObjectReference));
                publications.AddRange(WorldCreatureInitialPublication.Prepare(actor, state, EquipmentFactory.Items, _assets.Objects.GetItem));
                foreach (var reference in actor.EquipmentReferences.Where(value => value != 0))
                {
                    var item = EquipmentFactory.Items[reference].Physical;
                    item.Base = item.Base with { Flags = item.Base.Flags & ~0x10000u };
                }
                _log($"Sector fill actor: sector {sector.Sector}, ref {actor.Base.ObjectReference}, type {actor.Base.ObjectType}, tile {x},{y}, requested level {level}, hostile {spawn.Type.IsHostile}, group {spawn.Group}.");
                created++;
            },
            level =>
            {
                var precision = _assets.Results.StartupPrecision;
                var extra = SacredCreatureAutomaticLevelMath.ExtraPercent(inputs.ElapsedCounterMilliseconds, inputs.ProgressByte28,
                    _runtime.Difficulty, _assets.AutomaticLevelDefinitions!.Tuning, precision);
                return (int)SacredCreatureProgressionRules.NormalizeLevel((uint)Math.Max(0, level), _runtime.Difficulty,
                    _assets.Progression, precision, extra);
            });
        _log($"Sector fill complete: sector {sector.Sector}, rows {weights.Count}, weight {weights.Total}, players {players}, created {created}.");
    }
}
