using System.Numerics;
using System.Collections.Generic;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;
using Sacred.Core.Pak.Creature;
using Sacred.GameplayHost.World;
using Sacred.Particles;
using Sacred.World.Particles;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkActorEffects(SacredNetworkWorldBinding world, AssetManager assets,
    IReadOnlyDictionary<uint, NetworkActorModelEntry> actors)
{
    public WorldObjectFxAttachment? FxActor(GoldReplicatedObject snapshot)
    {
        var reference = snapshot.BaseState.ObjectReference;
        if (!actors.TryGetValue(reference, out var entry) || entry.Actor.InstanceVersion != snapshot.InstanceVersion ||
            snapshot.IsDead && !entry.Actor.DeathPoseReady && !UsesImmediateDeathEffect(snapshot) ||
            assets.Catalog.GetItem(snapshot.BaseState.ObjectType) is not { } item) return null;
        var model = entry.Actor.Model;
        var point = GameplayProjectileCoordinates.FromScene(model.RenderPosition);
        return new(GameplayProjectileCoordinates.ToTiles(point), point.Z, item.ModelDesc.BlockRadius,
            new ModelParticleSeedVertices(model, SacredParticleCatalogue.LoadEmbedded().Projection))
        { InstanceVersion = snapshot.InstanceVersion, BoneAttachment = bone =>
            SacredFxAttachments.BoneName(bone) is { } name && entry.Actor.TryGetFxAttachment(name, out var socket)
                ? new(GameplayProjectileCoordinates.ToTiles(socket), socket.Z, item.ModelDesc.BlockRadius)
                    { InstanceVersion = snapshot.InstanceVersion } : null };
    }

    public bool UsesImmediateDeathEffect(GoldReplicatedObject actor) =>
        actor.Creature is { } creature && (creature.BehaviorFlags & 0x02000000) == 0 &&
        assets.Catalog.GetItem(actor.BaseState.ObjectType) is { } item &&
        assets.CreatureTemplates?.ResolveTemplate(item) is { UsesImmediateDeathEffect: true, Class: not SacredCreatureClass.Undead };
    public WorldObjectFxAttachment? ParticleAttachment(uint reference, ushort bone)
    {
        if (!world.Replicas.Objects.TryGetValue(reference, out var actor) ||
            (actor.BaseState.Flags & GoldObjectLifecycleLayout.InactiveFlag) != 0) return null;
        var item = assets.Catalog.GetItem(actor.BaseState.ObjectType);
        if (item is null) return null;
        // Sentinel requests lifetime only, allowing assets/poses to load without losing FX.
        if (bone == ushort.MaxValue)
            return new(new(), 0, item.Value.ModelDesc.BlockRadius) { InstanceVersion = actor.InstanceVersion };
        var name = SacredFxAttachments.BoneName(bone);
        if (name is null || !TryGetFxAttachment(reference, name, out var point)) return null;
        return new(GameplayProjectileCoordinates.ToTiles(point), point.Z, item.Value.ModelDesc.BlockRadius)
        { InstanceVersion = actor.InstanceVersion };
    }
    public bool TryGetFxAttachment(uint reference, string bone, out Vector3 position)
    {
        position = default;
        return actors.TryGetValue(reference, out var entry) && entry.Actor.TryGetFxAttachment(bone, out position);
    }
}
