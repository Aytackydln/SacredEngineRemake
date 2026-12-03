using System.Numerics;
using Sacred.Particles;

namespace Sacred.World.Particles;

/// <summary>Gold's ground quad at 0x796A44 and 0x796ADA. The flame particles drain independently.</summary>
internal sealed class WorldDeathScorch(Vector2 position, float height)
{
    private readonly ParticleSpriteReference _sprite = new(
        Random.Shared.Next(2) == 0 ? "FX_STREAKS02.TGA" : "FX_STREAKS01.TGA",
        1, 1, 1, 1, ParticleShaderKind.ItemParticle);
    private float _age;

    public bool Advance(float seconds, SacredParticleProjection projection, List<WorldParticle> particles)
    {
        _age += seconds;
        var opacity = 1 - MathF.Max(0, _age - 10) * .5f;
        if (opacity <= 0) return false;
        const float side = 100;
        particles.Add(new(-1, _sprite, position.X, position.Y,
            height * projection.HeightFactor * projection.VerticalScale,
            side * projection.HorizontalScale, opacity, 0)
        {
            GroundAligned = true,
            GroundDecal = true,
            GroundPlaneDepth = true,
            RenderHeight = side * projection.VerticalScale * projection.GroundDepthFactor
        });
        return true;
    }
}
