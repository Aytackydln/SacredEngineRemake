using System.Linq;
using System.Numerics;
using Sacred.World;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class InGameScene
{
    internal bool LabSectorsLoaded
    {
        get
        {
            var world = PresentedWorld;
            var position = PlayerWorldPosition / WorldStreamer.SectorTileCount;
            return world.LoadingSectors == 0 && world.Sectors.Count > 0 &&
                world.CenterSector.X == (int)System.MathF.Floor(position.X) &&
                world.CenterSector.Y == (int)System.MathF.Floor(position.Y);
        }
    }
    private bool LabSectorTexturesReady => Renderer.LastWorldPreparationStatus is
        { SectorsLoaded: true, SectorImagesBuilt: true, SectorImagesUploaded: true };
    internal bool LabReady => LabSectorsLoaded && LabSectorTexturesReady && LabEquipmentReady && _debugCrowd.IsReady;
    internal string LabReadiness => !LabSectorsLoaded
        ? "Loading visible sectors"
        : !LabSectorTexturesReady ? "Preparing sector textures"
        : !LabEquipmentReady ? "Preparing player equipment" : "Preparing crowd";
    internal bool LabEquipmentReady => _player.CombatContext is not null;
    internal bool LabCombatEffectReleased => _combatActions.EffectReleaseCount > 0;
    internal string? LabTransition => _inputController.Portals?.LastTransitionName;
    internal Vector2 LabCenterSector => new(PresentedWorld.CenterSector.X, PresentedWorld.CenterSector.Y);

    internal void PrepareBenchmark(LabBenchmark benchmark)
    {
        _debugCrowd.Count = benchmark.AdditionalActors;
        if (benchmark.Kind == LabBenchmarkKind.WorldStreaming)
            _scene.Debug.SectorBoundsVisible = true;
        if (benchmark.Kind is LabBenchmarkKind.CrowdedTown or LabBenchmarkKind.WorldStreaming)
            SetCollisionMode(CollisionCheatMode.NoClip);
        var transition = _portalScript.Triggers.FirstOrDefault(trigger => trigger.Name == benchmark.Transition);
        if (transition is not null)
            _inputController.PrepareBenchmarkTransition(transition.SurfaceLevel);
    }

    internal void LeaveLabBenchmark()
    {
        _debugCrowd.Count = 0;
        _scene.Debug.SectorBoundsVisible = false;
        SetCollisionMode(CollisionCheatMode.Walk);
    }

    internal void NavigateBenchmark(Vector2 target) => _camera.MoveTo(target);

    internal bool NavigateBenchmarkTransition(string name)
    {
        var trigger = _portalScript.Triggers.FirstOrDefault(candidate => candidate.Name == name);
        if (trigger is null || _inputController.SurfaceLevel != trigger.SurfaceLevel)
            return false;
        var target = new Vector2((trigger.MinimumX + trigger.MaximumX + 1) * .5f,
            (trigger.MinimumY + trigger.MaximumY + 1) * .5f);
        _camera.MoveTo(target);
        return true;
    }

    internal void StopBenchmarkMovement() => _inputController.SuspendGameplayInput();

    internal bool TryCastBenchmarkArt(ushort code) =>
        RequestPlayerCombat(new(true, _camera.WorldCenter, true), code);

    internal uint[] CaptureBenchmarkEquipment() => _player.CaptureLabEquipment();
    internal void SwapBenchmarkEquipment(uint[] equipment) => _player.EquipLabLoadout(equipment);
}
