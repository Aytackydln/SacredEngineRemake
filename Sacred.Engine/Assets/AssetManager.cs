using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Assets.Executable;
using Sacred.Assets.Paks.Creature;
using Sacred.Assets.Paks.Mixed;
using Sacred.Assets.Paks.Models;
using Sacred.Assets.Paks.Texture;
using Sacred.Assets.Paks.Tiles;
using Sacred.Core.GameBin.Balance;
using Sacred.Core.GameBin.Sets;
using Sacred.Core.GameRes;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Weapon;
using Sacred.Engine.Graphics.Sprites;
using Sacred.Engine.Scene.InGame;
using Sacred.GameplayHost.World;
using Sacred.GameplayHost.Scripting;
using Sacred.Granny.Abstractions;
using Sacred.Granny.Animation;
using Sacred.Granny.Assets;
using Sacred.Inventory.Actors;
using Sacred.Inventory.Effects;
using Sacred.Inventory.Items;
using Sacred.Inventory.Stats;
using Sacred.Particles;
using Sacred.World.Objects;

namespace Sacred.Engine.Assets;

public sealed partial class AssetManager : IDisposable, IGameplayResourceCatalog
{
    private const int DefaultMaxCache = 256;

    private static readonly IReadOnlyDictionary<string, ModelTextureReference> EmptyTextureAliases =
        new Dictionary<string, ModelTextureReference>(StringComparer.OrdinalIgnoreCase);

    private readonly ModelsPakArchive _modelsPak;
    public Task<GrnAnimationClip?> LoadFxAnimationAsync(string name) =>
        _modelsPak.LoadDefaultCharacterAnimationAsync(name);
    private readonly PrioritizedAssetLoadScheduler _assetLoads = new();
    private readonly GrnModelCache _models;

    private readonly PlayerAnimationCache _playerAnimations;
    private bool _disposed;
    internal bool LeaveTextureArchiveOpen { get; init; }
    internal ITextureSource? TextureSource { get => Textures.SourceOverride; init => Textures.SourceOverride = value; }
    internal EngineAssetCatalog Catalog { get; }
    internal EngineTextureAssets Textures { get; }
    internal EngineWorldSpriteAssets WorldSprites { get; }

    public float PlayableCharacterLightRadius => Catalog.PlayableCharacterLightRadius;
    public IReadOnlyList<SacredSetEntry> ItemSets => Catalog.ItemSets;
    public GameResStore Resources { get; }
    public CreaturePakArchive? CreatureTemplates { get; init; }
    internal Lazy<WorldCreatureScalarResultAssets?>? OfflineCombatResults { get; init; }
    internal Lazy<Sacred.Assets.Paks.Weapon.SacredObjectTemplateArchive>? OfflineEquipmentRecords { get; init; }
    internal Sacred.Assets.GameBin.Balance.SacredOrdinaryAttackBalance? OrdinaryAttackBalance { get; init; }
    public SacredMovementCalculator? MovementCalculator { get; init; }
    public SacredCastingCalculator? CastingCalculator { get; init; }
    public SacredAttackSpeedCalculator? AttackSpeedCalculator { get; init; }
    public Sacred.Assets.Executable.SacredMeleeReachDefinitions? MeleeReach { get; init; }
    internal SacredCreatureSelectionDefinitions? CreatureSelection { get; init; }
    public SacredNpcConversationDefinitions? NpcConversations { get; init; }
    public SacredCreatureMarkerBalance? CreatureMarkerBalance { get; init; }
    public SacredCreatureBalance? CreatureBalance { get; init; }

    internal AssetManager(
        TexturePakArchive texturePak,
        TilesPakArchive tilesPak,
        IReadOnlyList<ItemsPakEntry> items,
        IReadOnlyList<SacredEquipment> equipment,
        IReadOnlyList<SacredSetEntry> itemSets,
        MixedPakArchive mixedPak,
        ModelsPakArchive modelsPak,
        GameResStore? resources = null)
    {
        ArgumentNullException.ThrowIfNull(texturePak);
        ArgumentNullException.ThrowIfNull(tilesPak);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(equipment);
        ArgumentNullException.ThrowIfNull(itemSets);
        ArgumentNullException.ThrowIfNull(mixedPak);
        ArgumentNullException.ThrowIfNull(modelsPak);

        Textures = new(texturePak, _assetLoads);
        _models = new(modelsPak, _assetLoads, DefaultMaxCache);
        _playerAnimations = new(modelsPak, DefaultMaxCache);
        Catalog = new(tilesPak, items, equipment, itemSets);
        WorldSprites = new(Catalog, mixedPak, Textures, DefaultMaxCache);
        Resources = resources ?? GameResStore.Empty;
        _modelsPak = modelsPak;
    }

    public int PlayerCharacterCount => TestCharacters.All.Count;

    internal PlayerCharacterLoadout CreatePlayerCharacterLoadout(uint entryId)
    {
        var definition = GetPlayerCharacterDefinition(entryId);
        var template = CreatureTemplates?.Entries.FirstOrDefault(candidate =>
            candidate.PlayableClassMask == definition.CharacterClass.ToMask());
        var actor = new SacredGameActor(definition.CharacterClass, template);
        actor.Progression.SetLevel(20);
        if (MovementCalculator is { } movement) actor.ConfigureMovement(movement);
        if (AttackSpeedCalculator is { } attackSpeed)
        {
            var currentTemplate = Catalog.GetItem(definition.BaseItemId) is { } item ? CreatureTemplates?.ResolveTemplate(item) : null;
            actor.ConfigureAttackSpeed(attackSpeed, currentTemplate?.ItemType ?? template?.ItemType ?? 0);
        }
        Catalog.ConfigureAppearance(actor);
        foreach (var (slot, itemId) in definition.Items)
        {
            if (!Catalog.TryGetEquipmentResource(itemId, out var equipment))
                continue;

            var target = actor.EquipmentSlots.FirstOrDefault(candidate =>
                candidate.Type == slot.ToEquipmentSlotType() && candidate.Equipment is null);
            if (target is not null)
            {
                // Developer loadouts retain explicit dual-wield hand placement.
                // Armor/accessory assignments must agree with the authored item family.
                if (target.Type is EquipmentSlotType.LeftHand or EquipmentSlotType.RightHand)
                    target.Equip(equipment);
                else
                    actor.Equip(actor.EquipmentSlots.IndexOf(target), SacredItemInstance.FromDefinition(equipment));
            }
        }

        return new PlayerCharacterLoadout(entryId, definition, actor);
    }

    public IReadOnlyList<SacredEquipment> ResolveItemSetEquipment(int setIndex) => Catalog.ResolveItemSetEquipment(setIndex);
    public bool CanEquipItemSet(int setIndex, SacredCharacterClass characterClass) => Catalog.CanEquipItemSet(setIndex, characterClass);

    public Task<TextureAsset> LoadTextureAsync(string textureName, CancellationToken cancellationToken = default) =>
        Textures.LoadTextureAsync(textureName, cancellationToken);

    public Task<TextureAsset> LoadTextureAsync(uint textureId, CancellationToken cancellationToken = default) =>
        Textures.LoadTextureAsync(textureId, cancellationToken);

    public Task<TextureAsset> LoadModelTextureAsync(string textureName, CancellationToken cancellationToken = default) =>
        Textures.LoadModelTextureAsync(textureName, cancellationToken);

    internal Task<T> ScheduleVisiblePreparation<T>(Func<T> operation) =>
        _assetLoads.Schedule(AssetLoadPriority.Visible, operation);

    public TileDefinition? GetTileDefinition(uint tileId) => Catalog.GetTileDefinition(tileId);
    public ItemsPakEntry? GetItem(uint typeId) => Catalog.GetItem(typeId);

    /// <summary>Loads a static world model and resolves its Items.pak texture overrides.</summary>
    public async Task<WorldModelAsset?> LoadWorldModelAsync(uint typeId, CancellationToken cancellationToken = default)
    {
        var item = Catalog.GetItem(typeId);
        if (item is not { } value || string.IsNullOrWhiteSpace(value.ModelName))
            return null;

        // These live world props have a bounded caller queue. Do not route them
        // through the character/texture scheduler: a queued dependency there can
        // leave a sector's chest and barrel requests pending indefinitely.
        var modelTask = _modelsPak.LoadModelAsync(
            Path.GetFileName(value.ModelName),
            GrnMeshExtractionMode.PrimarySlice,
            cancellationToken);
        // Sequence availability comes from each model's motions[] table. This covers doors,
        // chests and breakable barrels without assigning behavior from model names or IDs.
        var interactionAnimationTask = _modelsPak.LoadModelAnimationAsync(
            Path.GetFileName(value.ModelName), WorldDoorMotion.Open, cancellationToken);
        var resetAnimationTask = _modelsPak.LoadModelAnimationAsync(
            Path.GetFileName(value.ModelName), WorldDoorMotion.Close, cancellationToken);
        await Task.WhenAll(modelTask, interactionAnimationTask, resetAnimationTask).ConfigureAwait(false);
        var model = await modelTask.ConfigureAwait(false);
        if (model.Mesh is null)
            return null;

        return new WorldModelAsset(
            value,
            model,
            CreateModelTextureAliases(model, value),
            await interactionAnimationTask.ConfigureAwait(false),
            await resetAnimationTask.ConfigureAwait(false));
    }

    internal bool HasWorldModel(ItemsPakEntry item) => _modelsPak.ContainsResource(Path.GetFileName(item.ModelName));

    public bool TryGetStaticSpriteOrRequest(uint typeId, out StaticSpriteAsset? sprite) => WorldSprites.TryGetStaticSpriteOrRequest(typeId, out sprite);
    public Task<StaticSpriteAsset?> GetStaticSpriteAsync(uint typeId) => WorldSprites.GetStaticSpriteAsync(typeId);

    public bool TryGetMiniObjectSpriteOrRequest(uint typeId, byte sourceX, byte sourceY, byte sourceSize,
        byte animationFrameDurationTicks, byte animationFrameCount, out StaticSpriteAsset? sprite) =>
        WorldSprites.TryGetMiniObjectSpriteOrRequest(typeId, sourceX, sourceY, sourceSize,
            animationFrameDurationTicks, animationFrameCount, out sprite);

    public Task<StaticSpriteAsset?> GetStaticWorldSpriteAsync(uint typeId, byte sourceX, byte sourceY, byte sourceSize,
        byte animationFrameDurationTicks, byte animationFrameCount) =>
        WorldSprites.GetStaticWorldSpriteAsync(typeId, sourceX, sourceY, sourceSize, animationFrameDurationTicks, animationFrameCount);

    public bool TryGetWorldParticleSpriteOrRequest(ParticleSpriteReference reference, out StaticSpriteAsset? sprite) =>
        WorldSprites.TryGetWorldParticleSpriteOrRequest(reference, out sprite);

    public bool TryGetStaticShadowAtlasOrRequest(out StaticSpriteAsset? atlas) => WorldSprites.TryGetStaticShadowAtlasOrRequest(out atlas);

    public bool TryGetTextureFrameSequenceOrRequest(string frameNameFormat, int frameCount, out TextureFrameSequenceAsset? sequence) =>
        WorldSprites.TryGetTextureFrameSequenceOrRequest(frameNameFormat, frameCount, out sequence);

    internal async Task<WorldModelAsset> LoadEquipmentPreviewAsync(SacredEquipment equipment)
    {
        var model = await LoadGrnModelAsync(equipment.Item.ModelName).ConfigureAwait(false);
        return new(equipment.Item, model, CreateModelTextureAliases(model, equipment.Item), null, null);
    }

    public Task<GrnAsset> LoadGrnModelAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        return LoadGrnModelAsync(
            relativePath,
            GrnMeshExtractionMode.PrimarySlice,
            AssetLoadPriority.Critical,
            cancellationToken);
    }


    private Task<GrnAsset> LoadGrnModelAsync(string relativePath, GrnMeshExtractionMode meshExtractionMode, AssetLoadPriority priority,
        CancellationToken cancellationToken = default) =>
        _models.LoadAsync(relativePath, meshExtractionMode, priority, cancellationToken);

    internal Task<PlayerCharacterAsset> LoadPlayerCharacterAsync(
        PlayerCharacterLoadout loadout,
        CancellationToken cancellationToken = default) =>
        _assetLoads.Schedule(
            AssetLoadPriority.Critical,
            () => LoadPlayerCharacterCoreAsync(loadout, cancellationToken));

    private async Task<PlayerCharacterAsset> LoadPlayerCharacterCoreAsync(
        PlayerCharacterLoadout loadout,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var definition = loadout.Definition;
        var item = ResolvePlayerCharacterItem(definition.BaseItemId);
        var attachmentItems = ResolvePlayerCharacterItems(loadout.Actor, item.ItemIndex == VampiressForm.Vampire);
        var modelName = item.ModelName;

        var model = await _modelsPak.LoadCharacterBaseModelAsync(
                modelName,
                CreateModelAttachmentReferences(attachmentItems),
                cancellationToken)
            .ConfigureAwait(false);

        var attachmentModels = await Task.WhenAll(attachmentItems.Select(attachmentItem =>
            _models.LoadAttachmentAsync(
                attachmentItem.Item.ModelName,
                cancellationToken))).ConfigureAwait(false);
        var textureAliases = CreatePlayerCharacterTextureAliases(
                model,
                item,
                attachmentItems,
                attachmentModels);
        var equipmentEffects = EquipmentEffectSceneFactory.Create(
            model,
            CreateEquipmentEffectAttachments(attachmentItems, attachmentModels), true);
        cancellationToken.ThrowIfCancellationRequested();

        return new PlayerCharacterAsset(
            item.ItemIndex,
            definition.DisplayName,
            modelName,
            model,
            textureAliases,
            equipmentEffects,
            item.ItemIndex == VampiressForm.Vampire ? CharacterMotionWeaponStyle.BareHanded : CharacterWeaponStyleResolver.Resolve(loadout.Actor));
    }

    public Task<PlayerCharacterAnimations?> LoadPlayerCharacterAnimationsAsync(PlayerCharacterAsset player,
        CancellationToken cancellationToken = default) => _playerAnimations.LoadAsync(player.ModelName, player.WeaponStyle, cancellationToken);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        WorldSprites.StopQueue();
        _assetLoads.Dispose();
        Textures.ClearForShutdown();
        WorldSprites.ClearForShutdown();

        _playerAnimations.ClearForShutdown();
        _models.ClearForShutdown();
        if (!LeaveTextureArchiveOpen)
            Textures.Archive.Dispose();
        _modelsPak.Dispose();
    }

    private static TestCharacterDefinition GetPlayerCharacterDefinition(uint entryId)
    {
        var definitionIndex = checked((int)entryId - 1);
        if ((uint)definitionIndex >= (uint)TestCharacters.All.Count)
            throw new FileNotFoundException($"Player character slot {entryId} was not configured.");

        return TestCharacters.All[definitionIndex];
    }

    private ItemsPakEntry ResolvePlayerCharacterItem(uint itemId)
    {
        if (Catalog.GetItem(itemId) is not { } item)
            throw new FileNotFoundException($"Player character row {itemId} was not found in Items.pak.");

        if (string.IsNullOrWhiteSpace(item.ModelName))
            throw new FileNotFoundException($"Player character row {itemId} does not reference a model in Items.pak.");

        return item;
    }

    private PlayerCharacterAttachmentItem[] ResolvePlayerCharacterItems(SacredGameActor actor, bool bareHands)
    {
        var occurrences = new Dictionary<EquipmentSlotType, int>();
        var attachments = new List<PlayerCharacterAttachmentItem>();
        foreach (var slot in actor.EquipmentSlots)
        {
            if (bareHands && slot.Type is EquipmentSlotType.LeftHand or EquipmentSlotType.RightHand) continue;
            var occurrence = occurrences.GetValueOrDefault(slot.Type);
            occurrences[slot.Type] = occurrence + 1;
            if (slot.VisualEquipment is { Item.ModelName.Length: > 0 } equipment)
                attachments.Add(new(slot.Type, equipment) { SlotOccurrence = occurrence, Instance = slot.Instance });
        }
        return attachments.ToArray();
    }

    private IReadOnlyDictionary<string, ModelTextureReference> CreatePlayerCharacterTextureAliases(
        GrnAsset model,
        ItemsPakEntry baseItem,
        IReadOnlyList<PlayerCharacterAttachmentItem> attachmentItems,
        IReadOnlyList<GrnAsset> attachmentModels)
    {
        if (model.Mesh is null)
            return EmptyTextureAliases;

        var aliases = new Dictionary<string, ModelTextureReference>(StringComparer.OrdinalIgnoreCase);
        AddItemTextureAliases(aliases, model, baseItem);

        for (var index = 0; index < attachmentItems.Count; index++)
        {
            AddItemTextureAliases(aliases, attachmentModels[index], attachmentItems[index].Item);
        }

        return aliases.Count == 0 ? EmptyTextureAliases : aliases;
    }

    private IReadOnlyDictionary<string, ModelTextureReference> CreateModelTextureAliases(
        GrnAsset model,
        ItemsPakEntry item)
    {
        if (model.Mesh is null)
            return EmptyTextureAliases;

        var aliases = new Dictionary<string, ModelTextureReference>(StringComparer.OrdinalIgnoreCase);
        AddItemTextureAliases(aliases, model, item);
        return aliases.Count == 0 ? EmptyTextureAliases : aliases;
    }

    private EquipmentEffectAttachment[] CreateEquipmentEffectAttachments(
        IReadOnlyList<PlayerCharacterAttachmentItem> attachmentItems,
        IReadOnlyList<GrnAsset> attachmentModels)
    {
        var effects = new List<EquipmentEffectAttachment>();
        for (var index = 0; index < attachmentItems.Count; index++)
        {
            var attachmentItem = attachmentItems[index];
            var boundsSize = attachmentModels[index].Diagnostics?.WholeModelBounds is { } bounds
                ? Vector3.Distance(bounds.Min, bounds.Max)
                : 40.0f;
            effects.Add(new EquipmentEffectAttachment(
                index + 1,
                attachmentItem.Item.ModelName,
                EquipmentModelPlacement.Resolve(attachmentItem.SlotType, attachmentItem.Equipment.EquipmentType, attachmentItem.SlotOccurrence).TargetBone,
                attachmentItem.Equipment.Damage,
                boundsSize)
            {
                Instance = attachmentItem.Instance,
                ItemId = attachmentItem.Item.ItemIndex,
                BaseItemId = attachmentItem.Equipment.BaseItemId,
                BonusTypes = attachmentItem.Equipment.BonusTypes,
                BonusGroups = attachmentItem.Equipment.BonusGroups,
                EquipmentType = attachmentItem.Equipment.EquipmentType,
                ItemEffectSelector = attachmentItem.Item.ModelDesc.EffectTextureIndex
            });
        }

        return effects.ToArray();
    }

    private static ModelAttachmentReference[] CreateModelAttachmentReferences(
        IReadOnlyList<PlayerCharacterAttachmentItem> attachments) =>
        attachments.Select(attachment =>
        {
            var placement = EquipmentModelPlacement.Resolve(attachment.SlotType, attachment.Equipment.EquipmentType, attachment.SlotOccurrence);
            return new ModelAttachmentReference(attachment.Item.ModelName, placement.TargetBone, placement.SourceBone)
            {
                IsEquippedItem = attachment.Instance is not null,
                IsArmor = !attachment.Item.ModelDesc.IsEquipmentFallback &&
                    attachment.Item.ModelDesc.Category is SacredItemCategory.ChestArmor or SacredItemCategory.Helmet or
                        SacredItemCategory.FootArmor or SacredItemCategory.Belt or SacredItemCategory.ShoulderArmor or
                        SacredItemCategory.ArmArmor or SacredItemCategory.LegArmor or SacredItemCategory.Gloves
            };
        }).ToArray();

    private static (string? TargetBone, string? SourceBone) AttachmentPlacement(
        EquipmentSlotType slot,
        SacredEquipmentType? equipmentType) => EquipmentModelPlacement.Resolve(slot, equipmentType);

    private void AddItemTextureAliases(
        Dictionary<string, ModelTextureReference> aliases,
        GrnAsset model,
        ItemsPakEntry item)
    {
        if (model.Mesh is null)
            return;

        var modelHasEffectTextureSurface = ModelHasEffectTextureSurface(model, item);
        var preferItemTexture = model.Mesh.Surfaces
            .Select(static surface => surface.TextureName)
            .Where(static textureName => !string.IsNullOrWhiteSpace(textureName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(2)
            .Count() == 1;
        foreach (var surface in model.Mesh.Surfaces)
        {
            if (string.IsNullOrWhiteSpace(surface.TextureName))
                continue;

            var reference = ModelTextureResolver.Resolve(
                Textures.Archive,
                item.ModelDesc.TextureId,
                item.ModelDesc.EffectTextureId,
                item.ModelDesc.GraphicFlags,
                modelHasEffectTextureSurface,
                preferItemTexture,
                surface.TextureName, item.ModelDesc.EffectTextureIndex);

            if (!reference.Animation.IsAnimated &&
                !reference.HasOverlay &&
                string.Equals(reference.TextureName, surface.TextureName, StringComparison.OrdinalIgnoreCase))
                continue;

            aliases[surface.TextureName] = reference;
        }
    }

    private bool ModelHasEffectTextureSurface(GrnAsset model, ItemsPakEntry item)
    {
        if (model.Mesh is null ||
            item.ModelDesc.EffectTextureId == 0 ||
            !Textures.Archive.TryGetTextureName(item.ModelDesc.EffectTextureId, out var effectTextureName))
        {
            return false;
        }

        foreach (var surface in model.Mesh.Surfaces)
        {
            if (!string.IsNullOrWhiteSpace(surface.TextureName) &&
                Textures.Archive.TryResolveTextureName(surface.TextureName, out var resolvedName) &&
                string.Equals(resolvedName, effectTextureName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public bool TryGetEquipmentResource(uint itemId, out SacredEquipment equipment) => Catalog.TryGetEquipmentResource(itemId, out equipment);

    private readonly record struct PlayerCharacterAttachmentItem(
        EquipmentSlotType SlotType,
        SacredEquipment Equipment)
    {
        public SacredItemInstance? Instance { get; init; }
        public int SlotOccurrence { get; init; }
        public ItemsPakEntry Item => Equipment.Item;
    }
}
