using System.Globalization;

namespace VdReplay.Core.Charting;

/// <summary>Róg wykresu, w którym stoi zegar replayu.</summary>
public enum ClockCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>Zegar replayu na wykresie (data + godzina z czasu replayu, w strefie wykresu <see cref="MarketTime.Display"/>). Domyślnie wyłączony, prawy dolny róg, 24 h.</summary>
public sealed class ChartClockSettings
{
    public const int MinFont = 8, MaxFont = 28;
    public bool Enabled { get; set; }
    public ClockCorner Corner { get; set; } = ClockCorner.BottomRight;
    public bool Hour24 { get; set; } = true;
    public int FontSize { get; set; } = 12;

    public void Normalize()
    {
        if (!Enum.IsDefined(Corner)) Corner = ClockCorner.BottomRight;
        FontSize = Math.Clamp(FontSize, MinFont, MaxFont);
    }
}

public static class ChartClock
{
    /// <summary>„04.03.2026 15:12:30 Warsaw” (24 h) albo „04.03.2026 03:12:30 PM Warsaw” (12 h); czas z epoch UTC w strefie <paramref name="tz"/>.</summary>
    public static string Format(long epochSeconds, TimeZoneInfo tz, bool hour24)
    {
        var t = MarketTime.ToZone(epochSeconds, tz);
        var fmt = hour24 ? "dd.MM.yyyy HH:mm:ss" : "dd.MM.yyyy hh:mm:ss tt";
        return t.ToString(fmt, CultureInfo.InvariantCulture) + " " + MarketTime.LabelOf(tz);
    }
}
