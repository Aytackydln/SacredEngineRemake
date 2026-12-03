using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Assets.CombatArts;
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
    // Initial capacities reduce resizing; texture retention is bounded by the LRU limits.
    private const int MaxTextureCacheEntries = 64;
    private const int MaxModelTextureCacheEntries = 128;
    private const int DefaultMaxCache = 256;
    
    private static readonly IReadOnlyDictionary<string, ModelTextureReference> EmptyTextureAliases =
        new Dictionary<string, ModelTextureReference>(StringComparer.OrdinalIgnoreCase);

    private readonly TexturePakArchive _texturePak;
    private readonly TilesPakArchive _tilesPak;
    private readonly FrozenDictionary<ushort, ItemsPakEntry> _itemsByModelId;
    private readonly FrozenDictionary<uint, ItemsPakEntry[]> _itemsByItemId;
    private readonly FrozenDictionary<ushort, SacredEquipment> _equipmentByModelId;
    private readonly SacredCombatArtCatalog _combatArts;
    private readonly IReadOnlyList<SacredEquipment>[] _itemSetEquipment;
    private readonly MixedPakArchive _mixedPak;
    private readonly ModelsPakArchive _modelsPak;
    public Task<GrnAnimationClip?> LoadFxAnimationAsync(string name) =>
        _modelsPak.LoadDefaultCharacterAnimationAsync(name);
    private readonly Dictionary<string, TextureCacheEntry> _textures = new(MaxTextureCacheEntries, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<TextureAsset>> _textureLoads = new(MaxTextureCacheEntries, StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _textureLru = [];
    private readonly SemaphoreSlim _textureLock = new(1, 1);

    private readonly Dictionary<string, TextureCacheEntry> _modelTextures = new(MaxModelTextureCacheEntries, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<TextureAsset>> _modelTextureLoads = new(MaxModelTextureCacheEntries, StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _modelTextureLru = [];
    private readonly SemaphoreSlim _modelTextureLock = new(1, 1);

    private readonly Dictionary<StaticSpriteAssetKey, StaticSpriteAsset?> _staticSprites = new(DefaultMaxCache);
    private readonly Dictionary<StaticSpriteAssetKey, TaskCompletionSource<StaticSpriteAsset?>> _staticSpriteLoads =
        new(DefaultMaxCache);
    private readonly SemaphoreSlim _staticSpriteLock = new(1, 1);
    private readonly PrioritizedAssetLoadScheduler _assetLoads = new();
    private readonly WorldSpriteLoadQueue _worldSpriteLoadQueue = new();
    private readonly MiniObjectSpriteLoader _miniObjectSprites;
    private readonly WorldParticleSpriteLoader _worldParticleSprites;
    private readonly StaticShadowAtlasLoader _staticShadowAtlas;

    private readonly Dictionary<string, TextureFrameSequenceAsset?> _textureFrameSequences =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<TextureFrameSequenceAsset?>> _textureFrameSequenceLoads =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _textureFrameSequenceLock = new(1, 1);

    private readonly Dictionary<string, GrnAsset> _grnModels = new(DefaultMaxCache, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<GrnAsset>> _grnModelLoads = new(DefaultMaxCache, StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _modelLock = new(1, 1);

    private readonly Dictionary<string, PlayerCharacterAnimations?> _playerCharacterAnimations =
        new(DefaultMaxCache, StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _playerAnimationLock = new(1, 1);
    private bool _disposed;
    internal bool LeaveTextureArchiveOpen { get; init; }
    internal ITextureSource? TextureSource { get; init; }

    public float PlayableCharacterLightRadius { get; }
    public IReadOnlyList<SacredSetEntry> ItemSets { get; }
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

        _texturePak = texturePak;
        _tilesPak = tilesPak;
        _itemsByModelId = items.ToFrozenDictionary(static item => item.ItemIndex);
        PlayableCharacterLightRadius = FindLargestAuthoredLightRadius(items);
        ItemSets = itemSets;
        Resources = resources ?? GameResStore.Empty;
        _equipmentByModelId = SacredEquipmentVisualResolver.Resolve(_itemsByModelId, equipment)
            .ToFrozenDictionary(static item => checked((ushort)item.IdemId));
        _combatArts = new(items, equipment);
        _itemsByModelId = items.Select(item => _equipmentByModelId.TryGetValue(item.ItemIndex, out var entry)
                ? entry.Item : item).ToFrozenDictionary(static item => item.ItemIndex);
        _itemsByItemId = _itemsByModelId.Values
            .GroupBy(static item => item.ModelDesc.ItemId)
            .ToFrozenDictionary(static group => group.Key, static group => group.ToArray());
        _itemSetEquipment = ResolveItemSetEquipment(itemSets);
        _mixedPak = mixedPak;
        _miniObjectSprites = new MiniObjectSpriteLoader(
            textureId => LoadTextureAsync(textureId, AssetLoadPriority.Visible),
            _worldSpriteLoadQueue);
        _worldParticleSprites = new WorldParticleSpriteLoader(
            textureName => LoadTextureAsync(textureName, AssetLoadPriority.Background),
            _worldSpriteLoadQueue);
        _staticShadowAtlas = new StaticShadowAtlasLoader(
            textureName => LoadTextureAsync(textureName, AssetLoadPriority.Background),
            _worldSpriteLoadQueue);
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
            var currentTemplate = GetItem(definition.BaseItemId) is { } item ? CreatureTemplates?.ResolveTemplate(item) : null;
            actor.ConfigureAttackSpeed(attackSpeed, currentTemplate?.ItemType ?? template?.ItemType ?? 0);
        }
        SacredActorAppearance.Configure(actor, _equipmentByModelId.Values);
        actor.Progression.ConfigureCombatArts(_combatArts.Entries);
        foreach (var (slot, itemId) in definition.Items)
        {
            if (!TryResolveEquipment(itemId, out var equipment))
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

    public IReadOnlyList<SacredEquipment> ResolveItemSetEquipment(int setIndex)
    {
        if ((uint)setIndex >= (uint)ItemSets.Count)
            return [];

        return _itemSetEquipment[setIndex];
    }

    public bool CanEquipItemSet(int setIndex, SacredCharacterClass characterClass)
    {
        if ((uint)setIndex >= (uint)ItemSets.Count)
            return false;

        var equipment = ResolveItemSetEquipment(setIndex);
        return equipment.Count == ItemSets[setIndex].ItemIds.Count &&
               equipment.Count > 0 &&
               equipment.All(item => EquipmentSlotRules.CanEquip(characterClass, item));
    }

    private static float FindLargestAuthoredLightRadius(IEnumerable<ItemsPakEntry> items) =>
        items.Where(static item => item.ModelDesc.IsWorldLightMarker)
            .Select(static item => (float)item.ModelDesc.Radius)
            .DefaultIfEmpty()
            .Max();

    public Task<TextureAsset> LoadTextureAsync(string textureName, CancellationToken cancellationToken = default)
        => LoadTextureAsync(textureName, AssetLoadPriority.Visible, cancellationToken);

    private Task<TextureAsset> LoadTextureAsync(
        string textureName,
        AssetLoadPriority priority,
        CancellationToken cancellationToken = default) =>
        LoadTextureAsync(
            TextureSource ?? _texturePak,
            textureName,
            _textures,
            _textureLoads,
            _textureLru,
            _textureLock,
            MaxTextureCacheEntries,
            priority,
            cancellationToken);

    public Task<TextureAsset> LoadTextureAsync(uint textureId, CancellationToken cancellationToken = default)
        => LoadTextureAsync(textureId, AssetLoadPriority.Visible, cancellationToken);

    internal Task<TextureAsset> LoadTerrainTextureAsync(
        string textureName,
        CancellationToken cancellationToken = default) =>
        LoadTextureAsync(textureName, AssetLoadPriority.Background, cancellationToken);

    internal Task<T> ScheduleVisiblePreparation<T>(Func<T> operation) =>
        _assetLoads.Schedule(AssetLoadPriority.Visible, operation);

    private Task<TextureAsset> LoadTextureAsync(
        uint textureId,
        AssetLoadPriority priority,
        CancellationToken cancellationToken = default)
    {
        if (!_texturePak.TryGetTextureName(textureId, out var textureName))
        {
            return Task.FromException<TextureAsset>(
                new FileNotFoundException($"Texture entry #{textureId} was not found."));
        }

        return LoadTextureAsync(
            TextureSource ?? _texturePak,
            textureName,
            _textures,
            _textureLoads,
            _textureLru,
            _textureLock,
            MaxTextureCacheEntries,
            priority,
            cancellationToken);
    }

    public Task<TextureAsset> LoadModelTextureAsync(string textureName, CancellationToken cancellationToken = default)
    {
        return LoadTextureAsync(
            TextureSource ?? _texturePak,
            textureName,
            _modelTextures,
            _modelTextureLoads,
            _modelTextureLru,
            _modelTextureLock,
            MaxModelTextureCacheEntries,
            AssetLoadPriority.Critical,
            cancellationToken);
    }

    internal void ReleaseModelTexture(string textureName, TextureAsset asset)
    {
        // Called after the pixels have reached upload buffers, including from the copy worker.
        // Missing this opportunistic trim is harmless: the bounded LRU will evict it later.
        if (!_modelTextureLock.Wait(0))
            return;
        try
        {
            if (!_modelTextures.TryGetValue(textureName, out var cached) ||
                !ReferenceEquals(cached.Asset, asset))
            {
                return;
            }

            _modelTextures.Remove(textureName);
            _modelTextureLru.Remove(cached.Node);
        }
        finally
        {
            _modelTextureLock.Release();
        }
    }

    private async Task<TextureAsset> LoadTextureAsync(ITextureSource archive,
        string textureName,
        IDictionary<string, TextureCacheEntry> cache,
        Dictionary<string, Task<TextureAsset>> loads,
        LinkedList<string> lru,
        SemaphoreSlim cacheLock,
        int maxCacheEntries,
        AssetLoadPriority priority,
        CancellationToken cancellationToken)
    {
        Task<TextureAsset> loadTask;
        await cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (cache.TryGetValue(textureName, out var cached))
            {
                lru.Remove(cached.Node);
                lru.AddFirst(cached.Node);
                return cached.Asset;
            }

            if (loads.TryGetValue(textureName, out var existingLoadTask))
            {
                loadTask = existingLoadTask;
            }
            else
            {
                loadTask = _assetLoads.Schedule(
                    priority,
                    () => LoadAndCacheTextureAsync(
                        archive,
                        textureName,
                        cache,
                        loads,
                        lru,
                        cacheLock,
                        maxCacheEntries));
                loads[textureName] = loadTask;
            }
        }
        finally
        {
            cacheLock.Release();
        }

        return await (cancellationToken.CanBeCanceled ? loadTask.WaitAsync(cancellationToken) : loadTask)
            .ConfigureAwait(false);
    }

    private async Task<TextureAsset> LoadAndCacheTextureAsync(ITextureSource archive,
        string textureName,
        IDictionary<string, TextureCacheEntry> cache,
        Dictionary<string, Task<TextureAsset>> loads,
        LinkedList<string> lru,
        SemaphoreSlim cacheLock,
        int maxCacheEntries)
    {
        TextureAsset asset;
        try
        {
            asset = await archive.LoadTextureAsync(textureName).ConfigureAwait(false);
        }
        catch
        {
            await cacheLock.WaitAsync().ConfigureAwait(false);
            try
            {
                loads.Remove(textureName);
            }
            finally
            {
                cacheLock.Release();
            }

            throw;
        }

        await cacheLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (cache.TryGetValue(textureName, out var cached))
                return cached.Asset;

            var node = new LinkedListNode<string>(textureName);
            lru.AddFirst(node);
            cache[textureName] = new TextureCacheEntry(asset, node);
            EvictOldTextures(cache, lru, maxCacheEntries);

            return asset;
        }
        finally
        {
            loads.Remove(textureName);
            cacheLock.Release();
        }
    }

    private static void EvictOldTextures(
        IDictionary<string, TextureCacheEntry> cache,
        LinkedList<string> lru,
        int maxCacheEntries)
    {
        while (cache.Count > maxCacheEntries && lru.Last is { } last)
        {
            cache.Remove(last.Value);
            lru.RemoveLast();
        }
    }

    public TileDefinition? GetTileDefinition(uint tileId) => _tilesPak.Get(tileId);

    public ItemsPakEntry? GetItem(uint typeId)
    {
        if (typeId > ushort.MaxValue)
            return null;

        return _itemsByModelId.TryGetValue((ushort)typeId, out var item) ? item : null;
    }

    /// <summary>Loads a static world model and resolves its Items.pak texture overrides.</summary>
    public async Task<WorldModelAsset?> LoadWorldModelAsync(uint typeId, CancellationToken cancellationToken = default)
    {
        var item = GetItem(typeId);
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

    public bool TryGetStaticSpriteOrRequest(uint typeId, out StaticSpriteAsset? sprite)
    {
        sprite = null;

        var itemNullable = GetItem(typeId);
        if (itemNullable is null)
            return true;
        
        var item = itemNullable.Value;
        if(item.ModelDesc.MixedBaseGroupId == 0) 
            return true;
        

        var groupId = _mixedPak.ResolveGroupId(item.ModelDesc.MixedBaseGroupId);
        if (groupId is null)
            return true;

        var frameCount = Math.Max(1, (int)item.ModelDesc.StaticSpriteFrameCount);
        var frameDuration10Ms = frameCount > 1 ? item.ModelDesc.StaticSpriteFrameDuration10Ms : (byte)0;
        var key = new StaticSpriteAssetKey(groupId.Value, frameCount, frameDuration10Ms);

        // Render polling must never queue behind a loader publishing its result.
        if (!_staticSpriteLock.Wait(0))
            return false;

        try
        {
            if (_staticSprites.TryGetValue(key, out sprite))
                return true;

            if (!_staticSpriteLoads.ContainsKey(key))
            {
                _staticSpriteLoads.Add(
                    key,
                    new TaskCompletionSource<StaticSpriteAsset?>(
                        TaskCreationOptions.RunContinuationsAsynchronously));
                _worldSpriteLoadQueue.Enqueue(() => LoadAndCacheStaticSpriteAsync(key));
            }

            return false;
        }
        finally
        {
            _staticSpriteLock.Release();
        }
    }

    /// <summary>
    /// Resolves a mixed static sprite before a sector texture is submitted. The
    /// caller never holds the sprite-cache lock while awaiting the file load.
    /// </summary>
    public async Task<StaticSpriteAsset?> GetStaticSpriteAsync(uint typeId)
    {
        var itemNullable = GetItem(typeId);
        if (itemNullable is null)
            return null;
        
        var item = itemNullable.Value;
        if(item.ModelDesc.MixedBaseGroupId == 0) 
            return null;

        var groupId = _mixedPak.ResolveGroupId(item.ModelDesc.MixedBaseGroupId);
        if (groupId is null)
            return null;

        var frameCount = Math.Max(1, (int)item.ModelDesc.StaticSpriteFrameCount);
        var frameDuration10Ms = frameCount > 1 ? item.ModelDesc.StaticSpriteFrameDuration10Ms : (byte)0;
        var key = new StaticSpriteAssetKey(groupId.Value, frameCount, frameDuration10Ms);

        Task<StaticSpriteAsset?> load;
        await _staticSpriteLock.WaitAsync();
        try
        {
            if (_staticSprites.TryGetValue(key, out var cached))
                return cached;

            if (!_staticSpriteLoads.TryGetValue(key, out var completion))
            {
                completion = new TaskCompletionSource<StaticSpriteAsset?>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _staticSpriteLoads.Add(key, completion);
                _worldSpriteLoadQueue.Enqueue(() => LoadAndCacheStaticSpriteAsync(key));
            }

            load = completion.Task;
        }
        finally
        {
            _staticSpriteLock.Release();
        }

        return await load;
    }

    public bool TryGetMiniObjectSpriteOrRequest(
        uint typeId,
        byte sourceX,
        byte sourceY,
        byte sourceSize,
        byte animationFrameDurationTicks,
        byte animationFrameCount,
        out StaticSpriteAsset? sprite)
    {
        sprite = null;
        var item = GetItem(typeId);
        return item is null || _miniObjectSprites.TryGetOrRequest(
            item.Value,
            sourceX,
            sourceY,
            sourceSize,
            animationFrameDurationTicks,
            animationFrameCount,
            out sprite);
    }

    /// <summary>Waits for the static or mini-object source used by a static-world record.</summary>
    public async Task<StaticSpriteAsset?> GetStaticWorldSpriteAsync(
        uint typeId,
        byte sourceX,
        byte sourceY,
        byte sourceSize,
        byte animationFrameDurationTicks,
        byte animationFrameCount)
    {
        var sprite = await GetStaticSpriteAsync(typeId);
        if (sprite is not null)
            return sprite;

        var item = GetItem(typeId);
        return item is null
            ? null
            : await _miniObjectSprites.GetAsync(
                item.Value,
                sourceX,
                sourceY,
                sourceSize,
                animationFrameDurationTicks,
                animationFrameCount);
    }
    public bool TryGetWorldParticleSpriteOrRequest(
        ParticleSpriteReference reference,
        out StaticSpriteAsset? sprite) =>
        _worldParticleSprites.TryGetOrRequest(reference, out sprite);

    public bool TryGetStaticShadowAtlasOrRequest(out StaticSpriteAsset? atlas) =>
        _staticShadowAtlas.TryGetOrRequest(out atlas);

    public bool TryGetTextureFrameSequenceOrRequest(
        string frameNameFormat,
        int frameCount,
        out TextureFrameSequenceAsset? sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(frameNameFormat);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);

        var key = TextureFrameSequenceCacheKey(frameNameFormat, frameCount);
        sequence = null;
        // A missed non-blocking poll is retried by the terrain snapshot builder next frame.
        if (!_textureFrameSequenceLock.Wait(0))
            return false;

        try
        {
            if (_textureFrameSequences.TryGetValue(key, out sequence))
                return true;

            if (!_textureFrameSequenceLoads.ContainsKey(key))
            {
                // This method only orchestrates individually scheduled texture loads. Starting it
                // directly avoids consuming a shared thread-pool worker merely to await them.
                _textureFrameSequenceLoads[key] =
                    LoadAndCacheTextureFrameSequenceAsync(key, frameNameFormat, frameCount);
            }

            return false;
        }
        finally
        {
            _textureFrameSequenceLock.Release();
        }
    }

    private async Task<TextureFrameSequenceAsset?> LoadAndCacheTextureFrameSequenceAsync(
        string key,
        string frameNameFormat,
        int frameCount)
    {
        try
        {
            var sequence = await BuildTextureFrameSequenceAsync(frameNameFormat, frameCount).ConfigureAwait(false);
            await _textureFrameSequenceLock.WaitAsync().ConfigureAwait(false);
            try
            {
                _textureFrameSequences[key] = sequence;
            }
            finally
            {
                _textureFrameSequenceLoads.Remove(key);
                _textureFrameSequenceLock.Release();
            }

            return sequence;
        }
        catch
        {
            await _textureFrameSequenceLock.WaitAsync().ConfigureAwait(false);
            try
            {
                _textureFrameSequenceLoads.Remove(key);
                _textureFrameSequences[key] = null;
            }
            finally
            {
                _textureFrameSequenceLock.Release();
            }

            return null;
        }
    }

    private async Task<TextureFrameSequenceAsset> BuildTextureFrameSequenceAsync(
        string frameNameFormat,
        int frameCount)
    {
        TextureAsset? firstFrame = null;
        byte[]? atlas = null;
        var frameByteCount = 0;
        var atlasWidth = 0;
        var atlasColumns = 1;

        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var frameName = string.Format(CultureInfo.InvariantCulture, frameNameFormat, frameIndex);
            var frame = await LoadTerrainTextureAsync(frameName).ConfigureAwait(false);
            if (firstFrame is null)
            {
                firstFrame = frame;
                frameByteCount = checked(frame.Width * frame.Height * 4);
                atlasColumns = TextureFrameAtlasLayout.CalculateColumns(frame.Width, frame.Height, frameCount);
                var atlasRows = TextureFrameAtlasLayout.CalculateRows(frameCount, atlasColumns);
                atlasWidth = checked(frame.Width * atlasColumns);
                atlas = new byte[checked(atlasWidth * frame.Height * atlasRows * 4)];
            }
            else if (frame.Width != firstFrame.Width || frame.Height != firstFrame.Height)
            {
                throw new InvalidDataException(
                    $"Texture frame '{frame.Name}' is {frame.Width}x{frame.Height}; " +
                    $"sequence '{frameNameFormat}' starts at {firstFrame.Width}x{firstFrame.Height}.");
            }

            if (frame.Rgba8.Length != frameByteCount)
                throw new InvalidDataException($"Texture frame '{frame.Name}' has an invalid decoded byte count.");

            var frameColumn = frameIndex % atlasColumns;
            var frameRow = frameIndex / atlasColumns;
            for (var y = 0; y < frame.Height; y++)
            {
                frame.Rgba8.AsSpan(y * frame.Width * 4, frame.Width * 4).CopyTo(
                    atlas!.AsSpan(
                        ((frameRow * frame.Height + y) * atlasWidth + frameColumn * frame.Width) * 4,
                        frame.Width * 4));
            }
        }

        return new TextureFrameSequenceAsset(
            TextureFrameSequenceCacheKey(frameNameFormat, frameCount),
            firstFrame!.Width,
            firstFrame.Height,
            frameCount,
            atlas!);
    }

    private static string TextureFrameSequenceCacheKey(string frameNameFormat, int frameCount) =>
        $"{frameCount}:{frameNameFormat}";

    private async Task<StaticSpriteAsset?> LoadAndCacheStaticSpriteAsync(StaticSpriteAssetKey key)
    {
        try
        {
            var sprite = await BuildStaticSpriteAsync(key);
            if (sprite is not null)
                SpriteTransparentEdgePadding.Apply(
                    sprite.Rgba,
                    sprite.AtlasWidth,
                    sprite.AtlasHeight,
                    sprite.Width,
                    sprite.Height);
            await _staticSpriteLock.WaitAsync();
            try
            {
                _staticSprites[key] = sprite;
                if (_staticSpriteLoads.Remove(key, out var completion))
                    completion.TrySetResult(sprite);
            }
            finally
            {
                _staticSpriteLock.Release();
            }

            return sprite;
        }
        catch
        {
            await _staticSpriteLock.WaitAsync();
            try
            {
                _staticSprites[key] = null;
                if (_staticSpriteLoads.Remove(key, out var completion))
                    completion.TrySetResult(null);
            }
            finally
            {
                _staticSpriteLock.Release();
            }

            return null;
        }
    }

    private async Task<StaticSpriteAsset?> BuildStaticSpriteAsync(StaticSpriteAssetKey key)
    {
        var frames = new StaticSpriteAsset[key.FrameCount];
        for (var frameIndex = 0; frameIndex < frames.Length; frameIndex++)
        {
            var groupId = checked(key.GroupId + (uint)frameIndex);
            var frame = await BuildStaticSpriteFrameAsync(groupId);
            if (frame is null)
                return null;

            frames[frameIndex] = frame;
        }

        if (frames.Length == 1)
            return frames[0];

        var minX = frames.Min(static frame => -frame.AnchorX);
        var minY = frames.Min(static frame => -frame.AnchorY);
        var maxX = frames.Max(static frame => -frame.AnchorX + frame.Width);
        var maxY = frames.Max(static frame => -frame.AnchorY + frame.Height);
        var width = Math.Max(1, maxX - minX);
        var height = Math.Max(1, maxY - minY);
        var atlasColumns = TextureFrameAtlasLayout.CalculateColumns(width, height, frames.Length);
        var atlasRows = TextureFrameAtlasLayout.CalculateRows(frames.Length, atlasColumns);
        var atlasWidth = checked(width * atlasColumns);
        var atlasHeight = checked(height * atlasRows);
        var rgba = new byte[checked(atlasWidth * atlasHeight * 4)];

        for (var frameIndex = 0; frameIndex < frames.Length; frameIndex++)
        {
            var frame = frames[frameIndex];
            var destX = frameIndex % atlasColumns * width - frame.AnchorX - minX;
            var destY = frameIndex / atlasColumns * height - frame.AnchorY - minY;
            for (var y = 0; y < frame.Height; y++)
            {
                Buffer.BlockCopy(
                    frame.Rgba,
                    y * frame.Width * 4,
                    rgba,
                    ((destY + y) * atlasWidth + destX) * 4,
                    frame.Width * 4);
            }
        }

        return new StaticSpriteAsset(
            key.GroupId,
            width,
            height,
            -minX,
            -minY,
            rgba,
            frames.Length,
            key.FrameDuration10Ms * 0.01f,
            frames[0].PlacementX,
            frames[0].PlacementY);
    }

    private async Task<StaticSpriteAsset?> BuildStaticSpriteFrameAsync(uint groupId)
    {
        var group = _mixedPak.GetGroupInfo(groupId);
        if (group is null || group.Pieces.Count == 0)
            return null;
        var pieces = group.Pieces;

        var blits = new List<StaticSpriteBlit>();
        int? minX = null;
        int? minY = null;
        int? maxX = null;
        int? maxY = null;

        foreach (var piece in pieces)
        {
            if (string.IsNullOrWhiteSpace(piece.AtlasName))
                continue;

            TextureAsset atlas;
            try
            {
                atlas = await LoadTextureAsync(piece.AtlasName);
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or NotSupportedException)
            {
                continue;
            }

            var sourceLeft = Math.Clamp((int)MathF.Round(MathF.Min(piece.Uv0, piece.Uv2) * atlas.Width), 0, atlas.Width);
            var sourceTop = Math.Clamp((int)MathF.Round(MathF.Min(piece.Uv1, piece.Uv3) * atlas.Height), 0, atlas.Height);
            var sourceRight = Math.Clamp((int)MathF.Round(MathF.Max(piece.Uv0, piece.Uv2) * atlas.Width), 0, atlas.Width);
            var sourceBottom = Math.Clamp((int)MathF.Round(MathF.Max(piece.Uv1, piece.Uv3) * atlas.Height), 0, atlas.Height);
            if (sourceRight <= sourceLeft || sourceBottom <= sourceTop)
                continue;

            var destLeft = Math.Min(piece.Left, piece.Right);
            var destTop = Math.Min(piece.Top, piece.Bottom);
            var destRight = Math.Max(piece.Left, piece.Right);
            var destBottom = Math.Max(piece.Top, piece.Bottom);
            if (destRight <= destLeft || destBottom <= destTop)
                continue;

            blits.Add(new StaticSpriteBlit(
                atlas,
                sourceLeft,
                sourceTop,
                sourceRight,
                sourceBottom,
                destLeft,
                destTop,
                destRight,
                destBottom));

            minX = minX is null ? destLeft : Math.Min(minX.Value, destLeft);
            minY = minY is null ? destTop : Math.Min(minY.Value, destTop);
            maxX = maxX is null ? destRight : Math.Max(maxX.Value, destRight);
            maxY = maxY is null ? destBottom : Math.Max(maxY.Value, destBottom);
        }

        if (blits.Count == 0 || minX is null || minY is null || maxX is null || maxY is null)
            return null;

        var width = Math.Max(1, maxX.Value - minX.Value);
        var height = Math.Max(1, maxY.Value - minY.Value);
        var rgba = new byte[width * height * 4];

        var compositionStarted = Stopwatch.GetTimestamp();
        foreach (var blit in blits)
        {
            BlitTextureRegion(
                blit.Atlas,
                rgba,
                width,
                height,
                blit.SourceLeft,
                blit.SourceTop,
                blit.SourceRight,
                blit.SourceBottom,
                blit.DestLeft - minX.Value,
                blit.DestTop - minY.Value,
                blit.DestRight - blit.DestLeft,
                blit.DestBottom - blit.DestTop);
        }
        StaticSpriteCompositionStatistics.Record(compositionStarted, blits.Count);

        return new StaticSpriteAsset(
            groupId,
            width,
            height,
            -minX.Value,
            -minY.Value,
            rgba,
            placementX: group.PlacementX,
            placementY: group.PlacementY);
    }

    private static void BlitTextureRegion(
        TextureAsset source,
        byte[] dest,
        int destWidth,
        int destHeight,
        int sourceLeft,
        int sourceTop,
        int sourceRight,
        int sourceBottom,
        int destX,
        int destY,
        int width,
        int height)
    {
        for (var y = 0; y < height; y++)
        {
            var dy = destY + y;
            if (dy < 0 || dy >= destHeight)
                continue;

            var sy = sourceTop + y * (sourceBottom - sourceTop) / height;
            for (var x = 0; x < width; x++)
            {
                var dx = destX + x;
                if (dx < 0 || dx >= destWidth)
                    continue;

                var sx = sourceLeft + x * (sourceRight - sourceLeft) / width;
                var si = (sy * source.Width + sx) * 4;
                var alpha = source.Rgba8[si + 3];
                if (alpha == 0)
                    continue;

                var di = (dy * destWidth + dx) * 4;
                if (alpha == 255 || dest[di + 3] == 0)
                {
                    dest[di + 0] = source.Rgba8[si + 0];
                    dest[di + 1] = source.Rgba8[si + 1];
                    dest[di + 2] = source.Rgba8[si + 2];
                    dest[di + 3] = alpha;
                    continue;
                }

                var destAlpha = dest[di + 3];
                var inverse = 255 - alpha;
                var outAlpha = alpha + destAlpha * inverse / 255;
                if (outAlpha == 0)
                    continue;

                var destFactor = destAlpha * inverse / 255;
                dest[di + 0] = (byte)((source.Rgba8[si + 0] * alpha + dest[di + 0] * destFactor) / outAlpha);
                dest[di + 1] = (byte)((source.Rgba8[si + 1] * alpha + dest[di + 1] * destFactor) / outAlpha);
                dest[di + 2] = (byte)((source.Rgba8[si + 2] * alpha + dest[di + 2] * destFactor) / outAlpha);
                dest[di + 3] = (byte)outAlpha;
            }
        }
    }

    internal async Task<WorldModelAsset> LoadEquipmentPreviewAsync(SacredEquipment equipment)
    {
        var model = await LoadGrnModelAsync(equipment.Item.ModelName).ConfigureAwait(false);
        return new(equipment.Item, model, CreateModelTextureAliases(model, equipment.Item), null, null);
    }

    internal bool TryGetEquipmentDefinition(uint modelId, out SacredEquipment equipment)
    {
        equipment = default;
        return modelId <= ushort.MaxValue && _equipmentByModelId.TryGetValue((ushort)modelId, out equipment);
    }

    public Task<GrnAsset> LoadGrnModelAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        return LoadGrnModelAsync(
            relativePath,
            GrnMeshExtractionMode.PrimarySlice,
            AssetLoadPriority.Critical,
            cancellationToken);
    }


    private async Task<GrnAsset> LoadGrnModelAsync(
        string relativePath,
        GrnMeshExtractionMode meshExtractionMode,
        AssetLoadPriority priority,
        CancellationToken cancellationToken = default)
    {
        var key = Path.GetFileName(relativePath);
        var cacheKey = ModelCacheKey(key, meshExtractionMode);

        Task<GrnAsset> loadTask;
        await _modelLock.WaitAsync(cancellationToken);
        try
        {
            if (_grnModels.TryGetValue(cacheKey, out var cached))
                return cached;

            if (_grnModelLoads.TryGetValue(cacheKey, out var existingLoadTask))
            {
                loadTask = existingLoadTask;
            }
            else
            {
                loadTask = _assetLoads.Schedule(
                    priority,
                    () => LoadAndCacheGrnModelAsync(key, cacheKey, meshExtractionMode));
                _grnModelLoads[cacheKey] = loadTask;
            }
        }
        finally
        {
            _modelLock.Release();
        }

        return await (cancellationToken.CanBeCanceled ? loadTask.WaitAsync(cancellationToken) : loadTask);
    }

    private async Task<GrnAsset> LoadAndCacheGrnModelAsync(
        string key,
        string cacheKey,
        GrnMeshExtractionMode meshExtractionMode)
    {
        GrnAsset asset;
        try
        {
            asset = await _modelsPak.LoadModelAsync(key, meshExtractionMode);
        }
        catch
        {
            await _modelLock.WaitAsync();
            try
            {
                _grnModelLoads.Remove(cacheKey);
            }
            finally
            {
                _modelLock.Release();
            }

            throw;
        }

        await _modelLock.WaitAsync();
        try
        {
            if (_grnModels.TryGetValue(cacheKey, out var cached))
                return cached;

            _grnModels.Add(cacheKey, asset);
            return asset;
        }
        finally
        {
            _grnModelLoads.Remove(cacheKey);
            _modelLock.Release();
        }
    }

    private async Task<GrnAsset> LoadPlayerAttachmentModelAsync(
        string relativePath,
        CancellationToken cancellationToken)
    {
        var key = Path.GetFileName(relativePath);
        var cacheKey = ModelCacheKey(key, GrnMeshExtractionMode.PrimarySlice);

        await _modelLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_grnModels.TryGetValue(cacheKey, out var cached))
                return cached;
        }
        finally
        {
            _modelLock.Release();
        }

        var asset = await _modelsPak
            .LoadModelAsync(key, GrnMeshExtractionMode.PrimarySlice, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        await _modelLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_grnModels.TryGetValue(cacheKey, out var cached))
                return cached;

            _grnModels.Add(cacheKey, asset);
            return asset;
        }
        finally
        {
            _modelLock.Release();
        }
    }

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
        var attachmentItems = ResolvePlayerCharacterItems(loadout.Actor);
        var modelName = item.ModelName;

        var model = await _modelsPak.LoadCharacterBaseModelAsync(
                modelName,
                CreateModelAttachmentReferences(attachmentItems),
                cancellationToken)
            .ConfigureAwait(false);

        var attachmentModels = await Task.WhenAll(attachmentItems.Select(attachmentItem =>
            LoadPlayerAttachmentModelAsync(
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
            CharacterWeaponStyleResolver.Resolve(loadout.Actor));
    }

    public async Task<PlayerCharacterAnimations?> LoadPlayerCharacterAnimationsAsync(
        PlayerCharacterAsset player,
        CancellationToken cancellationToken = default)
    {
        var modelName = player.ModelName;
        var cacheKey = $"{modelName}:{player.WeaponStyle}";
        await _playerAnimationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_playerCharacterAnimations.TryGetValue(cacheKey, out var cached))
                return cached;
        }
        finally
        {
            _playerAnimationLock.Release();
        }

        var animation = await LoadPlayerCharacterAnimationsCoreAsync(
            modelName,
            player.WeaponStyle,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        await _playerAnimationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_playerCharacterAnimations.TryGetValue(cacheKey, out var cached))
                return cached;

            _playerCharacterAnimations.Add(cacheKey, animation);
        }
        finally
        {
            _playerAnimationLock.Release();
        }

        return animation;
    }

    private async Task<PlayerCharacterAnimations?> LoadPlayerCharacterAnimationsCoreAsync(
        string modelName,
        CharacterMotionWeaponStyle weaponStyle,
        CancellationToken cancellationToken)
    {
        var idleTask = _modelsPak.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Idle, weaponStyle, cancellationToken);
        var walkTask = _modelsPak.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Walk, weaponStyle, cancellationToken);
        var runTask = _modelsPak.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Run, weaponStyle, cancellationToken);
        var defendTask = _modelsPak.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Defend, weaponStyle, cancellationToken);
        var attackTask = _modelsPak.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Attack, weaponStyle, cancellationToken);
        var fightingIdleTask = _modelsPak.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.FightingIdle, weaponStyle, cancellationToken);
        await Task.WhenAll(idleTask, walkTask, runTask, defendTask, attackTask, fightingIdleTask).ConfigureAwait(false);

        var idle = await idleTask.ConfigureAwait(false) ??
            await _modelsPak.LoadDefaultCharacterAnimationAsync(modelName, cancellationToken).ConfigureAwait(false);
        if (idle is null)
            return null;

        return new PlayerCharacterAnimations(
            idle,
            await walkTask.ConfigureAwait(false) ?? idle,
            await runTask.ConfigureAwait(false) ?? await walkTask.ConfigureAwait(false) ?? idle,
            await defendTask.ConfigureAwait(false) ?? idle,
            await attackTask.ConfigureAwait(false) ?? idle)
        { FightingIdle = await fightingIdleTask.ConfigureAwait(false) };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _worldSpriteLoadQueue.Dispose();
        _assetLoads.Dispose();

        _textureLock.Wait();
        _textures.Clear();
        _textureLoads.Clear();
        _textureLru.Clear();

        _modelTextureLock.Wait();
        _modelTextures.Clear();
        _modelTextureLoads.Clear();
        _modelTextureLru.Clear();

        _staticSpriteLock.Wait();
        _staticSprites.Clear();
        _staticSpriteLoads.Clear();
        _miniObjectSprites.Clear();
        _worldParticleSprites.Clear();
        _staticShadowAtlas.Clear();

        _textureFrameSequenceLock.Wait();
        _textureFrameSequences.Clear();
        _textureFrameSequenceLoads.Clear();

        _playerAnimationLock.Wait();
        _playerCharacterAnimations.Clear();

        _modelLock.Wait();
        _grnModels.Clear();
        _grnModelLoads.Clear();
        if (!LeaveTextureArchiveOpen)
            _texturePak.Dispose();
        _modelsPak.Dispose();
    }

    private sealed record TextureCacheEntry(TextureAsset Asset, LinkedListNode<string> Node);

    private static string ModelCacheKey(string modelName, GrnMeshExtractionMode meshExtractionMode) =>
        $"{meshExtractionMode}:{modelName}";

    private static TestCharacterDefinition GetPlayerCharacterDefinition(uint entryId)
    {
        var definitionIndex = checked((int)entryId - 1);
        if ((uint)definitionIndex >= (uint)TestCharacters.All.Count)
            throw new FileNotFoundException($"Player character slot {entryId} was not configured.");

        return TestCharacters.All[definitionIndex];
    }

    private ItemsPakEntry ResolvePlayerCharacterItem(uint itemId)
    {
        if (itemId > ushort.MaxValue || !_itemsByModelId.TryGetValue((ushort)itemId, out var item))
            throw new FileNotFoundException($"Player character row {itemId} was not found in Items.pak.");

        if (string.IsNullOrWhiteSpace(item.ModelName))
            throw new FileNotFoundException($"Player character row {itemId} does not reference a model in Items.pak.");

        return item;
    }

    private PlayerCharacterAttachmentItem[] ResolvePlayerCharacterItems(SacredGameActor actor)
    {
        var occurrences = new Dictionary<EquipmentSlotType, int>();
        var attachments = new List<PlayerCharacterAttachmentItem>();
        foreach (var slot in actor.EquipmentSlots)
        {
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
            return new ModelAttachmentReference(attachment.Item.ModelName, placement.TargetBone, placement.SourceBone);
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
                _texturePak,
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
            !_texturePak.TryGetTextureName(item.ModelDesc.EffectTextureId, out var effectTextureName))
        {
            return false;
        }

        foreach (var surface in model.Mesh.Surfaces)
        {
            if (!string.IsNullOrWhiteSpace(surface.TextureName) &&
                _texturePak.TryResolveTextureName(surface.TextureName, out var resolvedName) &&
                string.Equals(resolvedName, effectTextureName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record StaticSpriteBlit(
        TextureAsset Atlas,
        int SourceLeft,
        int SourceTop,
        int SourceRight,
        int SourceBottom,
        int DestLeft,
        int DestTop,
        int DestRight,
        int DestBottom);

    public bool TryGetEquipmentResource(uint itemId, out SacredEquipment equipment) => TryResolveEquipment(itemId, out equipment);

    private bool TryResolveEquipment(uint itemId, out SacredEquipment equipment)
    {
        equipment = default;
        if (_itemsByItemId.TryGetValue(itemId, out var items))
        {
            foreach (var item in items)
            {
                if (_equipmentByModelId.TryGetValue(item.ItemIndex, out equipment))
                    return true;
            }
        }

        return itemId <= ushort.MaxValue &&
               _equipmentByModelId.TryGetValue((ushort)itemId, out equipment);
    }

    private IReadOnlyList<SacredEquipment>[] ResolveItemSetEquipment(IReadOnlyList<SacredSetEntry> sets)
    {
        var result = new IReadOnlyList<SacredEquipment>[sets.Count];
        for (var setIndex = 0; setIndex < sets.Count; setIndex++)
        {
            var equipment = new List<SacredEquipment>(sets[setIndex].ItemIds.Count);
            foreach (var itemId in sets[setIndex].ItemIds)
            {
                if (TryResolveEquipment(itemId, out var entry))
                    equipment.Add(entry);
            }

            result[setIndex] = equipment;
        }

        return result;
    }

    private readonly record struct PlayerCharacterAttachmentItem(
        EquipmentSlotType SlotType,
        SacredEquipment Equipment)
    {
        public SacredItemInstance? Instance { get; init; }
        public int SlotOccurrence { get; init; }
        public ItemsPakEntry Item => Equipment.Item;
    }

    private readonly record struct StaticSpriteAssetKey(
        uint GroupId,
        int FrameCount,
        byte FrameDuration10Ms);
}
