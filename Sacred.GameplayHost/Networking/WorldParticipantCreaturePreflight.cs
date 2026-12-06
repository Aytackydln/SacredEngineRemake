using Sacred.Assets.GameBin;
using Sacred.Core.GameBin.Scripts;
using Sacred.Core.Runtime;
using Sacred.Core.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Networking;

/// <summary>Handles the native skip check and diagnoses a CreateNPC whose constructor is unavailable.</summary>
internal sealed class WorldParticipantCreaturePreflight(GoldWorldReplica replicas, SacredSectorIndex index, SacredRandomSequence random)
{
    private readonly SacredSectorGrid _grid = index.CreateGrid();
    public WorldParticipantCreatureRequest? Pending { get; private set; }
    public int SkippedEntries { get; private set; }

    public void ClearPending() => Pending = null;

    public void RequireSupportedFallback(WorldScriptExecutionContext context, SacredScriptCommand command, uint networkSpeed)
    {
        // Gold takes this random draw before decoding even an explicit Facing.
        // The native inclusive range is 0..360 (modulo 361).
        var randomFacing = (ushort)(random.Next() % 361);
        var creation = SacredScriptCreatureCreationReader.Read(command,
            name => context.Definitions.ResolvePosition(name, context.Random, context.PositionAllowed), context.Variables.Find);
        var named = creation.Name is null ? GoldScriptResourceLayout.UnnamedResource :
            replicas.ScriptResources.FindLocalResource(creation.Name);
        if (named is { } known && (creation.TypeId == 0 || creation.PlacementInput.X == -1 ||
            SacredScriptCreatureEntryPolicy.SkipMultiplayerEntry(creation, context.IsEnteringSector, known, networkSpeed)))
        {
            Pending = null;
            SkippedEntries++;
            return;
        }
        var placement = WorldScriptCreaturePlacement.Resolve(creation, _grid);
        SacredScriptCreatureReplacement? replacement = null;
        // Gold 0x482F18: the supported subset has no special command-mode flags;
        // 0x6B must explicitly select zero. Omitted input -1 skips substitution.
        if ((creation.ConstructionFlags & 0x3C) == 0 && creation.Flag2B7Mask08Input == 0 && placement is { } position && index.TryGetSector(position.Sector, out var placedSector))
            replacement = SacredScriptRegionReplacementTable.Read(
                replicas.WorldBanks.Current[GoldWorldBankLayout.Bank1Opcode].Globals!.SecondBlock)
                .Resolve(placedSector.Environment.Region, creation.TypeId, creation.Behavior);
        var existing = named is { } resource && resource is not 0 and not uint.MaxValue ? replicas.FindScriptObject(resource) : null;
        Pending = new(command.FileOffset, creation, placement)
            { NamedResource = named, ExistingObjectReference = existing, RegionalReplacement = replacement,
                FacingDegrees = creation.FacingDegrees ?? randomFacing };
        var target = placement is { } point ? $"{point.X},{point.Y},{point.Surface}, sector {point.Sector}" : "native early-return placement";
        // This preflight deliberately earns no execution credit. Even an early
        // return can consume RNG/name state before placement, and constructing an
        // actor also requires native level, equipment and publication services.
        throw new InvalidDataException($"CreateNPC resource {Pending.EffectiveTypeId} (authored {creation.TypeId}), position {target}, behavior 0x{Pending.EffectiveBehaviorFlags:X8}, aggression {creation.Aggression}, group {creation.Group}, level input {creation.LevelInput} requires native RNG/name handling, creature construction, level/value initialization, equipment and publication services.");
    }
}
