using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Assets.Paks.Models;
using Sacred.Granny.Animation;
using Sacred.Inventory.Actors;

namespace Sacred.Engine.Assets;

internal sealed class PlayerAnimationCache(ModelsPakArchive archive, int initialCapacity)
{
    private readonly Dictionary<string, PlayerCharacterAnimations?> _playerCharacterAnimations =
        new(initialCapacity, StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _playerAnimationLock = new(1, 1);

    public async Task<PlayerCharacterAnimations?> LoadAsync(
        string modelName, CharacterMotionWeaponStyle weaponStyle,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"{modelName}:{weaponStyle}";
        await _playerAnimationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_playerCharacterAnimations.TryGetValue(cacheKey, out var cached))
                return cached;
        }
        finally
        {
            _playerAnimationLock.Release();
        }

        var animation = await LoadPlayerCharacterAnimationsCoreAsync(
            modelName,
            weaponStyle,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        await _playerAnimationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_playerCharacterAnimations.TryGetValue(cacheKey, out var cached))
                return cached;

            _playerCharacterAnimations.Add(cacheKey, animation);
        }
        finally
        {
            _playerAnimationLock.Release();
        }

        return animation;
    }

    private async Task<PlayerCharacterAnimations?> LoadPlayerCharacterAnimationsCoreAsync(
        string modelName,
        CharacterMotionWeaponStyle weaponStyle,
        CancellationToken cancellationToken)
    {
        var idleTask = archive.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Idle, weaponStyle, cancellationToken);
        var walkTask = archive.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Walk, weaponStyle, cancellationToken);
        var runTask = archive.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Run, weaponStyle, cancellationToken);
        var defendTask = archive.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Defend, weaponStyle, cancellationToken);
        var attackTask = archive.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.Attack, weaponStyle, cancellationToken);
        var fightingIdleTask = archive.LoadCharacterAnimationAsync(
            modelName, CharacterMotionKind.FightingIdle, weaponStyle, cancellationToken);
        await Task.WhenAll(idleTask, walkTask, runTask, defendTask, attackTask, fightingIdleTask).ConfigureAwait(false);

        var idle = await idleTask.ConfigureAwait(false) ??
            await archive.LoadDefaultCharacterAnimationAsync(modelName, cancellationToken).ConfigureAwait(false);
        if (idle is null)
            return null;

        return new PlayerCharacterAnimations(
            idle,
            await walkTask.ConfigureAwait(false) ?? idle,
            await runTask.ConfigureAwait(false) ?? await walkTask.ConfigureAwait(false) ?? idle,
            await defendTask.ConfigureAwait(false) ?? idle,
            await attackTask.ConfigureAwait(false) ?? idle)
        { FightingIdle = await fightingIdleTask.ConfigureAwait(false) };
    }

    public void ClearForShutdown()
    {
        _playerAnimationLock.Wait();
        _playerCharacterAnimations.Clear();
    }
}
