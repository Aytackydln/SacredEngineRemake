using System.Text.Json;
using Sacred.Core.Runtime;
using Sacred.GameplayHost.Runtime;

internal static class StartupExperienceChecks
{
    public static int Run(string root)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "docs/game-server/evidence/native-creature-startup-experience.json")));
        var argument = fixture.RootElement.GetProperty("first_argument").GetInt32();
        uint previous = 0;
        foreach (var expected in fixture.RootElement.GetProperty("values").EnumerateArray())
        {
            if (argument > 100)
            {
                try { SacredStartupExperience.AtLevel((ushort)argument); throw new Exception("Uncompared legacy power accepted."); }
                catch (NotSupportedException) { argument++; continue; }
            }
            var actual = SacredStartupExperience.AtLevel((ushort)argument);
            if (actual != expected.GetUInt32()) throw new Exception($"Original PC=24 experience argument {argument}: {actual} != {expected}.");
            var middle = previous + (actual - previous) / 2;
            if (SacredStartupExperience.LevelFraction((ushort)argument, previous) != 0 ||
                SacredStartupExperience.LevelFraction((ushort)argument, middle) != 0.5f ||
                SacredStartupExperience.LevelFraction((ushort)argument, actual) != 1)
                throw new Exception($"Portrait XP progress differs at native level {argument}.");
            previous = actual;
            argument++;
        }
        return argument - 1;
    }
}
