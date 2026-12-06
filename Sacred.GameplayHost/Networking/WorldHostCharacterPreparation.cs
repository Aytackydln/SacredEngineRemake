using Sacred.Network.Gameplay;
using Sacred.Assets.Executable;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Pax.Hero.Objects;

namespace Sacred.GameplayHost.Networking;

/// <summary>Private saved-character import using this host's actual reservations.
/// Owns the private factory reader stages and retained packet graph. The saved
/// pose is distinct from native campaign entry; post-load actions, equipment and
/// placement still gate live actor registration. No packet is sent or replica seeded.</summary>
public sealed class WorldHostCharacterPreparation
{
    private readonly Func<bool> _isCurrent;
    internal WorldHostCharacterPreparation(WorldHostSavedCharacterSource source, byte slot,
        GoldObjectReferencePool references, uint gameFlags, ushort levelMode, Func<bool> isCurrent)
    {
        Source = source;
        _isCurrent = isCurrent;
        EntryPosition = source.StartPositions.Select(slot, GoldSessionGameFlagsCodec.IsCampaignGame(gameFlags), levelMode);
        var defaults = SacredEquipmentDefaultDefinitions.Load(source.Installation);
        var resource = source.Records.Hero.Creature.BaseState.Resource;
        var defaultCount = Enumerable.Range(0, GoldCreatureStateLayout.EquipmentCount)
            .Count(index => defaults.Resource(resource, (ushort)index) != 0);
        // The nested constructor uses the head of the same grant queue.
        var allocated = references.PeekAvailable(checked(source.ObjectCount + defaultCount))[defaultCount..];
        ReferencePlan = GoldSavedCharacterReferencePlan.Create(source.Records, slot, allocated);
        Import = GoldSavedCharacterImportPreparation.Create(ReferencePlan);
        Packets = GoldSavedCharacterPacketPreparation.Create(Import);
        AnimationRequest = SacredSavedAnimationRequest.Read(source.Records.Hero.Creature.PhysicalData);
        // Validate the complete plan/import/packet graph before draining any IDs.
        HeroConstruction = WorldHostHeroConstruction.Prepare(source, slot, GoldSessionGameFlagsCodec.Difficulty(gameFlags), references, defaults);
        references.Consume(allocated);
    }
    public WorldHostSavedCharacterSource Source { get; }
    public GoldSavedCharacterReferencePlan ReferencePlan { get; }
    public GoldSavedCharacterImportPreparation Import { get; }
    public GoldParticipantCharacterUpload Packets { get; }
    public WorldHostHeroConstruction HeroConstruction { get; }
    public SacredSavedAnimationRequest AnimationRequest { get; }
    /// <summary>Authored position selected from original MultiStart.bin. Actor
    /// placement must still resolve/apply it; its raw sector may be zero.</summary>
    public SacredMultiplayerStartPositionLayout EntryPosition { get; }
    public bool IsCurrent => _isCurrent();

    internal void RestoreCharacterAndItems()
    {
        var saved = Source.Records.Hero.Creature;
        HeroConstruction.RestorePhysical(Source.Installation, saved);
        HeroConstruction.RestoreCreature(Source.Installation, saved);
        HeroConstruction.CompleteHeroPostLoad();
        HeroConstruction.RestoreSavedItems(Source.Installation, ReferencePlan);
        HeroConstruction.CompleteSavedItemPostLoad();
        HeroConstruction.BindSavedEquipmentAndInventories(ReferencePlan);
    }

    internal void PrepareWorldEntry()
    {
        HeroConstruction.CompleteSavedWorldPrelude(Source.Installation);
        HeroConstruction.ReactivateBodyModel();
        HeroConstruction.PrepareSavedLoaderTail();
        HeroConstruction.PlaceCampaignEntry(EntryPosition);
        HeroConstruction.PrepareRuntimePublication(ReferencePlan);
    }

    public string ActorBindingBlocker => WorldHostCharacterDiagnostics.DescribeBinding(HeroConstruction);
}
