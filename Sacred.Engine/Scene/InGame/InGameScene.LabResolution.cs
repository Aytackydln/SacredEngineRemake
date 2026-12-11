namespace Sacred.Engine.Scene.InGame;

internal sealed partial class InGameScene
{
    private LabResolutionTour? _labResolutionTour;

    internal bool LabResolutionTourPlaying => _labResolutionTour?.IsPlaying == true;
    internal float LabResolutionZoom => _camera.Zoom;
    internal float LabResolutionTourSpeed { get; set; } = LabResolutionTour.DefaultSpeed;
    internal string DescribeLabResolutionTour() =>
        $"Dynamic Resolution tour {(_labResolutionTour?.IsPlaying != true ? "paused" :
            _labResolutionTour.HasStarted ? "playing" : "waiting for scene assets")}; " +
        $"player {PlayerWorldPosition.X:0.000},{PlayerWorldPosition.Y:0.000}; zoom {_camera.Zoom:0.000}x; " +
        $"render {Renderer.RenderWidth}x{Renderer.RenderHeight} ({Renderer.RenderResolutionPercentage:P0}); " +
        $"speed {LabResolutionTourSpeed:0.0} tiles/s, actual {_camera.CurrentMovementSpeed:0.000} tiles/s.";

    internal void SetLabResolutionTourPlaying(bool playing)
    {
        if (_labResolutionTour is not { } tour || tour.IsPlaying == playing)
            return;

        _inputController.SuspendGameplayInput();
        if (playing)
            ResetLocalPosition(tour.Start);
        tour.SetPlaying(playing);
        EngineLog.WriteLine($"Dynamic Resolution tour {(playing ? "restarted" : "paused")}.");
    }

    private void PrepareLabResolutionTour(LabScene scene)
    {
        _labResolutionTour = scene.ResolutionCircleCenter is { } center
            ? new LabResolutionTour(scene.StartPosition, center) : null;
    }

    private void UpdateLabResolutionTour(float deltaSeconds)
    {
        if (_labResolutionTour is not { IsPlaying: true } tour)
            return;
        if (!tour.HasStarted)
        {
            if (!LabReady)
                return;
            EngineLog.WriteLine($"Dynamic Resolution tour started at {tour.Start.X:0.0},{tour.Start.Y:0.0}.");
        }

        var position = _camera.WorldCenter;
        tour.Speed = LabResolutionTourSpeed;
        var target = tour.Advance(position, deltaSeconds);
        _camera.WalkTo(target, tour.Speed);
        _camera.CenterOnTile(position.X, position.Y, tour.Zoom);
    }
}
