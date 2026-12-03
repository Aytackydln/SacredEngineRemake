using System;
using System.Numerics;
using System.Threading.Tasks;
using Sacred.Engine.Multiplayer;
using Sacred.Granny.Animation;
using Sacred.Network.Gameplay;
using Sacred.Network.Protocol;
using Sacred.World;
using Sacred.World.Networking;

namespace Sacred.Engine.Scene.InGame;

internal sealed class NetworkMeleeInput(SacredCamera camera, SacredNetworkWorldBinding world,
    WorldCollisionResolver collision, ClickToMoveController click, GameServerClientController client)
{
    private GoldReplicatedObject? _target;
    private Task<GrnAnimationClip?>? _loading;
    private Task? _sending;
    private Contact? _contact;
    private (GoldMessage Message, long Instance, int? ReportedHealth, Task Send)? _damage;
    private (uint Type, uint Motion)? _loadingKey;
    private float _swingRemaining;
    private Vector2? _approachedPosition;
    private bool _inPlace;

    public bool Swinging => _swingRemaining > 0;
    public bool HasTarget => _target is not null;
    public Func<uint, GoldReplicatedObject?>? ResolveTarget { get; set; }
    public Func<GoldReplicatedObject, uint, GoldMessage?>? ResolveDamage { get; set; }

    public void Queue(GoldReplicatedObject target, bool inPlace)
    {
        CancelApproach();
        _target = target;
        _inPlace = inPlace;
    }

    public void CancelApproach()
    {
        _target = null;
        _approachedPosition = null;
    }

    public void Advance(float seconds)
    {
        _swingRemaining = MathF.Max(0, _swingRemaining - seconds);
        if (_sending?.IsFaulted == true)
        {
            EngineLog.WriteLine($"Network melee failed: {_sending.Exception!.GetBaseException().Message}");
            _sending = null;
        }
        if (_damage is { Send.IsCompleted: true } damage)
        {
            _damage = null;
            if (!damage.Send.IsCompletedSuccessfully)
                EngineLog.WriteLine($"Network melee contact failed: {damage.Send.Exception?.GetBaseException().Message ?? "send canceled"}.");
            else if (world.Replicas.Objects.TryGetValue(GoldCombatCodec.Decode(damage.Message).ObjectReference, out var victim) &&
                     victim.InstanceVersion == damage.Instance && victim.ReportedHitPoints == damage.ReportedHealth)
                world.Replicas.Apply(GoldGameEventDecoder.Decode(damage.Message));
        }
        if (_contact is not { } contact || _swingRemaining > contact.Remaining ||
            _sending is { IsCompleted: false }) return;
        _contact = null;
        var hero = world.LocalHero;
        if (_sending?.IsCompletedSuccessfully != true || hero.InstanceVersion != contact.HeroInstance ||
            hero.AttackVersion != contact.AttackVersion ||
            ResolveTarget?.Invoke(contact.Target) is not { } target || target.InstanceVersion != contact.TargetInstance ||
            !InReach(SacredNetworkPosition.ToTiles(target.BaseState), contact.Reach, camera.WorldCenter))
            return;
        try
        {
            if (ResolveDamage?.Invoke(target, contact.WeaponType) is { } hit)
                _damage = (hit, target.InstanceVersion, target.ReportedHitPoints,
                    client.SendMeleeContactAsync(hit, hero.InstanceVersion, target.InstanceVersion));
        }
        catch (Exception error)
        {
            EngineLog.WriteLine($"Network melee contact failed: {error.Message}");
        }
    }

    public void Prepare(GoldReplicatedObject? current, NetworkMeleeProfile? profile)
    {
        if (_target is not { } target || Swinging) return;
        if (current is null || current.InstanceVersion != target.InstanceVersion ||
            current.BaseState.ObjectReference != target.BaseState.ObjectReference || profile is null)
        {
            if (profile is null && current is not null)
                EngineLog.WriteLine($"Network melee: no supported weapon and motion for ref {target.BaseState.ObjectReference}.");
            click.StopMoving();
            camera.StopMoving();
            CancelApproach();
            return;
        }
        var position = SacredNetworkPosition.ToTiles(current.BaseState);
        if (InReach(position, profile.Reach, camera.WorldCenter))
        {
            click.StopMoving();
            camera.StopMoving();
            camera.RotateToward(position - camera.WorldCenter);
        }
        else if (_inPlace)
        {
            EngineLog.WriteLine($"Network melee: ref {target.BaseState.ObjectReference} is outside in-place reach.");
            CancelApproach();
        }
        else if (_approachedPosition != position)
        {
            _approachedPosition = position;
            if (!TryApproach(position, profile.Reach)) CancelApproach();
        }
        else if (!click.HasRoute)
            CancelApproach();
    }

    public void Publish(GoldReplicatedObject? current, NetworkMeleeProfile? profile, bool stopped)
    {
        if (_target is null || !stopped || current is null || profile is null || Swinging ||
            _sending is { IsCompleted: false } || _damage is not null || _contact is not null ||
            !InReach(SacredNetworkPosition.ToTiles(current.BaseState), profile.Reach, camera.WorldCenter) ||
            !world.TryGetMovementPosition(camera.WorldCenter, out var position)) return;
        // Retain the load for repeated swings with the same model and stance.
        var key = (world.LocalHero.BaseState.ObjectType, profile.Motion);
        if (_loadingKey != key)
        {
            _loadingKey = key;
            _loading = profile.Load();
        }
        if (_loading is not { IsCompleted: true }) return;
        CancelApproach();
        try
        {
            var clip = _loading.GetAwaiter().GetResult();
            if (clip is null) return;
            var duration = clip.DurationSeconds / (profile.Rate * clip.PlaybackSpeedMultiplier * profile.PlaybackFactor);
            if (!float.IsFinite(duration) || duration <= 0) return;
            var hero = world.LocalHero;
            var facing = camera.CharacterFacingUnitVector == Vector2.Zero ? hero.FacingBits ?? hero.BaseState.Word28 :
                SacredNetworkFacing.FromTileDirection(camera.CharacterFacingUnitVector);
            GoldMessage message = GoldCombatCodec.CreateOwnedMelee(world.PlayerSlot, position, profile.Motion, profile.Rate, facing);
            _sending = client.SendOwnedMeleeAsync(message, hero.InstanceVersion);
            if (_sending.IsCompleted) _sending.GetAwaiter().GetResult();
            world.Replicas.Apply(GoldGameEventDecoder.Decode(message));
            _swingRemaining = duration;
            var tail = clip.BowReleaseTailFraction > 0 ? MathF.Min(1, clip.BowReleaseTailFraction) : .5f;
            _contact = new(current.BaseState.ObjectReference, current.InstanceVersion, hero.InstanceVersion,
                world.LocalHero.AttackVersion, profile.Reach, profile.WeaponType, duration * tail);
            EngineLog.WriteLine($"Network melee: ref {world.PlayerSlot} swings toward {current.BaseState.ObjectReference}, motion {profile.Motion}, rate {profile.Rate:0.###}.");
        }
        catch (Exception error)
        {
            EngineLog.WriteLine($"Network melee failed: {error.Message}");
            _sending = null;
            _loadingKey = null;
        }
    }

    private sealed record Contact(uint Target, long TargetInstance, long HeroInstance, long AttackVersion,
        int Reach, uint WeaponType, float Remaining);

    private bool InReach(Vector2 target, int reach, Vector2 origin) =>
        MathF.Round(Vector2.Distance(origin, target) * SacredNetworkPosition.NativeUnitsPerTile) <= reach &&
        collision.CanMoveDirectly(origin, target);

    private bool TryApproach(Vector2 target, int reach)
    {
        var path = new WorldClickPathFinder(collision);
        var direction = camera.WorldCenter - target;
        var angle = MathF.Atan2(direction.Y, direction.X);
        var radius = (reach - 15) / SacredNetworkPosition.NativeUnitsPerTile;
        for (var index = 0; index < 16; index++)
        {
            var step = index % 2 == 0 ? index / 2 : -(index + 1) / 2;
            var heading = angle + step * MathF.Tau / 16;
            var point = target + radius * new Vector2(MathF.Cos(heading), MathF.Sin(heading));
            if (!collision.CanOccupy(point) || !InReach(target, reach, point) ||
                !path.TryFindRoute(camera.WorldCenter, point, camera.Zoom, out var route) || route.Count == 0 ||
                !InReach(target, reach, route[^1])) continue;
            click.NavigateTo(camera, collision, route[^1], CollisionCheatMode.Walk);
            return true;
        }
        EngineLog.WriteLine("Network melee: no reachable standing position for the selected creature.");
        return false;
    }
}
