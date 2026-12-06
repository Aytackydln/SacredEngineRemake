using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Sacred.Engine.Multiplayer;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World.Networking;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class InGameScene
{
    private sealed record WeaponSwitch(int Slot, int PreviousSlot, (uint Offhand, uint MainHand) PreviousHands,
        long HeroVersion, IReadOnlyList<GoldMessage> Messages,
        Task<(int Sent, string? Error)> Completion);

    private WeaponSwitch? _weaponSwitch;

    private void SelectNetworkWeapon(int slot)
    {
        try { RequestNetworkWeapon(slot); }
        catch (Exception error) { EngineLog.WriteLine("Network weapon switch: " + error.Message); }
    }

    private void RequestNetworkWeapon(int slot)
    {
        if (!NetworkWorldReady || _networkPresentation is not { } view || _networkClient is null || _scene.Hud?.Layout is not { } layout)
            throw new InvalidOperationException("Wait for the approved character and weapon slots.");
        if ((uint)slot >= layout.QuickSlots.HandSlots.Count)
            throw new ArgumentOutOfRangeException(nameof(slot), "That weapon slot is still locked.");
        if (_weaponSwitch is not null)
            throw new InvalidOperationException("A weapon switch is already in progress.");
        var previousSlot = _scene.Hud.SelectedWeaponSlot;
        if (previousSlot == slot) return;
        var hero = view.World.LocalHero;
        var hands = hero.Creature!.EquipmentReferences;
        var previousHands = (hands[GoldCreatureStateLayout.LeftHandEquipmentIndex], hands[GoldCreatureStateLayout.RightHandEquipmentIndex]);
        var request = _networkClient.SendWeaponSet(slot, view.StoredHands(slot));
        _weaponSwitch = new(slot, previousSlot, previousHands, hero.InstanceVersion, request.Messages, request.Completion);
        EngineLog.WriteLine($"Network input: weapon set {slot + 1}; sending {request.Messages.Count} equipment changes.");
    }

    private void UpdateNetworkWeaponSwitch(NetworkScenePresentation view)
    {
        if (_weaponSwitch is not { Completion.IsCompleted: true } pending) return;
        _weaponSwitch = null;
        if (!view.World.IsCurrentSession || !view.World.Replicas.Objects.TryGetValue(view.World.PlayerSlot, out var hero) ||
            hero.BaseState.Owner != view.World.PlayerSlot || hero.InstanceVersion != pending.HeroVersion) return;
        var (sent, error) = pending.Completion.GetAwaiter().GetResult();
        for (var index = 0; index < sent; index++)
            view.World.Replicas.Apply(GoldGameEventDecoder.Decode(pending.Messages[index]));
        if (error is null) view.SelectWeapon(pending.Slot, pending.PreviousSlot, pending.PreviousHands);
        EngineLog.WriteLine(error is null ? $"Network weapon set {pending.Slot + 1} selected." : $"Network weapon switch failed after {sent} changes. {error}");
    }

    private bool TrySetNetworkInteraction(string option, string value, out string message)
    {
        message = string.Empty;
        if (option.Equals("server-attack-target", StringComparison.OrdinalIgnoreCase))
        {
            if (_networkPresentation is not { } presentation || !NetworkWorldReady || _networkMovement is null)
                message = "Attack targeting waits for a bound participant world and model.";
            else if (value.Equals("status", StringComparison.OrdinalIgnoreCase))
                message = presentation.Targeting.AttackTargetStatus;
            else if (value.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["at", var x, var y, var mode] &&
                mode is "approach" or "ctrl" &&
                float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var px) && float.IsFinite(px) &&
                float.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out var py) && float.IsFinite(py))
            {
                _networkMovement.TryAttackAt(new Vector2(px, py), Renderer.RenderWidth, Renderer.RenderHeight, mode == "ctrl");
                message = presentation.Targeting.AttackTargetStatus;
            }
            else
            {
                var nearest = value.Equals("nearest", StringComparison.OrdinalIgnoreCase);
                if (!uint.TryParse(value, out var targetReference) && !nearest)
                    message = "Use set server-attack-target <creature reference|nearest|status|at x y approach|at x y ctrl>.";
                else
                {
                    var target = nearest ? presentation.Targeting.SelectNearestAttackTarget() : presentation.Targeting.SelectAttackTarget(targetReference);
                    if (target is not null) _networkMovement.QueueMelee(target, inPlace: false);
                    message = presentation.Targeting.AttackTargetStatus;
                }
            }
            return true;
        }
        if (option.Equals("server-weapon-set", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (!int.TryParse(value, out var slot) || slot is < 1 or > 5)
                { message = "Use set server-weapon-set <1..5>."; return true; }
                RequestNetworkWeapon(slot - 1);
                message = $"Requested weapon set {slot}.";
            }
            catch (Exception error) { message = error.Message; }
            return true;
        }
        if (option.Equals("server-fx", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var (fxReference, reason) in _particles.ObjectEffects.Pending)
                EngineLog.WriteLine($"Network FX pending: ref {fxReference}; {reason}");
            foreach (var (generation, reason) in _particles.CreatureEffects.Pending)
                EngineLog.WriteLine($"Creature FX pending: generation {generation}; {reason}");
            foreach (var (order, reason) in _particles.ReceivedEffects.Pending)
                EngineLog.WriteLine($"Received FX creation pending: work {order}; {reason}");
            message = $"{_particles.ObjectEffects.ActiveCount} active received FX; {_particles.ObjectEffects.Pending.Count} waiting for decoded inputs; " +
                $"{_particles.CreatureEffects.ActiveCount} active creature FX; {_particles.CreatureEffects.Pending.Count} pending creature FX; " +
                $"{_particles.ReceivedEffects.ActiveCount} active client-local creations; {_particles.ReceivedEffects.StartedCount} started; {_particles.ReceivedEffects.Pending.Count} pending creations; " +
                $"combat flashes {_particles.CombatEffects.ActiveCount} active/{_particles.CombatEffects.StartedCount} started; " +
                $"blood bursts {_particles.BloodEffects.ActiveCount} active/{_particles.BloodEffects.StartedCount} started; " +
                $"deflection bursts {_particles.DeflectionEffects.ActiveCount} active/{_particles.DeflectionEffects.StartedCount} started; " +
                $"creature ground markers {_particles.CreatureMarkers.Markers.Count}";
            return true;
        }
        if (option.Equals("server-drops", StringComparison.OrdinalIgnoreCase))
        {
            var objects = _networkPresentation?.GameplayObjects.Objects.Values.Where(obj => obj.Drop is not null).ToArray() ?? [];
            foreach (var obj in objects)
                EngineLog.WriteLine($"Network drop: ref {obj.Reference}, resource {obj.Placement.TypeId}, tile {obj.Drop!.Value.Position}, height {obj.Drop.Value.Height:0.###}, flying {obj.Drop.Value.IsFlying}, pickable {obj.Drop.Value.IsPickable}.");
            message = $"{objects.Length} received ground items; {_particles.ObjectSparkles.ActiveCount} with world sparkles; {_doors.NetworkInteractionStatus}";
            return true;
        }
        if (!option.Equals("server-interact", StringComparison.OrdinalIgnoreCase)) return false;
        if (_networkMovement is null || !NetworkWorldReady)
        { message = "Network interactions wait for a bound participant world and model."; return true; }
        if (value.Equals("status", StringComparison.OrdinalIgnoreCase))
        { message = _networkMovement.InteractionStatus; return true; }
        if (!uint.TryParse(value, out var reference))
        { message = "Use set server-interact <runtime object reference|status>."; return true; }
        try
        {
            _networkMovement.Interact(reference);
            message = _networkMovement.InteractionStatus;
        }
        catch (Exception error) { message = "Network interaction: " + error.Message; }
        return true;
    }
}
