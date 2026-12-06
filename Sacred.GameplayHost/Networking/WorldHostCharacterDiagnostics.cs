namespace Sacred.GameplayHost.Networking;

internal static class WorldHostCharacterDiagnostics
{
    public static void LogPrepared(WorldHostCharacterPreparation character, int availableReferences, Action<string> log)
    {
        var hero = character.HeroConstruction;
        var actor = hero.Actor;
        log($"Host character prepared: selection {character.Source.Selection}, slot {character.ReferencePlan.PlayerSlot}, {character.ReferencePlan.ObjectCount} objects, {character.Packets.MessageCount} private packets, remaining actual IDs {availableReferences}.");
        if (hero.ModelResources is { } model)
            log($"Host hero physical import: {model.ModelName}, saved motion {model.SavedAnimation.Name}, root {model.RootLocalOffset}, animation loop {hero.Animation?.LoopCount}, speed {hero.Animation?.PlaybackSpeed}; same factory node retained through campaign placement.");
        if (actor.RestoredCreature is { } restored)
            log($"Host hero value import: normalized scalar state, {restored.CombatArts.Count} acquired arts, {restored.Combos.Count} combos, {restored.StatusModifiers.Count} status modifiers; original saved references retained alongside the separately validated current graph.");
        log($"Host saved item readers: {hero.EquipmentFactory.Items.Count} actual factory objects, shared allocation counter {hero.Counter.Value}; current saved objects retained privately; no world publication/readiness.");
        log($"Host C0 post-load: completed {actor.HeroPostLoadCompleted}, KI {actor.KiMode}, EI {actor.EiMode}, locomotion {actor.LocomotionAction}; existing node/model retained, no world readiness.");
        log($"Host C2 binding: normalized {hero.SavedItemPostLoadCompleted}, equipment refs {actor.EquipmentReferences.Count(reference => reference != 0)}, inventory members {hero.InventoryBinding?.Membership.Count}; actual factory objects; current-state publication and live actor binding pending.");
        log($"Host model reactivation: completed {actor.ModelReactivated}, animation selector {actor.RestoredPhysical?.Animation}, bind pose evaluated {hero.BindPose?.Pose.IsEvaluated}; unloaded item slot cleanup only, no loaded attachment/readiness.");
        log($"Host saved-loader tail: prepared {actor.SavedLoaderTailPrepared}, heading {actor.Direction}; final slots and both inventories fixed; campaign entry follows this stage.");
        log($"Host world entry: prelude {actor.SavedWorldPreludeCompleted}, placed {actor.CampaignEntryPlaced}, position {actor.Base.Sector}:{actor.Base.X},{actor.Base.Y},{actor.Base.Surface}, loaded sectors {hero.Terrain?.LoadedSectorCount}, primary quests {hero.InventoryBinding?.Primary.Inventory.QuestCount}; current-state publication and live actor binding pending.");
        log($"Host current publication: prepared {hero.RuntimePublication is not null}, messages {hero.RuntimePublication?.MessageCount}, native value snapshots {hero.ValueSnapshots is not null}; current actor/item/inventory bytes, not sent yet.");
        log(character.ActorBindingBlocker);
    }

    public static string DescribeBinding(WorldHostHeroConstruction hero)
    {
        var actor = hero.Actor;
        if (actor.RestoredPhysical is null)
            return "Native pre-StartCode saved-hero physical/model import is pending; the private initial factory actor cannot grant readiness.";
        if (actor.RestoredCreature is null)
            return "Host physical import completed; saved creature scalar/art/combo/status normalization remains pending before inventory and placement.";
        if (!actor.HeroPostLoadCompleted)
            return "Host hero file import completed; C0 post-load actions remain pending before saved object construction.";
        if (!hero.SavedItemsRestored)
            return "Host hero physical/value imports completed; actual saved object construction remains pending before equipment and placement.";
        if (!hero.SavedItemPostLoadCompleted)
            return "C2 saved item damage/price normalization remains pending before reference and inventory binding.";
        if (hero.InventoryBinding is null)
            return "C2 item normalization completed; actual equipment references and inventories remain unbound.";
        if (!actor.SavedWorldPreludeCompleted)
            return "Saved-position world loading, actual hero reinsertion and surface actions remain pending before body reactivation.";
        if (!actor.ModelReactivated)
            return "C0/C2 reference graphs completed; original outer-loader body model reactivation remains pending.";
        if (!actor.SavedLoaderTailPrepared)
            return "Original body reactivation completed with a real bind pose; final saved equipment/inventory/heading preparation remains pending.";
        if (!actor.CampaignEntryPlaced)
            return "Saved world/body/final-loader preparation completed; original campaign inventory quest reset, retirement and placement remain pending.";
        if (hero.RuntimePublication is null)
            return "Native entered actor requires current-state serialization and value snapshots before publication.";
        return "Current actor/item/inventory export verified on the original entered graph; session local-hero binding and shared startup inputs/callbacks still guard StartCode.";
    }
}
