using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Sacred.Core.CombatArts;
using Sacred.Core.Pak.Creature;
using Sacred.Core.Runtime;
using Sacred.Engine.Animation;
using Sacred.Engine.Assets;
using Sacred.GameplayHost.World;
using Sacred.Granny.Animation;
using Sacred.Particles;
using Sacred.World;
using Sacred.World.Geometry;
using Sacred.World.Particles;

namespace Sacred.Engine.Scene.InGame;

/// <summary>Plays local combat actions and tracks combat readiness from actions and nearby threats.</summary>
internal sealed class PlayerCombatActions(AssetManager assets, WorldParticleSystem particles, WorldElevationSampler elevation)
{
    private readonly Dictionary<(string Model, uint Motion), Task<GrnAnimationClip?>> _motions = [];
    private readonly PlayerCombatEffects _effects = new(particles);
    private PlayerCombatContext? _context;
    private Pending? _pending;
    private CharacterAnimationState? _playing;
    private CharacterAnimationState? _attack;
    private Action? _attackContact;
    private float _remaining;
    private Pending? _release;
    private float _releaseIn;
    private ushort _playingCode;
    private float _fightRemaining;
    private float? _vampireRemaining;
    private Sacred.Inventory.Actors.SacredGameActor? _formOwner;
    private float _changeFormIn;
    private Pending? _changeForm;
    internal Action<bool>? ChangeVampireForm { get; set; }
    internal Func<float>? DayFraction { get; set; }
    private uint? _aggroSource;
    public string Status { get; private set; } = "Ready: right-click casts; Ctrl+left-click attacks.";
    public bool Active => _pending is not null || _playing is not null || _attack?.CurrentState == CharacterAnimationStateId.Attack;
    public bool InFightMode => Active || _fightRemaining > 0;
    internal uint EffectReleaseCount { get; private set; }
    public uint RingAlpha => SacredCreatureHealthDisplay.Alpha(_fightRemaining);
    public string Diagnostics => $"{Status}; active {Active}; combat ready {InFightMode}; ring alpha {RingAlpha}; local FX {_effects.Count}; rendered attachments {particles.ActorEffects.ActiveCount}; " +
        $"form time {_vampireRemaining:0.##}; bloodlust {_context?.Model.Bloodlust:P0}; " +
        $"aggro source {_aggroSource?.ToString() ?? "none"}; clip {_context?.Animation.AnimatedMesh?.Playback.LastRequest?.Animation.Name ?? "none"}";

    public void UpdateAggro(uint? source)
    {
        if (source is not null) _fightRemaining = SacredCreatureHealthDisplay.HoverSeconds;
        if (_aggroSource == source) return;
        _aggroSource = source;
        EngineLog.WriteLine(source is { } reference
            ? $"Offline combat threat: creature {reference}."
            : "Offline combat threat cleared.");
    }

    public bool Attack(PlayerCombatContext? context) => Attack(context, default);

    public bool Attack(PlayerCombatContext? context, PlayerCombatRequest request)
    {
        if (context is not { } current) return Report("Player attack waits for character animation loading.");
        Bind(current);
        StopMotion();
        _attack = current.Animation;
        _attackContact = request.Contact;
        _attack.RangedAttack = request.Ranged && !current.IsVampire;
        var speed = PlayerCombatArtRules.AttackSpeed(assets, current);
        _attack.PlayAttack((speed is > 0 ? speed.Value * .01f : 1) * (assets.MovementCalculator?.GlobalAnimationScale ?? 1));
        _fightRemaining = SacredCreatureHealthDisplay.HoverSeconds;
        Status = "Playing ordinary attack.";
        EngineLog.WriteLine($"Debug input: player attack action; local animation; attack speed {speed?.ToString() ?? "unavailable"}%.");
        return true;
    }

    public bool Cast(PlayerCombatContext? context, ushort? code, bool selfTarget, Vector2 target)
    {
        if (context is not { } current) return Report("Player cast waits for character animation loading.");
        Bind(current);
        if (code is not { } selected || !current.Actor.CombatArts.Entries.TryGetValue(selected, out var entry) || entry.TotalLevel == 0)
            return Report("Select a learned combat art in a combat quickslot first.");
        if (selected is VampiressForm.Transform or VampiressForm.Revert)
        {
            if (current.Asset.ItemId != (selected == VampiressForm.Transform ? VampiressForm.Knight : VampiressForm.Vampire))
                return Report($"Combat art {selected} requires the opposite Vampiress form.");
            selfTarget = true;
            target = current.Model.DepthAnchor;
        }
        var plan = PlayerCombatArtRules.Select(assets, current, selected, entry.Kind, selfTarget, out var castSpeed);
        if (plan is not { } motion)
            return Report($"Combat art {selected}: no supported starter for this form, weapon stance or target. Targeted arts require an eligible creature.");
        StopMotion();
        _pending = new(selected, entry.Kind, motion, castSpeed, selfTarget, target, Load(current.Asset.ModelName, motion.Motion), current, entry.TotalLevel);
        _fightRemaining = SacredCreatureHealthDisplay.HoverSeconds;
        Status = $"Loading combat art {selected}, motion {motion.Motion}.";
        EngineLog.WriteLine($"Debug input: player cast {selected}; rank {entry.TotalLevel}; motion {motion.Motion}; target {(selfTarget ? "self" : "world")}; local.");
        return true;
    }

    public void Update(PlayerCombatContext? context, float seconds)
    {
        if (context is not { } current) return;
        Bind(current);
        if (_release is { } release && (_releaseIn -= MathF.Max(0, seconds)) <= 0)
        {
            var height = TerrainElevationProjection.ScreenHeight(elevation.SampleHeightOrZero(release.Target)) /
                (particles.Catalogue.Projection.HeightFactor * particles.Catalogue.Projection.VerticalScale);
            _effects.Release(release.Code, release.Kind, release.Target, height,
                assets.Catalog.GetItem(current.Asset.ItemId)?.ModelDesc.BlockRadius, -_releaseIn - MathF.Max(0, seconds));
            EffectReleaseCount++;
            Status = $"CA {release.Code}: released level-1 visual effects.";
            _release = null;
        }
        var elapsed = MathF.Max(0, seconds);
        if (_changeForm is { } transition && (_changeFormIn -= elapsed) <= 0)
        {
            _changeForm = null;
            var vampire = transition.Code == VampiressForm.Transform;
            _vampireRemaining = vampire ? VampiressForm.Duration(transition.Rank, DayFraction?.Invoke() ?? .5f) : null;
            _effects.Update(current, seconds);
            ChangeVampireForm?.Invoke(vampire);
            EngineLog.WriteLine(vampire ? $"Vampire form entered for {_vampireRemaining:0.##} seconds." : "Knight form restored.");
            return;
        }
        if (_vampireRemaining is { } timeLeft)
        {
            _vampireRemaining = timeLeft - elapsed;
            if (_vampireRemaining <= 0 && _pending?.Code != VampiressForm.Revert && _changeForm is null)
            {
                _vampireRemaining = null;
                StopMotion();
                ChangeVampireForm?.Invoke(false);
                EngineLog.WriteLine("Vampire form expired. Knight form restored.");
                return;
            }
        }
        if (_playing is not null && (_remaining -= MathF.Max(0, seconds)) <= 0)
        { _playing.StopNpcAnimation(); _playing = null; Status = $"CA {_playingCode}: animation finished."; }
        if (_attack?.AttackContactReached == true && _attackContact is { } contact)
        {
            _attackContact = null;
            contact();
        }
        if (_attack is not null && _attack.CurrentState != CharacterAnimationStateId.Attack)
        { _attack = null; Status = "Attack animation finished."; }
        if (_pending is { } pending && pending.Load.IsCompleted)
        {
            var clip = pending.Load.GetAwaiter().GetResult();
            if (clip is null && pending.Plan.FallbackMotion is { } fallback && fallback != pending.Plan.Motion)
            {
                _pending = pending with { Plan = pending.Plan with { Motion = fallback, FallbackMotion = null }, Load = Load(current.Asset.ModelName, fallback) };
            }
            else
            {
                _pending = null;
                if (clip is null) Report($"Combat art {pending.Code}: motion {pending.Plan.Motion} is absent from {current.Asset.ModelName}.");
                else Start(pending, clip);
            }
        }
        _effects.Update(current, seconds);
        _fightRemaining = Active ? SacredCreatureHealthDisplay.HoverSeconds :
            SacredCreatureHealthDisplay.Advance(_fightRemaining, MathF.Max(0, seconds));
    }

    private void Start(Pending pending, GrnAnimationClip clip)
    {
        var rate = pending.Plan.Speed;
        var speed = rate * clip.PlaybackSpeedMultiplier * (assets.MovementCalculator?.GlobalAnimationScale ?? 1);
        if (!float.IsFinite(speed) || speed <= 0 || clip.DurationSeconds <= 0)
        { Report($"Combat art {pending.Code}: invalid motion duration or playback speed."); return; }
        var timing = new SacredNpcAnimationTiming(speed, MathF.Min(.2f, pending.Plan.BlendNumerator / rate), 1);
        pending.Context.Animation.PlayNpcAnimation(clip, timing);
        _playing = pending.Context.Animation;
        _playingCode = pending.Code;
        _remaining = clip.DurationSeconds / speed;
        if (pending.Code is VampiressForm.Transform or VampiressForm.Revert)
        {
            _changeForm = pending;
            // Gold 0x51282F and 0x51293D switch at the half-motion boundary.
            _changeFormIn = _remaining * .5f;
        }
        var count = _effects.Start(pending.Code, pending.Kind, PlayerCombatArtRules.CreatureType(assets, pending.Context), pending.CastSpeed, pending.SelfTarget);
        var visual = SacredCombatVisualCatalogue.Find(pending.Kind, pending.Code).FirstOrDefault();
        if (visual is not null)
        { _release = pending; _releaseIn = _remaining * visual.ReleaseProgress; }
        Status = $"CA {pending.Code}: motion {pending.Plan.Motion}; {count} startup FX; release {(_release is null ? "unmapped" : $"in {_releaseIn:0.###}s")}.";
        EngineLog.WriteLine($"Player combat animation: art {pending.Code}; motion {pending.Plan.Motion}; clip {clip.Name}; speed {speed:0.###}; duration {_remaining:0.###}s; startup FX {count}.");
    }

    private void Bind(PlayerCombatContext context)
    {
        if (_context is { } previous && ReferenceEquals(previous.Actor, context.Actor))
        {
            if (!ReferenceEquals(previous.Animation, context.Animation)) StopMotion();
        }
        else
        {
            Reset();
            if (!ReferenceEquals(_formOwner, context.Actor))
            {
                _formOwner = context.Actor;
                _vampireRemaining = null;
            }
        }
        _context = context;
    }

    public void Reset()
    {
        StopMotion();
        _context = null;
        _fightRemaining = 0;
        _aggroSource = null;
        _effects.Clear();
        Status = "Ready: right-click casts; Ctrl+left-click attacks.";
    }

    public void StopMotion()
    {
        _pending = null;
        _release = null;
        _changeForm = null;
        _playing?.StopNpcAnimation();
        _attack?.StopAction();
        _attackContact = null;
        _playing = null;
        _attack = null;
    }

    private Task<GrnAnimationClip?> Load(string model, uint motion)
    {
        if (!_motions.TryGetValue((model, motion), out var load))
            _motions[(model, motion)] = load = LoadCore(model, motion);
        return load;
    }

    private async Task<GrnAnimationClip?> LoadCore(string model, uint motion)
    {
        try { return await assets.LoadNetworkCombatMotionAsync(model, motion, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) { EngineLog.WriteLine($"Player combat motion {motion} unavailable: {error.Message}"); return null; }
    }

    private bool Report(string message)
    { Status = message; EngineLog.WriteLine(message); return false; }

    private sealed record Pending(ushort Code, SacredCombatArtKind Kind, GameplayCombatArtAnimation Plan,
        short CastSpeed, bool SelfTarget, Vector2 Target, Task<GrnAnimationClip?> Load, PlayerCombatContext Context, ushort Rank);
}
