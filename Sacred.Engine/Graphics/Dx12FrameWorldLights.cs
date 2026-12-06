using System.Collections.Generic;
using Sacred.Engine.Rendering;
using Sacred.Engine.Scene;
using Sacred.Engine.Scene.InGame;
using Sacred.World.Geometry;

namespace Sacred.Engine.Graphics;

/// <summary>Reuses the frame light list and appends the local player's surface light.</summary>
internal sealed class Dx12FrameWorldLights
{
    private readonly List<TerrainWorldLight> _frameWorldLights = new(65);

    public IReadOnlyList<TerrainWorldLight> Prepare(
        IReadOnlyList<TerrainWorldLight> worldLights,
        SacredCamera camera,
        SceneLighting lighting)
    {
        _frameWorldLights.Clear();
        _frameWorldLights.AddRange(worldLights);
        if (lighting.PlayerLightDiameter <= 0.0f || lighting.PlayerLightOpacity <= 0.0f)
            return _frameWorldLights;

        var radius = lighting.PlayerLightDiameter * 0.5f;
        var playerIsoPosition = IsometricProjection.WorldToIso(camera.WorldCenter) +
            IsometricProjection.TileAnchorOffset + TerrainElevationProjection.ScreenOffset(camera.SurfaceHeight, 0, 1);
        _frameWorldLights.Add(new TerrainWorldLight(
            playerIsoPosition.X - radius,
            playerIsoPosition.Y - radius,
            lighting.PlayerLightDiameter,
            lighting.PlayerLightColour,
            lighting.PlayerLightOpacity,
            WorldLightShape.SurfaceIllumination));
        return _frameWorldLights;
    }
}
