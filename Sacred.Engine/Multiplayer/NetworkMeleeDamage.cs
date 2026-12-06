using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Runtime;
using Sacred.Engine.Assets;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World.Networking;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkMeleeDamage(AssetManager assets, SacredNetworkWorldBinding world)
{
    private readonly SacredRandomSequence _random = new(unchecked((uint)Environment.TickCount));

    public GoldMessage? Resolve(GoldReplicatedObject target, uint weaponType)
    {
        var hero = world.LocalHero;
        var replicas = world.Replicas;
        var players = replicas.Session.Lobby.Control.Roster.NativePlayerCount.GetValueOrDefault();
        // Ordinary on-foot PvE. Duels and special creature modifiers have other native rules.
        if (target.BaseState.ObjectReference <= 16 || !SupportsOrdinary(hero) || !SupportsOrdinary(target))
            return Unavailable(target, "combatant uses a different native damage path");
        if (target.Values is not { Level: > 0 } values || target.CurrentHitPoints.GetValueOrDefault(values.CurrentHitPoints) <= 0)
            return Unavailable(target, $"target values level {target.Values?.Level}, HP {target.CurrentHitPoints}");
        if (assets.OrdinaryAttackBalance is not { } balance || players == 0)
            return Unavailable(target, "session balance or roster unavailable");
        if (Template(hero) is not { Class: SacredCreatureClass.Hero } heroTemplate || Template(target) is not { } targetTemplate)
            return Unavailable(target, "original creature template unavailable");

        var attacker = Fight(hero, heroTemplate, out var heroLevel);
        var defender = Fight(target, targetTemplate, out _);
        if (attacker is not { } attack || defender is not { } defense || heroLevel == 0)
            return Unavailable(target, $"fighting stats unavailable, attacker {attacker is not null} level {heroLevel}, " +
                $"hero arts/combos {hero.Values?.Count22}/{hero.Values?.Count38}, defender {defender is not null}, " +
                $"target compact {!values.IsFull} records {values.Count22}/{values.Count38}");
        var difficulty = replicas.Session.Difficulty;
        var tuning = balance.ForMultiplayerHeroAttack(difficulty, heroLevel, values.Level, players);
        var result = SacredOrdinaryAttack.Resolve(attack, defense, tuning, targetTemplate.ResistanceForDifficulty(difficulty), _random);
        EngineLog.WriteLine($"Network melee contact: ref {target.BaseState.ObjectReference}; {(result.Hit ? $"hit for {result.Damage}" : "miss")}; roll {result.Roll}/1000 at {result.Chance:P2}.");
        return result.Hit ? GoldCombatCodec.CreateMeleeDamage(world.PlayerSlot, target.BaseState.ObjectReference,
            (ushort)Math.Min(result.Damage, ushort.MaxValue), weaponType) : null;
    }

    private static GoldMessage? Unavailable(GoldReplicatedObject target, string reason)
    {
        EngineLog.WriteLine($"Network melee contact: ordinary damage unavailable for ref {target.BaseState.ObjectReference}; {reason}.");
        return null;
    }

    private static bool SupportsOrdinary(GoldReplicatedObject actor) =>
        actor.Creature is { } creature && (actor.BaseState.Flags & 2) == 0 &&
        (creature.BehaviorFlags & 0x80000) == 0 && (creature.Word2B7 & 0x4000) == 0;

    private SacredCreatureTemplate? Template(GoldReplicatedObject actor) =>
        assets.Catalog.GetItem(actor.BaseState.ObjectType) is { } item ? assets.CreatureTemplates?.ResolveTemplate(item) : null;

    private SacredAttackValues? Fight(GoldReplicatedObject actor, SacredCreatureTemplate template, out ushort level)
    {
        var values = actor.Values;
        if (values is { IsFull: false })
        {
            level = values.Level;
            return NetworkEnemyProtection.CalculateCompactFight(assets, world.Replicas, actor, values, template);
        }

        ReadOnlySpan<byte> native = values is { IsFull: true } ? values.FullBlock08 :
            actor.BaseState.ObjectReference == world.PlayerSlot && world.Replicas.LocalCharacterValues is { } saved
                ? saved.Block08 : [];
        level = 0;
        if (native.Length < SacredActorValuesLayout.Size) return null;
        var row = MemoryMarshal.Read<SacredActorValuesLayout>(native);
        level = row.Level;
        var minimum = new Vector4(row.PhysicalDamageMinimum, row.FireDamageMinimum, row.MagicDamageMinimum, row.PoisonDamageMinimum);
        var maximum = new Vector4(row.PhysicalDamageMaximum, row.FireDamageMaximum, row.MagicDamageMaximum, row.PoisonDamageMaximum);
        var factor = new Vector4(row.BonusPh + row.BonusWPh, row.BonusFe + row.BonusWFe,
            row.BonusMa + row.BonusWMa, row.BonusGi + row.BonusWGi);
        var attack = row.BonusAttack == 1 ? row.Attack : (int)(row.Attack * row.BonusAttack);
        var defense = row.BonusDefense == 1 ? row.Defense : (int)(row.Defense * row.BonusDefense);
        return new(attack, defense, minimum * factor, maximum * factor, SacredCreatureProtection.Effective(row));
    }
}
