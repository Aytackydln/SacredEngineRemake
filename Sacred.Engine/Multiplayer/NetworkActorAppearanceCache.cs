using System;
using System.Collections.Generic;
using System.Globalization;
using Sacred.Network.Gameplay;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkActorAppearanceCache
{
    private readonly Dictionary<uint, string> _keys = [];
    private readonly List<uint> _stale = [];
    private char[] _keyBuffer = new char[128];

    public void Prune(HashSet<uint> visible)
    {
        _stale.Clear();
        foreach (var reference in _keys.Keys)
            if (!visible.Contains(reference)) _stale.Add(reference);
        foreach (var reference in _stale) _keys.Remove(reference);
    }

    /// <summary>Same text as <see cref="NetworkActorAppearance.Key"/>, formatted into a reusable buffer. The previous
    /// string instance is returned while nothing changed, so steady state allocates nothing.</summary>
    public string GetKey(GoldReplicatedObject creature, GoldWorldReplica replicas)
    {
        var reference = creature.BaseState.ObjectReference;
        while (true)
        {
            var buffer = _keyBuffer;
            if (TryFormatAppearanceKey(creature, replicas, buffer, out var length))
            {
                var written = new ReadOnlySpan<char>(buffer, 0, length);
                if (_keys.TryGetValue(reference, out var cached) && written.SequenceEqual(cached)) return cached;
                var key = new string(written);
                _keys[reference] = key;
                return key;
            }
            _keyBuffer = new char[buffer.Length * 2];
        }
    }

    private static bool TryFormatAppearanceKey(GoldReplicatedObject creature, GoldWorldReplica replicas, Span<char> destination, out int length)
    {
        length = 0;
        if (!Append(destination, ref length, creature.BaseState.ObjectType)) return false;
        var equipment = creature.Creature!.EquipmentReferences;
        var objects = replicas.Objects;
        for (var index = 0; index < equipment.Length; index++)
        {
            var reference = equipment[index];
            if (!Append(destination, ref length, ':') || !Append(destination, ref length, reference) ||
                !Append(destination, ref length, '/')) return false;
            if (objects.TryGetValue(reference, out var item) &&
                (item.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) == 0 && item.Item is not null)
            {
                if (!Append(destination, ref length, item.BaseState.ObjectType) || !Append(destination, ref length, '/') ||
                    !Append(destination, ref length, item.ItemValuesVersion)) return false;
            }
            else if (!Append(destination, ref length, '0')) return false;
        }
        return true;
    }

    private static bool Append(Span<char> destination, ref int length, char value)
    {
        if (length >= destination.Length) return false;
        destination[length++] = value;
        return true;
    }

    private static bool Append<T>(Span<char> destination, ref int length, T value) where T : ISpanFormattable
    {
        if (!value.TryFormat(destination[length..], out var written, default, CultureInfo.InvariantCulture)) return false;
        length += written;
        return true;
    }
}
