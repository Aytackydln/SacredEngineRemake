using Sacred.Core.World.Sector;

namespace Sacred.GameplayHost.World;

/// <summary>The presentation portion of cEventWeather ENTERSECTOR (kind 10).
/// Gold's butterfly factory at 0x419F84 has all send flags clear, and 0x41A19E
/// excludes the event from multiplayer forwarding.</summary>
public static class WorldSectorEntryWeather
{
    public static int CountButterflyEntries(SectorEnvironmentLayout environment)
    {
        if ((byte)environment.WeatherValid == 0) return 0;
        var entries = 0;
        for (var index = 0; index < 4; index++)
            if (environment.Weather[index].Type == SectorWeatherKind.Butterflies) entries++;
        return entries;
    }
}
