using System.Buffers.Binary;
using System.Text.Json;
using Sacred.Assets.Executable;
using Sacred.GameplayHost.Scripting;
using Sacred.Network.Gameplay;
using Sacred.Particles;
using Sacred.World.Particles;

internal static class HostEnteredSmokeChecks
{
    public static int Run(string root)
    {
        var checks = 0;
        foreach (var (proofName, offset, sector) in new[] {
            ("native-host-entered-smoke", 0x2B4FE1, 2582), ("native-host-entered-small-fire", 0x2C0CE3, 2656),
            ("native-participant-entered-small-fire", 0x2AA322, 2501) })
        {
            using var proof = HostSectorInitializationChecks.Read(root, proofName);
            var command = WorldScriptEnteredFixedEffect.Read(new(offset,
                Convert.FromHexString(proof.RootElement.GetProperty("command_hex").GetString()!)));
            foreach (var row in proof.RootElement.GetProperty("cases").EnumerateArray())
            {
                var expected = Payload(row);
                var native = GoldObjectFxState.FromPayload(expected);
                var system = new WorldEnteredSmokeEffect(new SacredObjectFxInitialDefinition(native.BaseState.ObjectType,
                    native.FxType, 0, native.BaseState.Flags, native.WordDc, native.WordE0));
                var snapshot = GoldParticleSnapshot.FromPayload(native.ParticleState.Span);
                var position = WorldStartupEffectProjection.ComparedGold.Project(native.BaseState.X, native.BaseState.Y, command.HeightOffset!.Value);
                Check(snapshot.Position == position && position.Z == command.HeightOffset, "projected position including authored height");
                Check(native.BaseState.ObjectType == command.TypeId && native.BaseState.Sector == sector &&
                    native.BaseState.Flags == 0x10000004 && !snapshot.HasDerivedMarker, "native owned effect and size-only particle framing");

                var recipe = system.RequireRecipe(row.GetProperty("detail").GetByte());
                var actual = system.Create(native.BaseState, position, recipe).ToPayload();
                // Only unwritten native backing. +A0 and +A4 are assigned in the
                // native FX update tail before the particle render consumers use them.
                foreach (var (at, length) in new[] { (0x47,12), (0x73,24), (0xEC,3),
                    (0xD33,0x20), (0xE1B,0x68), (0xE9B,72), (0xF05,12), (0xF19,8) })
                    expected.AsSpan(at, length).Clear();
                if (recipe.Preset == 10) expected.AsSpan(0x8F3, 0x400).Clear();
                else expected.AsSpan(0x103, 0xBF0).Clear();
                var different = Enumerable.Range(0, expected.Length).FirstOrDefault(i => expected[i] != actual[i], -1);
                Check(different == -1, different < 0 ? "complete native payload" :
                    $"byte 0x{different:X}: expected {expected[different]:X2}, got {actual[different]:X2}");
            }
        }
        using var smokeProof = Read(root);
        var smokePayload = Payload(smokeProof.RootElement.GetProperty("cases")[0]);
        var smoke = GoldObjectFxState.FromPayload(smokePayload);
        var smokeSnapshot = GoldParticleSnapshot.FromPayload(smoke.ParticleState.Span);
        var authored = Render(smoke);
        var heightOffset = smokePayload.Length - smokeSnapshot.BaseState.Length + GoldParticleSnapshotLayout.BasePositionOffset + 8;
        BinaryPrimitives.WriteSingleLittleEndian(smokePayload.AsSpan(heightOffset), 0);
        var atZero = Render(GoldObjectFxState.FromPayload(smokePayload));
        var projection = SacredParticleCatalogue.LoadEmbedded().Projection;
        var expectedShift = smokeSnapshot.Position.Z * projection.HeightFactor * projection.VerticalScale;
        Check(authored.Count > 0 && authored.Count == atZero.Count && authored.Zip(atZero).All(pair =>
            MathF.Abs(pair.First.Height - pair.Second.Height - expectedShift) < 0.01f),
            "received smoke renders the snapshot's altitude, including a true zero, independently of terrain height");
        return checks;

        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException($"Entered smoke: {message}");
            checks++;
        }
    }

    private static List<WorldParticle> Render(GoldObjectFxState fx)
    {
        var system = new WorldObjectFxSystem();
        system.Synchronize([new(fx.BaseState, null, null) { Fx = fx }], _ => null, _ => 53);
        var result = new List<WorldParticle>();
        var catalogue = SacredParticleCatalogue.LoadEmbedded();
        for (var frame = 0; frame < 16 && result.Count == 0; frame++)
            system.Advance(catalogue, .25f, result);
        return result;
    }

    public static byte[] WireExample(string root)
    {
        using var proof = Read(root);
        return GoldObjectStateCodec.Create(0x16F, 1, Payload(proof.RootElement.GetProperty("cases")[0])).Payload;
    }

    public static byte[] SmallFireWireExample(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-host-entered-small-fire");
        return GoldObjectStateCodec.Create(0x16F, 1, Payload(proof.RootElement.GetProperty("cases")[0])).Payload;
    }

    public static byte[] ParticipantSmallFireWireExample(string root)
    {
        using var proof = HostSectorInitializationChecks.Read(root, "native-participant-entered-small-fire");
        return GoldObjectStateCodec.Create(0x16F, 2, Payload(proof.RootElement.GetProperty("cases")[0])).Payload;
    }

    private static byte[] Payload(JsonElement row) => Convert.FromHexString(row.GetProperty("payload_hex").GetString()!);
    private static JsonDocument Read(string root) => HostSectorInitializationChecks.Read(root, "native-host-entered-smoke");
}
