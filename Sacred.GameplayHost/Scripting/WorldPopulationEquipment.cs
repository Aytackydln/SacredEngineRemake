using Sacred.Assets.Equipment;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Weapon;
using Sacred.Core.Runtime;
using Sacred.GameplayHost.Equipment;
using Sacred.GameplayHost.Runtime;
using Sacred.Network.Gameplay;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Equipment selected by the sector's ordered MakeGroup rules and weapon pools.</summary>
internal sealed class WorldPopulationEquipment(WorldScriptCreatureAssets assets, WorldEquipmentInitialFactory factory,
    WorldScriptCreatureRuntime runtime, SacredRandomSequence random)
{
    private readonly SacredEquipmentGenerationData _data = assets.Equipment ??
        throw new InvalidOperationException("Weighted population requires original equipment data.");
    private readonly WorldEquipmentSelection _selection = new(assets.Equipment!);

    public WorldCreatureInitialActor Apply(WorldScriptExecutionContext context, WorldCreatureInitialActor actor,
        ItemsPakEntry creature, ushort level)
    {
        var type = creature.ItemIndex;
        var rules = context.SpawnEquipment.Where(rule => rule.Contains(type)).ToArray();
        var first = rules.FirstOrDefault();
        var kind = first is null ? GeneralWeaponKind() : (byte)0;
        var weapon = first is null ? kind == 0 ? 0u : Select(SacredItemCategory.Weapon, kind == 8 ? (byte)1 : kind) : Roll(0);
        var offhand = first is null
            ? kind == 8 ? weapon : kind == 1 && weapon != 0 && random.Next() % 4 == 1 ? Select(SacredItemCategory.Shield, 0) : 0
            : Roll(1);
        if (weapon != 0 && Usage(weapon) is 12 or 14 && !Motion(0x8B))
            weapon = Select(SacredItemCategory.Weapon, Motion(0x72) ? (byte)7 : (byte)1);
        if (weapon != 0) (weapon, offhand) = WorldPopulationEquipmentRules.ApplyTypeWeapons(type, weapon, offhand, random);
        var usage = weapon == 0 ? (byte)0 : Usage(weapon);
        if (weapon == 0 || usage is 2 or 3 or 4 or 7 or 12) offhand = 0;
        var armor = first is null ? WorldPopulationEquipmentRules.GeneralArmor(type, random) : Roll(2);
        if (armor != 0)
        {
            var source = type switch { >= 304 and <= 306 => 314u, 307 or 308 => 313u, _ => type };
            var variant = SacredEquipmentVariantLookup.ResolveCanonicalSource(armor, source, 0, _data.Classes,
                _data.Variants, _data.ParentResource, item => _data.Templates.Items.TryGetValue(item, out var value) ? value.ModelDesc : null);
            armor = variant.Supported ? variant.ReplacementType == 0 ? armor : variant.ReplacementType : 0;
        }
        foreach (var resource in new[] { weapon, offhand, armor })
        {
            if (resource == 0 || !_data.Templates.Equipment.ContainsKey(resource)) continue;
            var descriptor = _data.Templates.GetItem(resource);
            if (!WorldEquipmentInitialFactory.Supports(descriptor.ModelDesc.Category)) continue;
            var slots = assets.EquipmentSlots ?? throw new InvalidOperationException("Population equipment requires original slots.");
            var slot = WorldCreatureEquipmentSelection.FindInstallationSlot(descriptor.ModelDesc.Category, Usage(resource),
                slots.ForcesLeftHand(resource), 1, actor.Base.ObjectReference, actor.EquipmentReferences);
            if (slot == SacredCreatureEquipmentSlot.Unavailable) continue;
            var item = factory.Create(descriptor, _data.Templates.GetInstance(resource), runtime.Clock() / 1000d, true);
            if (_data.Modifiers.Find(resource) is not null)
                WorldScriptEquipmentGeneration.Apply(item, level, runtime.Difficulty, _data, random, assets.Results.StartupPrecision);
            else item.OriginalScriptValuesPrepared = true;
            actor = WorldCreatureInitialEquipmentInstallation.Apply(actor, item, resource, _data, slots, factory.Items, true);
        }
        var spell = default(SacredCreatureScriptSpellState);
        foreach (var rule in rules)
        {
            if (rule.ScriptResourceId is not (0 or uint.MaxValue))
                actor = actor with { Base = actor.Base with { Word3C = rule.ScriptResourceId } };
            if (rule.SpellCount > 0) spell = spell.Apply(rule.GetSpell(random.Next() % rule.SpellCount));
        }
        return actor with { SpellSelector = spell.Selector, SpellParameter = spell.Parameter };

        uint Roll(int index)
        {
            var (pool, chance) = first!.GetPool(index);
            var passed = random.Next() % 100 < chance;
            var entries = context.EquipmentPools.Get(pool);
            if (entries.Count == 0) return 0;
            var item = entries[random.Next() % entries.Count];
            return passed ? item : 0;
        }

        bool Motion(int motion) => assets.Motions?.HasMotion(creature.ModelName, motion) == true;
        byte Usage(uint resource) => _data.Templates.Equipment[resource].UsageIdentifier;
        uint Select(SacredItemCategory category, byte usage) =>
            _selection.Select(category, new(level, usage, ExcludeSets: true), random) ?? 0;

        byte GeneralWeaponKind()
        {
            if (Motion(0x8B) && random.Next() % 7 == 2) return 12;
            if (Motion(0x72) && (_data.ResourceName(type)?.Contains("ELVE", StringComparison.Ordinal) == true &&
                (random.Next() & 1) != 0 || random.Next() % 7 == 2)) return 7;
            if (Motion(0x54) && random.Next() % 5 == 2) return 1;
            if (Motion(0x59))
            {
                if (random.Next() % 5 == 2) return 2;
                if (random.Next() % 3 == 2 && Motion(0x54)) return 1;
            }
            if (Motion(0x77) && (random.Next() & 1) != 0) return 8;
            if (Motion(0x5E) && (random.Next() & 1) != 0) return 3;
            if (Motion(0x68) && (random.Next() & 1) != 0 || Motion(0x6D) && (random.Next() & 1) != 0) return 5;
            return 0;
        }
    }
}
