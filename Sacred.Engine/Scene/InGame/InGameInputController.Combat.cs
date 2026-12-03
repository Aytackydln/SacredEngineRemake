using System;
using System.Numerics;
using Windows.Gaming.Input;
using Sacred.Engine.Platform;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class InGameInputController
{
    public Func<PlayerCombatRequest, bool>? CombatActionRequested { get; set; }
    public Func<bool>? CombatActive { get; set; }
    internal OfflineCreatureCombat? OfflineCombat { get; set; }
    internal byte SurfaceLevel => _indoors.SurfaceLevel;
    private uint? _heldCreature;
    private bool _debugHeldCreature;
    private bool _heldCtrlAttack;
    private bool _heldAttackButton;

    internal uint? UpdateCreatureMarkers(float seconds) => OfflineCombat?.UpdateCreatureMarkers(
        _player.CombatContext, _collision, _input.UiWantsMouse ? null : _outputToViewport(_input.MousePosition),
        _viewportWidth(), _viewportHeight(), seconds);

    private void UpdateCombatInput(bool uiWantsMouse)
    {
        if (uiWantsMouse || _input.UiWantsKeyboard) return;
        if (_input.IsDown(VirtualKey.Control) && _input.TryConsumeLeftClick(out var attackPoint))
        {
            _heldCreature = null;
            _debugHeldCreature = false;
            _heldCtrlAttack = _input.IsLeftMouseButtonDown;
            RequestCombat(false, attackPoint);
        }
        if (_input.ConsumeRightMouseButtonPressed()) RequestCombat(true, _input.MousePosition);
        if (_gamepad.WasPressed(GamepadButtons.X)) _heldAttackButton = true;
    }

    private void RequestOfflineCreatureAtPointer()
    {
        if (_input.PendingLeftClickPosition is not { } click) return;
        _heldCreature = null;
        _debugHeldCreature = false;
        if (CombatActive?.Invoke() == true || _player.CombatContext is not { } hero ||
            OfflineCombat is not { } combat) return;
        combat.Cancel();
        if (combat.RequestPointer(hero, _outputToViewport(click), _viewportWidth(), _viewportHeight(), _collision, SetOfflineCombatRoute))
        {
            _input.TryConsumeLeftClick(out _);
            if (_input.IsLeftMouseButtonDown) _heldCreature = combat.PendingTargetReference;
        }
    }

    private void UpdateHeldAttack(bool uiWantsMouse, bool manual)
    {
        if (uiWantsMouse || _input.UiWantsKeyboard || _player.CombatContext is null)
        {
            ClearHeldAttack();
            return;
        }
        if (manual || _input.IsDefendDown || (!_input.IsLeftMouseButtonDown && !_debugHeldCreature))
        {
            _heldCreature = null;
            _debugHeldCreature = false;
        }
        _heldCtrlAttack &= _input.IsLeftMouseButtonDown && _input.IsDown(VirtualKey.Control);
        _heldAttackButton &= _gamepad.IsDown(GamepadButtons.X);
        if (CombatActive?.Invoke() == true) return;

        if (_heldCtrlAttack || _heldAttackButton)
            RequestCombat(false, _input.MousePosition);
        else if (OfflineCombat?.PendingTargetReference is null && _heldCreature is { } reference &&
            (!RequestOfflineCreature(reference) || OfflineCombat?.PendingTargetReference != reference))
        {
            _heldCreature = null;
            _debugHeldCreature = false;
        }
    }

    internal bool DebugHoldCreature(uint reference)
    {
        if (!RequestOfflineCreature(reference) || OfflineCombat?.PendingTargetReference != reference) return false;
        ClearHeldAttack();
        _heldCreature = reference;
        _debugHeldCreature = true;
        return true;
    }

    internal void ClearHeldAttack()
    {
        _heldCreature = null;
        _debugHeldCreature = false;
        _heldCtrlAttack = false;
        _heldAttackButton = false;
    }

    internal bool RequestOfflineCreature(uint reference)
    {
        if (CombatActive?.Invoke() == true || _player.CombatContext is not { } hero || OfflineCombat is not { } combat) return false;
        return combat.RequestReference(hero, reference, _collision, SetOfflineCombatRoute);
    }

    internal bool RequestOfflineGroundAttack(Vector2 target) =>
        CombatActive?.Invoke() != true && _player.CombatContext is { } hero &&
        OfflineCombat?.RequestGroundAttack(hero, target, CombatActionRequested) == true;

    private void SetOfflineCombatRoute(Vector2? destination)
    {
        if (destination is { } point) _clickToMove.NavigateTo(_camera, _collision, point, CollisionMode);
        else CancelInteraction();
    }

    private void RequestCombat(bool cast, Vector2 point)
    {
        var screen = _outputToViewport(point);
        if (!cast && CombatActive?.Invoke() == true) return;
        if (!cast && _player.CombatContext is { } hero && OfflineCombat?.RequestInPlace(hero, screen,
            _viewportWidth(), _viewportHeight(), _collision, CombatActionRequested) == true) return;
        var target = GameActorElevation.ScreenToWorldOnSurface(_camera, _elevation, screen, _viewportWidth(), _viewportHeight());
        if (!cast && RequestOfflineGroundAttack(target)) return;
        var self = _scene.Models.Count > 0 && WorldModelFocusPicker.TryScore(_scene.Models[0], _camera,
            screen, _viewportWidth(), _viewportHeight(), out _);
        CombatActionRequested?.Invoke(new(cast, self ? _camera.WorldCenter : target, self));
    }
}
