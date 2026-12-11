using System;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class InGameScene
{
    private readonly PlayerCombatActions _combatActions;

    internal void SwitchLabDemo(LabScene scene, SacredGameSaveState state)
    {
        _scene.EscapeMenu?.Close();
        _scene.EquipmentUi.SetOpen(false);
        _combatActions.Reset();
        _inputController.SuspendGameplayInput();
        SetWorldLightingMode(state.WorldLightingMode);
        SetParticleQuality(state.ParticleQuality);
        _player.SelectModel(Assets.TestCharacters.ResolveEntryId(state.CharacterName));
        ResetLocalPosition(scene.StartPosition);
        _camera.CenterOnTile(scene.StartPosition.X, scene.StartPosition.Y, 0.75f);
        PrepareLabScene(scene);
    }

    internal void PrepareLabScene(LabScene scene)
    {
        _scene.Debug.SuppressDebugReadout = true;
        PrepareLabResolutionTour(scene);
        if (scene.ResistanceMask != 0)
            _camera.CenterOnTile(scene.StartPosition.X, scene.StartPosition.Y, 1.5f);
        if (scene.CombatArt is not null)
            SetAllCombatArtsLevelOne();
        if (scene.Benchmark is { } benchmark)
            PrepareBenchmark(benchmark);
        if (scene.Equipment is not { } equipment)
            return;

        _player.EquipLabLoadout(equipment);
        var mask = _player.CurrentResistanceBonus.ActiveMask;
        EngineLog.WriteLine($"Tech Lab {scene.Name}: resistance mask {mask}, expected {scene.ResistanceMask}, " +
            $"{_player.CaptureLabEquipment().Length} items equipped.");
    }

    internal void CastLabCombatArt(ushort code)
    {
        var target = _camera.WorldCenter;
        var accepted = RequestPlayerCombat(new(true, target, true), code);
        EngineLog.WriteLine($"Tech Lab combat art {code}: {(accepted ? "started" : _combatActions.Status)}");
    }

    internal bool SetPlayerLevel(int level)
    {
        if (_networkPresentation is not null || _scene.EquipmentUi.Actor is not { } actor || level is < 1 or > ushort.MaxValue) return false;
        actor.Progression.SetLevel((ushort)level);
        EngineLog.WriteLine($"Debug input: player level set to {level}; {_scene.EquipmentUi.Actor.CharacterClass}.");
        return true;
    }

    internal bool SetAllCombatArtsLevelOne()
    {
        if (_networkPresentation is not null || _scene.EquipmentUi.Actor is not { } actor) return false;
        var codes = _scene.EquipmentUi.CombatArts.Available.Select(art => art.Code).ToArray();
        foreach (var code in codes) actor.Progression.SetCombatArt(code, 1);
        EngineLog.WriteLine($"Debug input: all {codes.Length} {_scene.EquipmentUi.Actor.CharacterClass} combat arts set to base level 1.");
        return true;
    }

    private void ChangePlayerVampireForm(bool vampire)
    {
        _inputController.OfflineCombat?.Cancel();
        _player.SetVampireForm(vampire);
    }

    private bool RequestPlayerCombat(PlayerCombatRequest request, ushort? code = null)
    {
        if (_networkPresentation is not null) return false;
        var slots = _scene.EquipmentUi.CombatArts.QuickSlots;
        var selected = _scene.Hud!.SelectedCombatArtSlot;
        var visibleSlots = _scene.Hud.Layout?.QuickSlots.CombatArtSlots.Count ?? 0;
        code ??= (uint)selected < (uint)slots.Count && selected < visibleSlots ? slots[selected] : null;
        code ??= _scene.EquipmentUi.CombatArts.SelectedCode;
        if (code == VampiressForm.Transform && _player.CombatContext is { IsVampire: true })
            code = VampiressForm.Revert;
        var accepted = request.Cast ? _combatActions.Cast(_player.CombatContext, code, request.SelfTarget, request.Target)
            : request.Contact is not null ? _combatActions.Attack(_player.CombatContext, request) :
                _combatActions.Attack(_player.CombatContext);
        if (!accepted) return false;
        _player.CombatReady = true;
        _inputController.BeginCombatAnimation();
        var facing = request.Target - _camera.WorldCenter;
        if (facing.LengthSquared() > .000001f) _camera.RotateToward(Vector2.Normalize(facing));
        return true;
    }

    private bool TrySetCombatOption(string option, string value, out string message)
    {
        message = string.Empty;
        if (option.Equals("offline-combat", StringComparison.OrdinalIgnoreCase))
        {
            if (_networkPresentation is not null || _inputController.OfflineCombat is not { } combat ||
                _player.CombatContext is not { } player)
                message = "Offline combat waits for the loaded single-player character.";
            else if (value.Equals("list", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var (creature, model) in combat.Enemies(player))
                    EngineLog.WriteLine($"Offline combat enemy {creature.Reference}, type {creature.Placement.TypeId}, tile {model.Position.X:0.###}/{model.Position.Y:0.###}. Model {creature.Definition.ModelName}.");
                message = combat.Status;
            }
            else if (value.Equals("hover off", StringComparison.OrdinalIgnoreCase))
            { combat.DebugHover(null); message = "Offline creature hover returned to pointer input."; }
            else if (value.StartsWith("hover ", StringComparison.OrdinalIgnoreCase) && uint.TryParse(value[6..], out var hover))
            { combat.DebugHover(hover); message = $"Offline hover {hover}."; }
            else if (value.StartsWith("attack ", StringComparison.OrdinalIgnoreCase) && uint.TryParse(value[7..], out var target))
                message = _inputController.RequestOfflineCreature(target) ? combat.Status : $"Offline attack target {target} is unavailable.";
            else if (value.StartsWith("hold ", StringComparison.OrdinalIgnoreCase) && uint.TryParse(value[5..], out var heldTarget))
                message = _inputController.DebugHoldCreature(heldTarget) ? $"Offline attack held on {heldTarget}." : $"Offline attack target {heldTarget} is unavailable.";
            else if (value.Equals("release", StringComparison.OrdinalIgnoreCase))
            { _inputController.ClearHeldAttack(); message = "Offline attack released."; }
            else if (value.StartsWith("seed ", StringComparison.OrdinalIgnoreCase) && uint.TryParse(value[5..], out var seed))
            { combat.SetRandomSeed(seed); message = $"Offline combat RNG seed {seed}."; }
            else if (value.Equals("status", StringComparison.OrdinalIgnoreCase))
                message = $"{combat.Diagnostics} Player ring alpha {_particles.CreatureMarkers.Markers.FirstOrDefault(marker => marker.Reference == 0)?.HealthColor >> 24 ?? 0}. " +
                    $"{_particles.CreatureMarkers.Markers.Count(marker => marker.Reference != 0 && marker.ShowHealth)} health rings.";
            else message = "Use set offline-combat <list|status|hover ref|hover off|attack ref|hold ref|release|seed value>.";
            return true;
        }
        if (option.ToLowerInvariant() is not ("player-level" or "combat-arts" or "cast" or "attack")) return false;
        if (_networkPresentation is not null)
        { message = "Local combat testing and progression edits are available after disconnecting from GameServer."; return true; }
        switch (option.ToLowerInvariant())
        {
            case "player-level":
                message = int.TryParse(value, out var level) && SetPlayerLevel(level)
                    ? $"player level {level}" : $"player level {_scene.EquipmentUi.Actor?.Progression.Level}; use player-level <1..65535>";
                break;
            case "combat-arts":
                message = value.Equals("all1", StringComparison.OrdinalIgnoreCase) && SetAllCombatArtsLevelOne()
                    ? "all class combat arts set to base level 1"
                    : $"learned {_scene.EquipmentUi.Actor?.CombatArts.Entries.Count}; use combat-arts all1";
                break;
            case "cast" when value.Equals("status", StringComparison.OrdinalIgnoreCase):
                message = _combatActions.Diagnostics; break;
            case "cast" when value.Equals("clear", StringComparison.OrdinalIgnoreCase):
                _inputController.ClearHeldAttack(); _combatActions.Reset(); message = "local combat motion and effects cleared"; break;
            case "cast" when value.Equals("stop", StringComparison.OrdinalIgnoreCase):
                _inputController.ClearHeldAttack(); _combatActions.StopMotion(); message = "local combat motion stopped"; break;
            case "cast":
                var parts = value.Split('@');
                ushort? code = parts[0].Equals("selected", StringComparison.OrdinalIgnoreCase) ? null :
                    ushort.TryParse(parts[0], out var parsed) ? parsed : null;
                var self = parts.Length == 2 && parts[1].Equals("self", StringComparison.OrdinalIgnoreCase);
                var target = _camera.WorldCenter + _camera.CharacterFacingUnitVector;
                if (parts.Length == 2 && !self)
                {
                    var xy = parts[1].Split(',');
                    if (xy.Length != 2 || !float.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                        !float.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) || !float.IsFinite(x) || !float.IsFinite(y))
                    { message = "cast: <learned-code|selected>[@self|@x,y], status, stop or clear"; return true; }
                    target = new(x, y);
                }
                if (parts.Length > 2 || code is null && !parts[0].Equals("selected", StringComparison.OrdinalIgnoreCase))
                { message = "cast: <learned-code|selected>[@self|@x,y], status, stop or clear"; return true; }
                RequestPlayerCombat(new(true, self ? _camera.WorldCenter : target, self), code);
                message = _combatActions.Status;
                break;
            case "attack":
                var attackPoint = _camera.WorldCenter + _camera.CharacterFacingUnitVector;
                if (!_inputController.RequestOfflineGroundAttack(attackPoint))
                    RequestPlayerCombat(new(false, attackPoint));
                message = _combatActions.Status;
                break;
        }
        return true;
    }
}
