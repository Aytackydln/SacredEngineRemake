using System.Runtime.InteropServices;
using Sacred.Core.Runtime;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Current attributes for the native 0x54ABE0 equipment probe. Compact
/// frames preserve the admitted saved attributes while the loadout and progression match.</summary>
internal sealed class WorldActiveHeroEquipmentFit
{
    private readonly GoldWorldReplica _replicas;
    private readonly byte _slot;
    private readonly long _session;
    private readonly SacredActorValuesLayout _saved;
    private readonly GoldReplicatedObject _initial;
    private readonly (uint Reference, long Instance, long Values)[] _equipment;

    public WorldActiveHeroEquipmentFit(GoldWorldReplica replicas, SacredActorValuesLayout saved)
    {
        _replicas = replicas;
        _slot = replicas.LocalPlayerSlot;
        _session = replicas.SessionVersion;
        _saved = saved;
        _initial = replicas.Objects[_slot];
        _equipment = ReadEquipment(_initial);
    }

    public SacredActorValuesLayout? Read()
    {
        if (_replicas.SessionVersion != _session || _replicas.LocalPlayerSlot != _slot ||
            !_replicas.Objects.TryGetValue(_slot, out var hero)) return null;
        if (hero.InstanceVersion != _initial.InstanceVersion || hero.BaseState.Owner != _slot ||
            hero.Values is not { } values || hero.Creature is null) return null;
        if (values.IsFull) return MemoryMarshal.Read<SacredActorValuesLayout>(values.FullBlock08);

        var initial = _initial.Values;
        if (initial is null || values.Level != _saved.Level || values.Level != initial.Level ||
            !values.Block1C.SequenceEqual(initial.Block1C) || !values.Block24.SequenceEqual(initial.Block24) ||
            !values.Block2C.SequenceEqual(initial.Block2C) || !ReadEquipment(hero).SequenceEqual(_equipment)) return null;
        return _saved;
    }

    private (uint, long, long)[] ReadEquipment(GoldReplicatedObject hero) => hero.Creature is { } creature
        ? creature.EquipmentReferences.ToArray().Select(reference =>
        {
            var item = _replicas.Objects.GetValueOrDefault(reference);
            return (reference, item?.InstanceVersion ?? 0, item?.ItemValuesVersion ?? 0);
        }).ToArray()
        : [];
}
