using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Sacred.Engine.Assets;
using Sacred.Core.World;
using Sacred.GameplayHost.World;
using Sacred.Granny.Animation;
using Sacred.World;
using Sacred.World.Geometry;

namespace Sacred.Engine.Scene.InGame;

internal sealed class OfflineBowProjectiles(AssetManager assets, SceneState scene)
{
    private readonly List<Shot> _shots = [];
    private Task<WorldModelAsset?>? _asset;

    public void Prepare() => _asset ??= Load();

    public void Release(PlayerCombatContext hero, SceneModel target, byte surface, Func<bool> targetAvailable, Action impact)
    {
        var source = ReleasePosition(hero);
        var aim = target.VisualCenter;
        if (target.Geometry.Animation?.Playback.LastRequest is { } request &&
            target.Geometry.Animation.Pose.Data is { } data &&
            (data.TryFindBone("Bip01 Neck", out var neck) || data.TryFindBone("__Root", out neck)))
        {
            var pose = new GrnPoseEvaluator(data, request.Animation).Evaluate(request.TimeSeconds);
            aim = Vector3.Transform(data.Projection.Project(pose.BoneWorldTransforms[neck].Translation), target.Transform);
        }
        var direction = GameplayProjectileCoordinates.FromScene(aim) - source;
        _shots.Add(new(new GameplayArrowFlight(source, direction), direction.Length(),
            new(hero.Model.Position.X, hero.Model.Position.Y), new(target.Position.X, target.Position.Y),
            surface, () => { if (targetAvailable()) impact(); }));
        LogRelease(hero, direction.Length());
    }

    public void ReleaseGround(PlayerCombatContext hero, Vector2 aim, Vector2 facing, byte surface)
    {
        var origin = new Vector2(hero.Model.Position.X, hero.Model.Position.Y);
        var heading = aim - origin;
        heading = heading.LengthSquared() > .000001f ? Vector2.Normalize(heading) : facing;
        var ray = GameplayProjectileCoordinates.FromScene(new(IsometricProjection.WorldToModel(heading), 0));
        var distance = GameplayArrowFlight.NativeSpeed * GameplayArrowFlight.LifetimeSeconds;
        _shots.Add(new(new GameplayArrowFlight(ReleasePosition(hero), ray), distance, origin,
            origin + heading * (distance / SacredSectorCoordinates.WorldUnitsPerTile), surface, null));
        LogRelease(hero, distance);
    }

    private static Vector3 ReleasePosition(PlayerCombatContext hero)
    {
        var source = hero.Model.VisualCenter;
        if (hero.Animation.AnimatedMesh is { } mesh && mesh.Pose.Data.TryFindBone("Bip01 L Hand", out var bone))
        {
            var pose = new GrnPoseEvaluator(mesh.Pose.Data, hero.Animation.AttackClip)
                .EvaluateClamped(hero.Animation.AttackContactTime);
            source = Vector3.Transform(pose.Data.Projection.Project(pose.BoneWorldTransforms[bone].Translation), hero.Model.Transform);
        }
        return GameplayProjectileCoordinates.FromScene(source);
    }

    private static void LogRelease(PlayerCombatContext hero, float distance)
    {
        var clip = hero.Animation.AttackClip;
        EngineLog.WriteLine($"Offline arrow released: {clip.Name}, {hero.Animation.AttackContactTime:0.000}/{clip.DurationSeconds:0.000}s " +
            $"(tail {clip.BowReleaseTailFraction:0.000000}); distance {distance:0.0} native units.");
    }

    public void Update(float seconds, WorldCollisionResolver collision, byte surface)
    {
        var modelsChanged = false;
        for (var index = 0; index < _shots.Count; index++)
        {
            var shot = _shots[index];
            var flight = shot.Flight;
            var remaining = MathF.Max(0, shot.Distance - flight.Age * GameplayArrowFlight.NativeSpeed);
            var untilImpact = remaining / GameplayArrowFlight.NativeSpeed;
            var travel = MathF.Min(untilImpact, seconds);
            // Flight-blocker tiles use actor anchors. The bone poses supply the
            // model-camera trajectory, which can extend outside an actor's tile.
            if (travel > 0 && shot.Surface == surface)
            {
                var elapsed = flight.Age * GameplayArrowFlight.NativeSpeed;
                var next = elapsed + travel * GameplayArrowFlight.NativeSpeed;
                var from = Vector2.Lerp(shot.Origin, shot.Target, elapsed / shot.Distance);
                var to = Vector2.Lerp(shot.Origin, shot.Target, MathF.Min(1, next / shot.Distance));
                flight.Advance(travel, (_, _) => collision.HasClearFlightPath(from, to));
            }
            if (shot.Surface != surface || !flight.Active || untilImpact <= seconds)
            {
                if (shot.Surface == surface && flight.Active) shot.Impact?.Invoke();
                _shots.RemoveAt(index--);
                modelsChanged |= shot.Model is not null;
                continue;
            }
            if (shot.Model is null && _asset is { IsCompletedSuccessfully: true } &&
                _asset.Result is { Model.Mesh: { } mesh } asset)
            {
                shot.Model = new("Offline arrow", mesh, Vector3.Zero, Vector3.Zero, WorldModelPose.Scale,
                    asset.TextureAliases, sourceOriginOffset: asset.Model.Diagnostics?.SourceOriginOffset ?? Vector3.Zero);
                shot.Model.SetModelProjection(DroppedItemModelPose.CameraProjection);
                modelsChanged = true;
                EngineLog.WriteLine($"Offline arrow model ready: {asset.Item.ModelName}.");
            }
            if (shot.Model is not { } model) continue;
            var tile = GameplayProjectileCoordinates.ToTiles(flight.Position);
            var height = GameplayProjectileCoordinates.ToScene(flight.Position).Z;
            model.SetModelOrientation(GameplayArrowOrientation.FromDirection(flight.Direction));
            model.SetPose(new(tile, height), Vector3.Zero, tile, height);
        }
        if (modelsChanged) scene.SetCombatProjectileModels(_shots.Where(shot => shot.Model is not null)
            .Select(shot => shot.Model!).ToArray());
    }

    public void Clear()
    {
        _shots.Clear();
        scene.SetCombatProjectileModels([]);
    }

    private async Task<WorldModelAsset?> Load()
    {
        try { return await assets.LoadProjectileModelAsync(GameplayBowRelease.ProjectileType(0)).ConfigureAwait(false); }
        catch (Exception error) { EngineLog.WriteLine($"Offline arrow model unavailable: {error.Message}"); return null; }
    }

    private sealed record Shot(GameplayArrowFlight Flight, float Distance, Vector2 Origin, Vector2 Target,
        byte Surface, Action? Impact)
    {
        public SceneModel? Model { get; set; }
    }
}
