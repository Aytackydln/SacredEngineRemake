using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Engine.Multiplayer;
using Sacred.GameplayHost.World;
using Sacred.Inventory.Actors;
using Sacred.Network.Gameplay;
using Sacred.World.Networking;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class InGameScene
{
    private sealed record OfflineSceneSnapshot(SceneModel? PlayerModel, SacredGameActor? PortraitPlayer,
        SacredGameActor? EquipmentPlayer, SacredGameActor[] Party, bool HudVisible, Vector2 Position);

    private Task<SacredNetworkWorldBinding>? _networkWorldLoad;
    private NetworkScenePresentation? _networkPresentation;
    private OfflineSceneSnapshot? _offlineScene;
    private string? _networkBindingError;

    internal string BindNetworkWorld(GoldWorldReplica replicas)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_networkPresentation is not null || _networkWorldLoad is not null)
            throw new InvalidOperationException("A network world is already bound or loading.");
        _networkBindingError = null;
        _networkWorldLoad = SacredNetworkWorldBinding.LoadAsync(_worldArchive, replicas);
        return "loading confirmed native sectors for scene binding";
    }

    private void AttachCompletedNetworkWorld()
    {
        if (_networkWorldLoad is not { IsCompleted: true } load) return;
        _networkWorldLoad = null;
        SacredNetworkWorldBinding? world = null;
        try
        {
            world = load.GetAwaiter().GetResult();
            if (!world.IsCurrentSession) throw new InvalidOperationException("The network session ended while its terrain loaded.");
            AttachNetworkWorld(world);
        }
        catch (Exception error)
        {
            if (_networkPresentation is { } presentation) DetachNetworkWorld(presentation);
            else world?.Dispose();
            _networkBindingError = "Network scene binding failed: " + error.Message;
            EngineLog.WriteLine(_networkBindingError);
        }
    }

    private void AttachNetworkWorld(SacredNetworkWorldBinding world)
    {
        var offline = new OfflineSceneSnapshot(_scene.Models[0], _scene.Portraits.Player, _scene.EquipmentUi.Actor,
            _scene.Portraits.Party.Members.ToArray(), _scene.Hud!.Visible, PlayerWorldPosition);
        if (_networkClient is { IsFirstHostApproved: true } host)
            world.IsMinimalHostApproved = () => host.IsFirstHostApproved;
        var objects = new SacredNetworkObjectWorld(world, _assets, _networkClient, EngineLog.WriteLine);
        try
        {
            _networkPresentation = new(world, _assets, _scene)
            {
                GameplayObjects = objects,
                DeathEffects = _particles.ReceivedEffects,
                HasClearThreatPath = (source, target) => _networkMovement?.HasClearThreatPath(source, target) == true
            };
        }
        catch
        {
            objects.Dispose();
            throw;
        }
        _offlineScene = offline;
        _combatActions.Reset();
        _inputController.OfflineCombat?.ClearPresentation();
        _particles.ActorEffects.Clear();
        _scene.Portraits.ClearPlayer();
        _scene.Hud!.Visible = false;
        _scene.EquipmentUi.ClearActor();
        _scene.Portraits.Party.Clear();
        _inputController.SuspendGameplayInput();
        ResetLocalPosition(world.LocalPosition);
        _doors.BindGameplayWorld(objects);
        _inventoryInput.WeaponSlotSelected = SelectNetworkWeapon;
        if (_networkClient is { } client)
        {
            _networkMovement = new(_camera, world, _worldStreamer, client, _window.Input, _doors, _worldArchive, _scene.Indoor)
            {
                ControllerInteractionPressed = _inputController.ControllerInteractionPressed,
                HasRangedWeapon = _networkPresentation.Targeting.HasRangedWeapon,
                CurrentAttackTarget = () => _networkPresentation?.Targeting.AttackTarget,
                ResolveMeleeProfile = target => NetworkMeleeProfile.Resolve(_assets, world, target),
                ResolveAttackTarget = reference => _networkPresentation?.Targeting.ResolveAttackTarget(reference),
                ResolveMeleeDamage = new NetworkMeleeDamage(_assets, world).Resolve,
                SelectAttackTarget = (pointer, width, height) =>
                    _networkPresentation?.Targeting.SelectPointedAttackTarget(_camera, pointer, width, height)
            };
        }
        EngineLog.WriteLine($"Network scene bound: player {world.PlayerSlot}, {world.Sectors.Count} authored sectors, {world.WorldObjects.Count()} world replicas; local movement awaits native sending.");
    }

    private void DetachNetworkWorld(NetworkScenePresentation view)
    {
        _doors.BindGameplayWorld(null);
        view.Dispose();
        _networkPresentation = null;
        _inventoryInput.WeaponSlotSelected = null;
        _weaponSwitch = null;
        _networkMovement?.Stop();
        _networkMovement = null;
        _window.SetHandCursor(false);
        var offline = _offlineScene!;
        if (offline.PlayerModel is { } previous) _scene.SetModel(0, previous);
        _scene.Portraits.ClearPlayer();
        if (offline.PortraitPlayer is { } actor) _scene.Portraits.BindPlayer(actor);
        _scene.Portraits.Party.Clear();
        foreach (var member in offline.Party) _scene.Portraits.Party.Add(member);
        _scene.EquipmentUi.ClearActor();
        if (offline.EquipmentPlayer is { } equipmentActor) _scene.EquipmentUi.Bind(equipmentActor);
        ClearNetworkSceneEffects();
        _scene.Hud!.Visible = offline.HudVisible;
        _scene.Hud.WeaponSets = null;
        _scene.Hud.SelectedWeaponSlot = 0;
        _scene.Hud.SelectedCombatArtSlot = 0;
        _scene.MainQuestDirection = null;
        _scene.Minimap.PlayerPosition = null;
        _scene.Minimap.DifficultyDisplayName = "Silver";
        ResetLocalPosition(offline.Position);
        _offlineScene = null;
    }

    private void ClearNetworkSceneEffects()
    {
        _worldLighting.SetNetworkDayFraction(null);
        _weather.Clear();
        _sectorWeather.Clear();
        _weatherEffects.Clear();
        _weatherPreview = false;
        _weatherNetworkRevision = -1;
        _camera.SetShakeOffset(Vector2.Zero);
        _particles.ObjectEffects.Clear();
        _particles.ProjectileEffects.Clear();
        _particles.ActorEffects.Clear();
        _particles.CreatureEffects.Clear();
        _particles.ReceivedEffects.Clear();
        _particles.CombatEffects.Clear();
        _particles.BloodEffects.Clear();
        _particles.DeflectionEffects.Clear();
        _particles.CreatureMarkers.Clear();
    }

    private void DisposeNetworkBinding()
    {
        _networkMovement?.Stop();
        _doors.BindGameplayWorld(null);
        _networkPresentation?.Dispose();
        _networkPresentation = null;
        _offlineScene = null;
        if (_networkWorldLoad is not { } load) return;
        _networkWorldLoad = null;
        // The scene no longer claims the result, regardless of how the load completes.
        _ = load.ContinueWith(completed =>
        {
            if (completed.IsCompletedSuccessfully) completed.Result.Dispose();
            else _ = completed.Exception;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
