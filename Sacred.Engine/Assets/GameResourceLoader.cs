using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sacred.Assets;
using Sacred.Assets.Executable;
using Sacred.Assets.GameBin.Balance;
using Sacred.Assets.GameBin.Sets;
using Sacred.Assets.GameBin.WeaponModifiers;
using Sacred.Assets.Paks.Creature;
using Sacred.Assets.Paks.Items;
using Sacred.Assets.Paks.Mixed;
using Sacred.Assets.Paks.Models;
using Sacred.Assets.Paks.Texture;
using Sacred.Assets.Paks.Tiles;
using Sacred.Assets.Paks.Weapon;
using Sacred.Core;
using Sacred.Core.GameBin.Sets;
using Sacred.Core.GameRes;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Weapon;
using Sacred.GameplayHost;
using Sacred.GameplayHost.Scripting;
using Sacred.Granny.Abstractions;
using Sacred.Granny.Loading;
using Sacred.Inventory.Stats;
using Sacred.World;

namespace Sacred.Engine.Assets;

/// <summary>
/// Opens the original game resources in explicit loading-screen stages. Until ownership is
/// transferred to the runtime, this object also guarantees cleanup after a failed load.
/// </summary>
internal sealed class GameResourceLoader : IDisposable
{
    private readonly SacredGameDirectories _directories;
    private readonly string _gameDirectory;
    private readonly string _pakDirectory;
    private readonly GrnBackendKind _grannyBackend;

    private TexturePakArchive? _texturePak;
    private ItemsPakEntry[]? _items;
    private FrozenDictionary<ushort, ItemsPakEntry>? _itemsByModelId;
    private ModelsPakArchive? _modelsPak;
    private MixedPakArchive? _mixedPak;
    private TilesPakArchive? _tilesPak;
    private SacredEquipment[]? _equipment;
    private CreaturePakArchive? _creatures;
    private IReadOnlyList<SacredSetEntry>? _itemSets;
    private GameResStore? _resources;
    private SacredWorldArchive? _worldArchive;
    private bool _ownershipTransferred;
    private bool _disposed;

    public GameResourceLoader(
        SacredGameDirectories directories,
        GrnBackendKind grannyBackend = GrnBackendKind.ManagedParser)
    {
        _directories = directories ?? throw new ArgumentNullException(nameof(directories));
        _grannyBackend = grannyBackend;
        _pakDirectory = Path.GetDirectoryName(directories.TexturesPakPath)
            ?? throw new InvalidDataException("Cannot infer the PAK directory from Texture.pak.");
        _gameDirectory = Directory.GetParent(_pakDirectory)?.FullName
            ?? throw new InvalidDataException("Cannot infer the game directory from Texture.pak.");
    }

    public string PakDirectory => _pakDirectory;
    public string? CampaignScriptsDirectory { get; init; }

    public IReadOnlyList<ResourceLoadStep> CreateInitialLoadSteps() =>
    [
        new("Texture.pak", LoadTexturePak),
        new("Items.pak", LoadItemsPak),
        new("Models.pak + Models.tmp", LoadModelsPak),
        new("Mixed.pak", LoadMixedPak)
    ];

    public IReadOnlyList<ResourceLoadStep> CreateGameLoadSteps() =>
    [
        new("Tiles.pak", LoadTilesPak),
        new("Weapons.pak", LoadWeaponsPak),
        new("Creature.pak", LoadCreaturePak),
        new("sets.bin", LoadItemSets),
        new("global.res", LoadResources),
        new("world files", LoadWorldArchive)
    ];

    public LoadedGameResources TransferToRuntime()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_ownershipTransferred)
            throw new InvalidOperationException("Game resources were already transferred to the runtime.");

        var texturePak = Require(_texturePak, "Texture.pak");
        var items = Require(_items, "Items.pak");
        var modelsPak = Require(_modelsPak, "Models.pak");
        var mixedPak = Require(_mixedPak, "Mixed.pak");
        var tilesPak = Require(_tilesPak, "Tiles.pak");
        var equipment = Require(_equipment, "Weapons.pak");
        var itemSets = Require(_itemSets, "sets.bin");
        var resources = Require(_resources, "global.res");
        var worldArchive = Require(_worldArchive, "world sectors");

        AssetManager? assets = null;
        SacredWorldArchive? world = null;
        try
        {
            assets = new AssetManager(texturePak, tilesPak, items, equipment, itemSets, mixedPak, modelsPak, resources)
            {
                CreatureTemplates = _creatures,
                OfflineCombatResults = new(LoadOfflineCombatResults),
                OfflineEquipmentRecords = new(() => SacredObjectTemplateArchive.Load(_gameDirectory)),
                OrdinaryAttackBalance = new(File.ReadAllBytes(Path.Combine(_gameDirectory, "bin", "Balance.bin"))),
                MovementCalculator = LoadMovementCalculator(equipment),
                CastingCalculator = new SacredCastingCalculator(CastingBalanceBinReader.Load(Path.Combine(_gameDirectory, "bin", "Balance.bin"))),
                AttackSpeedCalculator = new SacredAttackSpeedCalculator(CastingBalanceBinReader.Load(Path.Combine(_gameDirectory, "bin", "Balance.bin"))),
                MeleeReach = SacredMeleeReachDefinitions.Load(_gameDirectory),
                CreatureSelection = SacredCreatureSelectionDefinitions.Load(_gameDirectory),
                NpcConversations = LoadNpcConversations(),
                AuthoredNpcEquipmentSlots = new Lazy<SacredEquipmentSlotDefinitions?>(LoadAuthoredNpcEquipmentSlots),
                CreatureMarkerBalance = CreatureMarkerBalanceBinReader.Load(Path.Combine(_gameDirectory, "bin", "Balance.bin")),
                CreatureBalance = CreatureBalanceBinReader.Load(Path.Combine(_gameDirectory, "bin", "Balance.bin"))
            };
            world = worldArchive;
            _ownershipTransferred = true;
            ReleaseTransferredReferences();
            return new LoadedGameResources(assets, world)
            {
                NightDarkness = OriginalLightingSettings.ReadNightDarkness(_gameDirectory)
            };
        }
        catch
        {
            assets?.Dispose();
            world?.Dispose();
            throw;
        }
    }

    private SacredEquipmentSlotDefinitions? LoadAuthoredNpcEquipmentSlots()
    {
        try { return SacredEquipmentSlotDefinitions.Load(_gameDirectory); }
        catch (InvalidDataException error)
        {
            EngineLog.WriteLine($"Authored NPC equipment slots unavailable: {error.Message}");
            return null;
        }
    }

    private SacredNpcConversationDefinitions? LoadNpcConversations()
    {
        try { return SacredNpcConversationDefinitions.Load(_gameDirectory); }
        catch (InvalidDataException error)
        {
            EngineLog.WriteLine($"NPC conversation definitions unavailable: {error.Message} Receives remain queued.");
            return null;
        }
    }

    private WorldCreatureScalarResultAssets? LoadOfflineCombatResults()
    {
        try { return WorldCreatureScalarResultAssets.Load(_gameDirectory); }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            EngineLog.WriteLine($"Offline combat definitions unavailable: {error.Message}");
            return null;
        }
    }

    private void LoadTexturePak() => _texturePak = TexturePakArchive.LoadFromDirectory(_pakDirectory);

    private SacredMovementCalculator LoadMovementCalculator(SacredEquipment[] equipment)
    {
        var bin = Path.Combine(_gameDirectory, "bin");
        var balance = BalanceBinArchive.Load(Path.Combine(bin, "Balance.bin"));
        var modifiers = WeaponModifiersBinArchive.Load(Path.Combine(bin, "wpmod.bin"));
        EngineLog.WriteLine($"Movement definitions loaded: {balance.Profiles.Count} Balance.bin profiles, scale {balance.MovementScale}; {modifiers.Count} wpmod.bin records.");
        return new(balance, modifiers, equipment.ToDictionary(item => item.IdemId));
    }

    private void LoadCreaturePak()
    {
        var path = Path.Combine(_pakDirectory, "Creature.pak");
        _creatures = File.Exists(path) ? CreaturePakArchive.Load(path) : null;
        Console.WriteLine($"[Assets] Creature.pak loaded: {_creatures?.Entries.Count ?? 0} templates.");
    }

    private void LoadItemsPak()
    {
        _items = ItemsPakArchive.Load(_directories.ItemsPakPath).ToArray();
        _itemsByModelId = _items.ToFrozenDictionary(static item => item.ItemIndex);
    }

    private void LoadModelsPak()
    {
        var assetLoader = GrnAssetLoaderFactory.Create(_grannyBackend, _gameDirectory);
        try
        {
            _modelsPak = ModelsPakArchive.Load(
                Path.Combine(_pakDirectory, "models.pak"),
                Path.Combine(_pakDirectory, "Models.tmp"),
                assetLoader);
        }
        catch
        {
            assetLoader.Dispose();
            throw;
        }
    }

    private void LoadMixedPak() => _mixedPak = MixedPakArchive.Load(Path.Combine(_pakDirectory, "mixed.pak"));

    private void LoadTilesPak() => _tilesPak = TilesPakArchive.Load(Path.Combine(_pakDirectory, "tiles.pak"));

    private void LoadWeaponsPak()
    {
        var itemsByModelId = Require(_itemsByModelId, "Items.pak");
        _equipment = WeaponPakParser.Parse(_directories.WeaponsPakPath, itemsByModelId).ToArray();
        _itemsByModelId = null;
    }

    private void LoadItemSets()
    {
        var path = _directories.ItemSetsPath ?? Path.Combine(_gameDirectory, "bin", "sets.bin");
        _itemSets = SetsBinArchive.Load(path);
        EngineLog.WriteLine($"Item sets loaded: {_itemSets.Count} records from {path}.");
    }

    private void LoadWorldArchive() => _worldArchive = SacredGameplayWorldFactory.Load(_gameDirectory,
        CampaignScriptsDirectory ?? _directories.CampaignScriptsDirectory,
        _directories.StairsMapPath, _directories.DefPosPath);

    private void LoadResources()
    {
        _resources = new GameResStore(SacredResUnpack.UnpackAsDictionary(_directories.GlobalResourcesPath));
        EngineLog.WriteLine($"Localized resources loaded: {_resources.Strings.Count} strings from {_directories.GlobalResourcesPath}.");
    }

    private static T Require<T>(T? value, string resourceName) where T : class =>
        value ?? throw new InvalidOperationException($"{resourceName} has not been loaded.");

    private void ReleaseTransferredReferences()
    {
        _texturePak = null;
        _items = null;
        _itemsByModelId = null;
        _modelsPak = null;
        _mixedPak = null;
        _tilesPak = null;
        _equipment = null;
        _creatures = null;
        _itemSets = null;
        _resources = null;
        _worldArchive = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_ownershipTransferred)
            return;

        _worldArchive?.Dispose();
        _modelsPak?.Dispose();
        _texturePak?.Dispose();
    }
}

internal sealed record ResourceLoadStep(string DisplayName, Action Load);

internal sealed record LoadedGameResources(AssetManager Assets, SacredWorldArchive WorldArchive)
{
    public float NightDarkness { get; init; } = 0.5f;
}
