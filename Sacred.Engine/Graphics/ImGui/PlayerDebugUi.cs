using Sacred.Engine.Scene.InGame;

namespace Sacred.Engine.Graphics.ImGui;

internal static class PlayerDebugUi
{
    public static void ApplyLightingRequest(DebugUiControlState controls, InGameScene? scene)
    {
        if (controls.RequestedWorldLightingMode is { } worldLightingMode)
        {
            controls.RequestedWorldLightingMode = null;
            scene?.SetWorldLightingMode(worldLightingMode);
        }
    }

    public static void ApplyParticleQualityRequest(DebugUiControlState controls, InGameScene? scene)
    {
        if (controls.RequestedParticleQuality is { } particleQuality)
        {
            controls.RequestedParticleQuality = null;
            scene?.SetParticleQuality(particleQuality);
        }
    }

    public static void ApplyPlayerRequests(DebugUiControlState controls, InGameScene? scene)
    {
        if (controls.RequestedCollisionMode is { } collisionMode)
        {
            controls.RequestedCollisionMode = null;
            scene?.SetCollisionMode(collisionMode);
        }

        if (controls.RequestedPlayerMovementSpeedMultiplier is { } movementSpeedMultiplier)
        {
            controls.RequestedPlayerMovementSpeedMultiplier = null;
            scene?.SetPlayerMovementSpeedMultiplier(movementSpeedMultiplier);
        }

        if (controls.RequestedPlayerEquipmentRemoval is { } equipmentSlot)
        {
            controls.RequestedPlayerEquipmentRemoval = null;
            scene?.RemovePlayerEquipment(equipmentSlot);
        }

        if (controls.RequestedPlayerRemoveAllEquipment)
        {
            controls.RequestedPlayerRemoveAllEquipment = false;
            scene?.RemoveAllPlayerEquipment();
        }

        if (controls.RequestedPlayerItemSet is { } itemSet)
        {
            controls.RequestedPlayerItemSet = null;
            scene?.EquipPlayerItemSet(itemSet);
        }

        if (controls.RequestedPlayerCharacter is { } characterEntryId)
        {
            controls.RequestedPlayerCharacter = null;
            scene?.SelectPlayerCharacter(characterEntryId);
        }

        while (controls.ParticleRequests.TryDequeue(out var particleRequest))
            scene?.ExecutePlayerParticleRequest(particleRequest);

        if (controls.RequestedPlayerLevel is { } playerLevel)
        {
            controls.RequestedPlayerLevel = null;
            scene?.SetPlayerLevel(playerLevel);
        }
        if (controls.RequestedAllCombatArtsLevelOne)
        {
            controls.RequestedAllCombatArtsLevelOne = false;
            scene?.SetAllCombatArtsLevelOne();
        }
    }

    public static void Synchronize(DebugUiControlState controls, InGameScene? scene, SacredGameSaveState defaults)
    {
        controls.WorldLightingMode =
            scene?.WorldLightingMode ?? defaults.WorldLightingMode;
        controls.ParticleQuality = scene?.ParticleQuality ?? defaults.ParticleQuality;
        controls.ParticleSimulation = scene?.ParticleSimulation ?? defaults.ParticleSimulation;
        controls.CollisionMode = scene?.CollisionMode ?? CollisionCheatMode.Walk;
        controls.PlayerMovementSpeedMultiplier =
            scene?.PlayerMovementSpeedMultiplier ?? defaults.PlayerMovementSpeedMultiplier;
        controls.Player = scene?.CreatePlayerDebugPanelState();
        controls.PlayerParticles = scene?.CreatePlayerParticlePanelState();
    }
}
