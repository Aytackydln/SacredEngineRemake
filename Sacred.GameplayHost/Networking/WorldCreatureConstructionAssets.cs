using Sacred.Assets.Executable;
using Sacred.Assets.Paks.Creature;
using Sacred.Assets.Paks.Items;
using Sacred.Assets.Paks.Weapon;
using Sacred.Core.Pak.Items;
using Sacred.GameplayHost.Scripting;

namespace Sacred.GameplayHost.Networking;

/// <summary>Original inputs shared by new creature factories. No generated item values are cached here.</summary>
public sealed class WorldCreatureConstructionAssets
{
    private WorldCreatureConstructionAssets(string installation)
    {
        Installation = installation;
        Items = ItemsPakArchive.Load(Path.Combine(installation, "pak/Items.pak")).ToDictionary(row => (uint)row.ItemIndex);
        ObjectTemplates = new(() => SacredObjectTemplateArchive.FromPayload(Items,
            File.ReadAllBytes(Path.Combine(installation, "pak/Weapon.pak"))));
        EnteredEffects = new(() => [WorldEnteredSmokeEffect.Load(installation), WorldEnteredSmokeEffect.LoadSmallFire(installation)]);
        Creatures = CreaturePakArchive.Load(Path.Combine(installation, "pak/Creature.pak"));
        Constructors = SacredCreatureConstructionDefinitions.Load(installation);
        Ambient = SacredAmbientPopulationDefinitions.Load(installation);
        Console.WriteLine($"Creature construction assets loaded: {Items.Count} item definitions, {Creatures.Entries.Count} creature templates.");
    }
    public IReadOnlyDictionary<uint, ItemsPakEntry> Items { get; }
    internal string Installation { get; }
    internal Lazy<SacredObjectTemplateArchive> ObjectTemplates { get; }
    internal Lazy<WorldEnteredSmokeEffect?[]> EnteredEffects { get; }
    public CreaturePakArchive Creatures { get; }
    public SacredCreatureConstructionDefinitions Constructors { get; }
    public SacredAmbientPopulationDefinitions Ambient { get; }
    public static WorldCreatureConstructionAssets Load(string installation) => new(installation);
}
