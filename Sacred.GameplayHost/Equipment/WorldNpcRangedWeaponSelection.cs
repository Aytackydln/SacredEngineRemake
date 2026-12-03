using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Sacred.Assets.Equipment;
using Sacred.Core.Pak.Items;
using Sacred.Core.Pak.Weapon;
using Sacred.Core.Runtime;

namespace Sacred.GameplayHost.Equipment;

/// <summary>Gold CreateNPC's two motion checks, using the actual local hero for temporary fit probes.</summary>
internal sealed class WorldNpcRangedWeaponSelection(SacredEquipmentGenerationData data, WorldEquipmentInitialFactory factory,
    SacredRandomSequence random)
{
    private readonly WorldEquipmentSelection _selection = new(data);
    private readonly WorldEquipmentFit _fit = new(data);

    public ItemsPakEntry? Resolve(ItemsPakEntry authored, ushort level, Func<int, bool> hasMotion,
        uint heroResource, SacredActorValuesLayout hero, double clock)
    {
        var usage = data.Templates.Equipment[authored.ItemIndex].UsageIdentifier;
        uint? resource = authored.ItemIndex;
        if (usage is 12 or 14 && !hasMotion(0x8b))
            resource = Choose(7);
        if (resource is { } current && data.Templates.Equipment[current].UsageIdentifier is 7 or 12 or 13 or 14 && !hasMotion(0x72))
            resource = Choose(1);
        return resource is { } resolved ? data.Templates.GetItem(resolved) : null;

        uint? Choose(byte requestedUsage)
        {
            var result = _selection.SelectLive(SacredItemCategory.Weapon, new(level, requestedUsage, ExcludeSets: true), random,
                localHeroPresent: true, new(
                    type => factory.CreateSelectionProbe(data.Templates.GetItem(type), _selection.Shared.Copy(type), clock),
                    Fits, factory.RetireSelectionProbe));
            if (!result.Completed) throw new InvalidOperationException($"NPC weapon selection stopped during {result.Pending}.");
            return result.Resource is 0 ? null : result.Resource;
        }

        bool? Fits(uint reference)
        {
            var item = factory.Items[reference];
            var values = MemoryMarshal.Read<SacredEquipmentInstanceLayout>(item.Values);
            var context = new WorldEquipmentFitContext(heroResource, true,
                new(hero.Strength, hero.Endurance, hero.Dexterity, hero.Charisma, hero.Level));
            var result = _fit.Evaluate(item.Physical.Base.ObjectType, values.Flags, values, context, SkillRank);
            BinaryPrimitives.WriteUInt32LittleEndian(item.Values.AsSpan(4), result.Flags);
            return result.Allowed;
        }

        byte SkillRank(byte skill)
        {
            for (var index = 0; index < 8; index++)
                if (hero.SkillIds[index] == skill) return (byte)Math.Min(255, hero.SkillLevels[index] + hero.SkillBonuses[index]);
            return 0;
        }
    }

    public byte[] CopySharedValues(uint resource) => _selection.Shared.Copy(resource);
}
