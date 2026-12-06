using System.Collections.Generic;
using Sacred.Engine.Assets;
using Sacred.Engine.Scene;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Runtime;
using Sacred.Engine.Scene.InGame;

namespace Sacred.Engine.Multiplayer;

internal sealed class NetworkActorOverheads(SacredNetworkWorldBinding world, AssetManager assets, SceneState scene)
{
    private readonly List<NpcOverheadActor> _overheads = [];
    private NpcOverheadActor[] _publishedOverheads = [];

    public void Update(IReadOnlyList<GoldReplicatedObject> creatures,
        IReadOnlyDictionary<uint, NetworkActorModelEntry> actors, SacredNetworkNpcConversations? conversations)
    {
        var overheads = _overheads;
        overheads.Clear();
        foreach (var creature in creatures)
        {
            var reference = creature.BaseState.ObjectReference;
            actors.TryGetValue(reference, out var entry);
            entry.Actor?.CompleteAnimation();
            var conversationFacing = false;
            if (entry.Actor is not null && conversations is not null)
            {
                if (conversations.States.GetValueOrDefault(reference) is { NeedsAnimation: true } waiting)
                    entry.Actor.ConversationTiming = NetworkNpcAnimationSpeed.Resolve(assets, world.Replicas, creature, entry.Actor.ConversationMotionFactor(waiting));
                conversationFacing = entry.Actor.ApplyConversation(conversations.States.GetValueOrDefault(reference), conversations);
            }
            if (!creature.IsDead && entry.Actor is not null && assets.Catalog.GetItem(creature.BaseState.ObjectType) is { } overheadItem)
            {
                var template = assets.CreatureTemplates?.ResolveTemplate(overheadItem);
                var overhead = conversations?.OverheadState(creature, world.LocalHero) ?? SacredNetworkNpcPresentation.OverheadState(creature, world.LocalHero);
                AddOverhead(overheads, reference, entry.Actor.Model, overhead, overheadItem.ModelDesc.HasNpcDialogMarker,
                    template?.Class == SacredCreatureClass.Animal);
                if (!conversationFacing && !entry.Actor.Moving && creature.Values is { CurrentHitPoints: > 0 } &&
                    SacredNpcClientRules.FacesLocalHero(reference, overhead, template?.Class == SacredCreatureClass.Horse))
                    entry.Actor.FaceLocalHero(world.LocalPosition);
            }
        }
        PublishOverheads(overheads);
    }

    private void AddOverhead(List<NpcOverheadActor> overheads, uint reference, SceneModel model,
        SacredNpcOverheadState state, bool templateDialog, bool animal)
    {
        var position = overheads.Count;
        var previous = _publishedOverheads;
        if (position < previous.Length && previous[position] is { } last && last.Reference == reference &&
            ReferenceEquals(last.Model, model) && last.State.Equals(state) && last.TemplateDialog == templateDialog &&
            last.Animal == animal)
            overheads.Add(last);
        else overheads.Add(new(reference, model, state, templateDialog, animal));
    }

    private void PublishOverheads(List<NpcOverheadActor> overheads)
    {
        var previous = _publishedOverheads;
        var same = previous.Length == overheads.Count;
        for (var index = 0; same && index < previous.Length; index++)
            same = ReferenceEquals(previous[index], overheads[index]);
        if (!same) _publishedOverheads = overheads.ToArray();
        scene.NpcOverheads.Actors = _publishedOverheads;
    }
}
