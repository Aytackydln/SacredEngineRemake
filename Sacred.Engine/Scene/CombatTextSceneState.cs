using System.Collections.Generic;
using System.Numerics;
using Sacred.GameplayHost.World;

namespace Sacred.Engine.Scene;

public sealed class CombatTextSceneState
{
    public IReadOnlyList<CombatDamageText> Damage { get; internal set; } = [];
    public int DrawnCount { get; internal set; }
    public CreatureHoverReadout? HoveredCreature { get; internal set; }
    public int DrawnCreatureResistanceIcons { get; internal set; }
    public IReadOnlyList<WorldTextReadout> WorldText { get; internal set; } = [];
    public int DrawnWorldText { get; internal set; }
    public long DroppedWorldText { get; internal set; }
    public IReadOnlyList<GameplayHudNotice> HudNotices { get; internal set; } = [];
    public int DrawnHudNotices { get; internal set; }
    public IReadOnlyList<GameplayHudNotice> ChatLines { get; internal set; } = [];
    public int DrawnChatLines { get; internal set; }
    public long DragDropClears { get; internal set; }
}

public sealed record CombatDamageText(SceneModel Model, ushort Amount, float AgeSeconds);
public sealed record CreatureHoverReadout(string Name, int Current, int Maximum, ushort Level,
    Vector4 Protection, uint LevelColor)
{
    public string ClassName { get; init; } = "";
    public float HealthFraction => System.Math.Clamp((float)(Current / (1.0 + Maximum)), 0, 1);
}
