using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Sacred.Engine.Graphics.GameUi;
using Sacred.Inventory.Actors;
using Sacred.Inventory.Stats;
using Sacred.UI.Character;
using Sacred.UI.Inventory;
using Sacred.UI.Textures;

namespace Sacred.Engine.Graphics.Hud;

/// <summary>Draws the character sheet in the statistics component above the equipment slots.</summary>
internal static class Dx12PlayerStatsPanel
{
    private const uint HeadingColor = 0xFF9FC9F2;
    private const uint LabelColor = 0xFFD0DFE9;
    private const uint ValueColor = 0xFFFFFFFF;

    public static void Build(PlayerStatsLayout layout, SacredGameActor actor, CharacterStatLabels labels,
        GameUiDrawList draw, GameUiFont font,
        IReadOnlyDictionary<string, int> textures, Vector2 origin, float scale, short? attackSpeed)
    {
        var artwork = new Dx12UiArtwork(draw, textures, origin, scale);
        draw.PushClipRect(origin, origin + new Vector2(PlayerStatsLayout.Width, PlayerStatsLayout.Height) * scale, true);
        foreach (var background in layout.Backgrounds)
            artwork.Draw(background.Art, background.Position, 0x9FFFFFFF, background.Size);
        draw.AddRectFilled(origin + new Vector2(0, 23) * scale,
            origin + new Vector2(PlayerStatsLayout.Width, PlayerStatsLayout.Height) * scale, 0x85090604);
        DrawValues(actor, labels, draw, font, origin, scale, artwork, layout.ElementIcons, attackSpeed);
        draw.PopClipRect();
        foreach (var decoration in layout.Decorations) artwork.Draw(decoration.Art, decoration.Position);
        artwork.Draw(layout.CloseButton, layout.CloseBounds.Position);
    }

    private static void DrawValues(SacredGameActor actor, CharacterStatLabels labels, GameUiDrawList draw,
        GameUiFont font, Vector2 origin, float scale, Dx12UiArtwork artwork, IReadOnlyDictionary<int, UiTextureRegion> elementIcons,
        short? attackSpeed)
    {
        var progression = actor.Progression;
        var stats = actor.TotalStats;
        var gear = actor.EquipmentStats;
        var health = actor.Character.Health;
        var className = actor.CharacterClass switch
        {
            SacredCharacterClass.BattleMage => "Battle Mage",
            SacredCharacterClass.DarkElf => "Dark Elf",
            SacredCharacterClass.WoodElf => "Wood Elf",
            _ => actor.CharacterClass.ToString()
        };
        if (progression.Template is { ItemType: >= 1 and <= 9 } template)
            className = labels.Text((int)template.ItemType, className);
        Text(className, 12, 26, 160, HeadingColor, 18);
        Pair(labels.Text(1070, "Level"), Number(progression.Level), 174, 244, 28);
        var hitPoints = health.CurrentHitPoints is { } current && health.MaximumHitPoints is { } maximumHealth
            ? $"{Count(current)} / {Count(maximumHealth)}"
            : health.Fraction.ToString("P0", CultureInfo.CurrentCulture);
        Pair(labels.Text(1073, "Health"), hitPoints, 12, actor.Movement is null ? 244 : 122, 49);
        if (actor.Movement is { } movement)
            Pair(labels.Text(1101, "Movement Speed"), $"{Number(movement.Percent)}%", 134, 244, 49);
        Pair(labels.Text(1071, "Experience"), Count(progression.Experience), 12, 122, 66);
        Pair(labels.Text(1082, "Gold"), Count(progression.Gold), 134, 244, 66);

        Heading(labels.Text(1145, "Attributes"), 86);
        for (var index = 0; index < 6; index++)
        {
            var stat = (SacredActorStat)index;
            Pair(labels.Attribute(stat), Number(stats[stat]), 12, 244, 104 + 14 * index);
        }
        Heading("Equipment combat", 193);
        Pair(labels.Text(1074, "Attack"), Number(gear[SacredActorStat.Attack]), 12, 122, 212);
        Pair(labels.Text(1075, "Defense"), Number(gear[SacredActorStat.Defense]), 134, 244, 212);
        Pair(labels.Text(1100, "Attack Speed"), attackSpeed is { } speed ? $"{Number(speed)}%" : "—", 12, 122, 229);
        Text(labels.Text(1076, "Damage"), 102, 246, 76, LabelColor, right: true);
        Text(labels.Text(1077, "Resistance"), 178, 246, 66, LabelColor, right: true);
        for (var element = 0; element < CombatElementIcons.Count; element++)
        {
            var y = 262 + 14 * element;
            var minimum = Number(gear[SacredActorStat.PhysicalDamageMinimum + element]);
            var maximum = Number(gear[SacredActorStat.PhysicalDamageMaximum + element]);
            var color = ItemDescriptionPopupLayout.ToAbgr(ItemDescriptionColors.Modifier((ushort)(801 + element)));
            Text(labels.Text(1078 + element, ElementNames[element]), 12, y, 57, color);
            artwork.Draw(elementIcons[CombatElementIcons.Damage(element)], new(73, y), size: new Vector2(14));
            Text($"{minimum} - {maximum}", 91, y, 87, ValueColor, right: true);
            artwork.Draw(elementIcons[CombatElementIcons.Resistance(element)], new(190, y), size: new Vector2(14));
            Text(Number(stats[SacredActorStat.PhysicalProtection + element]), 208, y, 36, ValueColor, right: true);
        }
        Heading(labels.Text(1096, "Skills"), 319);
        if (progression.RemainingSkillPoints != 0)
            Text($"{Count(progression.RemainingSkillPoints)} points available", 124, 319, 120, HeadingColor, right: true);
        var skillIndex = 0;
        foreach (var (skill, rank) in actor.InherentStats.Skills.OrderBy(entry => entry.Key))
        {
            var left = skillIndex < 4 ? 12 : 134;
            var total = stats.Skills.GetValueOrDefault(skill, rank);
            Pair(labels.Skill(skill), Number(total), left, left + 110, 337 + 13 * (skillIndex % 4), 12);
            skillIndex++;
        }

        void Heading(string text, float y)
        {
            Text(text, 12, y, 160, HeadingColor, 15);
            draw.AddLine(origin + new Vector2(12, y + 16) * scale, origin + new Vector2(244, y + 16) * scale,
                0x886B99BB, MathF.Max(1, scale));
        }

        void Pair(string label, string value, float left, float right, float y, float size = 14)
        {
            var width = right - left;
            var valueWidth = MathF.Min(font.CalcTextSizeA(size, float.MaxValue, 0, value).X, width * .62f);
            Text(label, left, y, width - valueWidth - 5, LabelColor, size);
            Text(value, right - valueWidth, y, valueWidth, ValueColor, size, right: true);
        }

        void Text(string text, float x, float y, float width, uint color, float size = 14, bool right = false)
        {
            var measured = font.CalcTextSizeA(size, float.MaxValue, 0, text).X;
            var fit = measured > width ? width / measured : 1;
            var offset = right ? width - measured * fit : 0;
            draw.AddText(font, size * fit * scale, origin + new Vector2(x + offset, y) * scale, color, text);
        }
    }

    private static readonly string[] ElementNames = ["Physical", "Fire", "Magic", "Poison"];
    private static string Count(long value) => value.ToString("N0", CultureInfo.CurrentCulture);
    private static string Number(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
}
