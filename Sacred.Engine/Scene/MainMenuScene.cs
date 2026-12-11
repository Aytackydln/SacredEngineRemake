using System.Numerics;
using System.Threading.Tasks;
using Sacred.Engine.Graphics;
using Sacred.Engine.Graphics.ImGui;
using Sacred.Engine.Platform;
using Sacred.Engine.Rendering;
using Windows.Gaming.Input;

namespace Sacred.Engine.Scene;

internal sealed class MainMenuScene : IGameScene
{
    private readonly PlaceholderScreenRasterizer _rasterizer;
    private readonly ScreenFrame _lobbyBackground;
    private readonly MainMenuScreen _home;
    private Vector2 _lastMouse;
    private int _selected;
    private int _pressed = -1;
    private bool _keyboardSelection;
    private float _deltaSeconds;
    public required Win32Window Window { private get; init; }
    public required GamepadInputSource Gamepad { private get; init; }
    public required DebugUiControlState Controls { private get; init; }

    public MainMenuScene(string gameDirectory)
    {
        _home = new MainMenuScreen(gameDirectory);
        _rasterizer = new PlaceholderScreenRasterizer(gameDirectory);
        _lobbyBackground = _rasterizer.Rasterize("", "");
    }

    public GameSceneId Id => GameSceneId.MainMenu;
    public void OnActivated()
    {
        _home.ShowFullscreenHint();
        Window.Input.ClearTransientEvents();
        _lastMouse = Window.Input.MousePosition;
        _selected = 0;
        _pressed = -1;
        _keyboardSelection = false;
    }

    public void OnDeactivated() => Window.SetHandCursor(false);

    public void Update(float deltaSeconds)
    {
        _deltaSeconds = deltaSeconds;
        if (Controls.MenuPage != MainMenuPage.Home || Controls.Terminal.IsOpen)
            return;

        var input = Window.Input;
        var hover = MainMenuScreen.HitTest(input.MousePosition, Window.ClientWidth, Window.ClientHeight);
        Window.SetHandCursor(hover >= 0);
        if (input.MousePosition != _lastMouse)
        {
            _lastMouse = input.MousePosition;
            _keyboardSelection = false;
            if (hover >= 0)
                _selected = hover;
        }

        if (input.ConsumePressed(VirtualKey.Up) || input.ConsumePressed(VirtualKey.W) || Gamepad.WasPressed(GamepadButtons.DPadUp))
        {
            _selected = (_selected + MainMenuScreen.ItemCount - 1) % MainMenuScreen.ItemCount;
            _keyboardSelection = true;
        }
        if (input.ConsumePressed(VirtualKey.Down) || input.ConsumePressed(VirtualKey.S) ||
            input.ConsumePressed(VirtualKey.Tab) || Gamepad.WasPressed(GamepadButtons.DPadDown))
        {
            _selected = (_selected + 1) % MainMenuScreen.ItemCount;
            _keyboardSelection = true;
        }
        _home.HoveredLabel = _keyboardSelection ? _selected : hover;
        _home.Advance(deltaSeconds);
        if (input.TryConsumeLeftClick(out var click))
        {
            _pressed = MainMenuScreen.HitTest(click, Window.ClientWidth, Window.ClientHeight);
            if (_pressed >= 0)
                _selected = _pressed;
        }
        if (input.ConsumeLeftMouseButtonReleased())
        {
            var clicked = _pressed >= 0 && _pressed == hover;
            _pressed = -1;
            if (clicked)
            {
                Activate(hover);
                return;
            }
        }
        if (input.ConsumePressed(VirtualKey.Enter) || Gamepad.WasPressed(GamepadButtons.A))
            Activate(_selected);
    }

    public ValueTask RenderAsync(SceneRenderContext context) =>
        Controls.MenuPage == MainMenuPage.Lobby
            ? context.Renderer.RenderMainMenuAsync(_lobbyBackground, this, _deltaSeconds, context)
            : context.Renderer.RenderScreenFrameAsync(_home.Draw(_selected, _pressed, Window.Input.UsingController),
                context.VerticalSyncEnabled, context.FrameId, context.CancellationToken);

    public void Draw(DebugUiControlState controls, Dx12DeviceContext graphics, string framePacingStatus)
    {
        controls.GameServer.LobbyLayout = true;
        ImGuiGameServerPanel.Draw(controls.GameServer);
        controls.GameServer.LobbyLayout = false;
        if (!controls.GameServer.Visible)
        {
            controls.MenuPage = MainMenuPage.Home;
            Window.Input.SetUiCapture(false, false);
            Window.Input.ClearTransientEvents();
        }
    }

    private void Activate(int index)
    {
        switch (index)
        {
            case 0:
                Controls.RequestedFreeRoam = true;
                break;
            case 1:
                Controls.MenuPage = MainMenuPage.Lobby;
                Controls.GameServer.Visible = true;
                Controls.GameServer.RefreshHeroesRequested = true;
                Window.SetHandCursor(false);
                break;
            case 2:
                Controls.MenuPage = MainMenuPage.Lab;
                break;
            case 3:
                Window.RequestQuit();
                break;
        }
        EngineLog.WriteLine($"Main menu selection: {MainMenuScreen.LabelAt(index)}.");
    }

    public void Dispose()
    {
        _home.Dispose();
        _rasterizer.Dispose();
    }
}

internal enum MainMenuPage
{
    Home,
    Lobby,
    Lab
}
