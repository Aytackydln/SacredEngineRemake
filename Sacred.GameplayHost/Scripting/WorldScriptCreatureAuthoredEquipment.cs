using System.Buffers.Binary;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Pak.Items;
using Sacred.Core.Runtime;
using Sacred.GameplayHost.Equipment;

namespace Sacred.GameplayHost.Scripting;

/// <summary>Validates and installs the authored equipment for CreateNPC using the
/// script world's shared factories and RNG. Ranged replacements retain their shared values.</summary>
internal sealed class WorldScriptCreatureAuthoredEquipment(
    WorldScriptCreatureAssets assets,
    WorldScriptCreatureRuntime runtime,
    WorldCreatureInitialFactory creatureFactory,
    WorldEquipmentInitialFactory equipmentFactory,
    SacredRandomSequence random,
    Action<string> log)
{
    private WorldNpcRangedWeaponSelection? _rangedWeapons;

    public WorldCreatureInitialActor Install(WorldScriptCreaturePreparation pending, WorldCreatureInitialActor actor,
        bool multiplayer, bool initializing)
    {
        var blueprint = pending.Blueprint;
        foreach (var authoredEquipment in blueprint.Equipment)
        {
            RequireSupported(blueprint, authoredEquipment, initializing);
            var descriptor = authoredEquipment;
            var clockForItem = runtime.Clock() / 1000d;
            byte[] initialValues;
            if (initializing && RequiresRangedFallback(blueprint, authoredEquipment))
            {
                var fit = runtime.ActiveHeroEquipmentFit!()!.Value;
                _rangedWeapons ??= new(assets.Equipment!, equipmentFactory, random);
                var replacement = _rangedWeapons.Resolve(authoredEquipment,
                    BinaryPrimitives.ReadUInt16LittleEndian(actor.Component.Values.AsSpan(78)),
                    motion => assets.Motions!.HasMotion(blueprint.Visuals.ModelName, motion), fit.Resource, fit.Values, clockForItem);
                log($"NPC weapon fallback: actor {actor.Base.ObjectReference}, authored {authoredEquipment.ItemIndex}, selected {replacement?.ItemIndex ?? 0}.");
                if (replacement is null) continue;
                descriptor = replacement.Value;
                initialValues = _rangedWeapons.CopySharedValues(descriptor.ItemIndex);
            }
            else
            {
                initialValues = descriptor.ModelDesc.Category == SacredItemCategory.Weapon && _rangedWeapons is not null
                    ? _rangedWeapons.CopySharedValues(descriptor.ItemIndex)
                    : assets.Objects.GetInstance(descriptor.ItemIndex);
            }

            // For assigned NPCs both supported categories have an eligible hand
            // slot (0x54B0E0/0x54ACC0); no player model-slot query is required.
            var equipment = equipmentFactory.Create(descriptor, initialValues, clockForItem, multiplayer);
            pending.AddEquipment(equipment);
            pending.Stage = "equipment constructed";
            log($"Startup NPC equipment constructed: actor {actor.Base.ObjectReference}, item ref {equipment.Physical.Base.ObjectReference}, type {equipment.Physical.Base.ObjectType}, counter {equipment.Physical.Base.Byte38}, node period {equipment.Node.PeriodMilliseconds}; generation/installation pending.");
            WorldScriptCreatureEquipmentValues.Apply(equipment,
                BinaryPrimitives.ReadUInt16LittleEndian(actor.Component.Values.AsSpan(78)),
                runtime.Difficulty, assets.Equipment ?? throw new InvalidDataException("CreateNPC needs original equipment generation/naming definitions."),
                random, assets.Results.StartupPrecision);
            pending.Stage = "equipment values prepared";
            log($"Startup NPC equipment values prepared: ref {equipment.Physical.Base.ObjectReference}, generated {equipment.Generated}, quality {equipment.Quality}, name '{equipment.Name?.Text}'; installation pending.");
            actor = WorldCreatureInitialEquipmentInstallation.Apply(actor, equipment, descriptor.ItemIndex, assets.Equipment,
                assets.EquipmentSlots ?? throw new InvalidDataException("CreateNPC needs original equipment slot definitions."), equipmentFactory.Items, multiplayer);
            creatureFactory.Update(actor);
            pending.Actor = actor;
            pending.Stage = "equipment installed";
            log($"Startup NPC equipment installed: actor {actor.Base.ObjectReference}, item ref {equipment.Physical.Base.ObjectReference}, parent {equipment.Physical.AttachmentParent}; actor calculation and placed serialization pending.");
        }

        return actor;
    }

    public void RequireSupported(WorldScriptCreatureBlueprint blueprint, ItemsPakEntry descriptor, bool allowParticipantFallback = false)
    {
        if (descriptor.ModelDesc.Category is not (SacredItemCategory.Weapon or SacredItemCategory.Shield) ||
            !assets.Objects.Equipment.ContainsKey(descriptor.ItemIndex))
            throw new InvalidDataException("CreateNPC requires its equipment category constructor and resolved original shared definition.");

        if (RequiresRangedFallback(blueprint, descriptor) && (!allowParticipantFallback ||
            assets.Motions is null || assets.Equipment is not { EquipmentClassFitRules: not null, SelectionPreferences: not null } ||
            runtime.ActiveHeroEquipmentFit?.Invoke() is null))
            throw new InvalidDataException("CreateNPC ranged weapon fallback requires original model motions, selection rules and current hero equipment-fit values.");
    }

    private bool RequiresRangedFallback(WorldScriptCreatureBlueprint blueprint, ItemsPakEntry descriptor) =>
        !WorldCreatureRangedEquipment.CanRetain(assets.Objects.Equipment[descriptor.ItemIndex].UsageIdentifier,
            motion => assets.Motions?.HasMotion(blueprint.Visuals.ModelName, motion) ?? false);
}
