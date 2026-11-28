using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Sacred.Assets.Executable;
using Sacred.Network.Gameplay;
using Sacred.Particles;
using Sacred.Particles.Particles;

namespace Sacred.GameplayHost.Scripting;

/// <summary>The compared house-smoke and small-fire presets. The original catalogue
/// supplies Start parameters and the executable supplies cObjectFX operands.</summary>
internal sealed class WorldEnteredSmokeEffect(SacredObjectFxInitialDefinition definition)
{
    private const string NativeClass = "cParticleSystem_smoke";
    private const int HouseSmokePreset = 2;
    private const int SmallFirePreset = 10;
    private const uint SmallFireStartCapacity = 280; // Gold 0x76FBAF writes the base particle capacity.
    private static readonly uint ParticleBaseResource = ResourceForPreset(1);
    public SacredObjectFxInitialDefinition Definition { get; } = definition;

    public static WorldEnteredSmokeEffect? Load(string installation) => Load(installation, HouseSmokePreset);
    public static WorldEnteredSmokeEffect? LoadSmallFire(string installation) => Load(installation, SmallFirePreset);

    private static WorldEnteredSmokeEffect? Load(string installation, int preset)
    {
        var resource = ResourceForPreset(preset);
        foreach (var name in new[] { "Sacred.exe", "pureHD.exe" })
        {
            var path = Path.Combine(installation, name);
            if (!File.Exists(path)) continue;
            try { return new(SacredObjectFxInitialDefinition.Read(File.ReadAllBytes(path), resource)); }
            catch (InvalidDataException) { }
        }
        return null;
    }

    private static uint ResourceForPreset(int preset) => SacredParticleCatalogue.LoadEmbedded().Definitions
        .Single(entry => entry.NativeClass == NativeClass && entry.Preset == preset).TypeId;

    public SacredParticleDefinition RequireRecipe(byte detail)
    {
        if (detail > 2 || !SacredParticleCatalogue.LoadEmbedded((SacredParticleQuality)detail)
                .TryGetDefinition(Definition.Resource, out var recipe) ||
            recipe.Status != SacredParticleDefinitionStatus.Decoded || recipe.NativeClass != NativeClass ||
            recipe is not ({ Preset: HouseSmokePreset, ParameterSets: [{ Index: 0, Colors.Count: 4 }, ..] } or
                { Preset: SmallFirePreset, ParameterSets: [{ Index: 0, Colors.Count: 256 }, { Index: 1, Colors.Count: 256 }] }))
            throw new NotSupportedException("Entered smoke family requires its compared preset and native detail.");
        return recipe;
    }

    public GoldObjectFxState Create(GoldObjectBaseState identity, Vector3 position, SacredParticleDefinition recipe)
    {
        const int derivedSize = SacredSmokeParticleStateLayout.SerializedSize;
        const int tail = GoldObjectFxStateLayout.MinimumSize;
        const int derived = tail + GoldParticleSnapshotLayout.SizeOnlyDataOffset;
        const int end = derived + derivedSize;
        const int particleBase = end + 4;
        var body = new byte[particleBase + GoldParticleBaseStateLayout.Size];
        (identity with { Flags = identity.Flags & ~0x10002u }).ToPayload().CopyTo(body, 0);
        Word(GoldObjectFxStateLayout.MarkerOffset, GoldObjectFxStateLayout.Marker);
        Word(GoldObjectFxStateLayout.FxTypeOffset, Definition.EventCode);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(GoldObjectFxStateLayout.FlagsOffset), 0xC3);
        Word(GoldObjectFxStateLayout.WordDcOffset, Definition.RechargeBits);
        Word(GoldObjectFxStateLayout.WordE0Offset, Definition.WordE0Bits);
        Word(tail, derivedSize);
        body[derived + SacredSmokeParticleStateLayout.ActiveOffset] = 1;
        Word(derived + SacredSmokeParticleStateLayout.PresetOffset, (uint)recipe.Preset!.Value);
        var smallFire = recipe.Preset == SmallFirePreset;
        var setCount = smallFire ? 2 : 1;
        for (var set = 0; set < setCount; set++)
        {
            var parameters = recipe.ParameterSets[set];
            var colorsOffset = derived + SacredSmokeParticleStateLayout.Colors0Offset + set * SacredParticleColorTableLayout.SerializedSize;
            for (var index = 0; index < parameters.Colors.Count; index++)
                Word(colorsOffset + index * 4, parameters.Colors[index]);
            var motion = parameters.Motion;
            var emission = parameters.Emission;
            MemoryMarshal.Write(body.AsSpan(derived + SacredSmokeParticleStateLayout.Motion0Offset + set * SacredParticleMotionLayout.SerializedSize), in motion);
            MemoryMarshal.Write(body.AsSpan(derived + SacredSmokeParticleStateLayout.Emission0Offset + set * SacredParticleEmissionLayout.SerializedSize), in emission);
        }
        Word(end, GoldParticleSnapshotLayout.DerivedEndMarker);
        Word(particleBase, GoldParticleSnapshotLayout.BaseMarker);
        // 76E227 supplies the smoke constructor's base resource (preset 1),
        // while CreateObj retains the authored resource on the outer FX object.
        Word(particleBase + GoldParticleBaseStateLayout.ResourceOffset, ParticleBaseResource);
        Word(particleBase + GoldParticleBaseStateLayout.PositionOffset, BitConverter.SingleToUInt32Bits(position.X));
        Word(particleBase + GoldParticleBaseStateLayout.PositionOffset + 4, BitConverter.SingleToUInt32Bits(position.Y));
        Word(particleBase + GoldParticleBaseStateLayout.PositionOffset + 8, BitConverter.SingleToUInt32Bits(position.Z));
        if (smallFire) Word(particleBase + GoldParticleBaseStateLayout.CapacityOffset, SmallFireStartCapacity);
        body[particleBase + GoldParticleBaseStateLayout.NativeA8ByteOffset] = 1;
        Word(particleBase + GoldParticleBaseStateLayout.ObjectReferenceOffset, identity.ObjectReference);
        return GoldObjectFxState.FromPayload(body);

        void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset), value);
    }
}
