using System.Collections.Generic;
using System.Numerics;
using Sacred.GameplayHost.World;
using Sacred.Granny.Animation;
using Sacred.Particles;
using Sacred.World.Geometry;
using Sacred.World.Particles;

namespace Sacred.Engine.Scene.InGame;

/// <summary>Places the bloodlust glow on the current CPU or GPU animation's hand sockets.</summary>
internal sealed class VampiressHandGlow
{
    private static readonly string[] Hands = ["Bip01 L Hand", "Bip01 R Hand"];
    private readonly List<WorldParticle> _combined = [];

    public IReadOnlyList<WorldParticle> Collect(IReadOnlyList<SceneModel> models,
        IReadOnlyList<WorldParticle> particles, SacredParticleCatalogue catalogue)
    {
        _combined.Clear();
        if (!catalogue.TryGetEventDefinition(863, 0, out var definition) ||
            definition?.VampireTransformation is not { } visual) return particles;

        var projection = catalogue.Projection;
        foreach (var model in models)
        {
            if (model.Bloodlust <= 0 || model.Geometry.Animation is not { } mesh ||
                mesh.Playback.LastRequest is not { } request) continue;
            var evaluator = new GrnPoseEvaluator(mesh.Pose.Data, request.Animation);
            var pose = request.Blend is { } blend ? evaluator.EvaluateBlended(request.TimeSeconds, request.TimeMode, blend)
                : request.TimeMode == GrnPoseTimeMode.Clamp
                    ? evaluator.EvaluateClamped(request.TimeSeconds)
                    : evaluator.Evaluate(request.TimeSeconds);
            foreach (var hand in Hands)
            {
                if (!pose.Data.TryFindBone(hand, out var index)) continue;
                if (_combined.Count == 0) _combined.AddRange(particles);
                var local = pose.Data.Projection.Project(pose.BoneWorldTransforms[index].Translation);
                var socket = Vector3.Transform(local, model.Transform);
                var point = GameplayProjectileCoordinates.FromScene(socket);
                var tile = GameplayProjectileCoordinates.ToTiles(point);
                var height = point.Z * projection.HeightFactor * projection.VerticalScale;
                var sprite = new ParticleSpriteReference(visual.GlowTexture, 1, 1, 1, 1, ParticleShaderKind.ItemParticle);
                var size = visual.GlowHalfSize * (1 + model.Bloodlust);
                _combined.Add(new(0, sprite, tile.X, tile.Y, height, size * projection.HorizontalScale,
                    .25f + model.Bloodlust * .65f, _combined.Count)
                {
                    Color = visual.GlowColor,
                    RenderHeight = size * projection.VerticalScale,
                    Additive = true,
                    // Bias toward the camera so the hand does not eclipse its own glow.
                    PainterDepthKey = WorldModelDepth.FromPosition(socket) + .125f
                });
            }
        }
        return _combined.Count == 0 ? particles : _combined;
    }
}
