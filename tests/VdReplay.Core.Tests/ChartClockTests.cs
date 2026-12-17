using System.Text.Json;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Tests;

/// <summary>Zegar replayu na wykresie: format 24/12 h w wybranej strefie i ustawienia (domyślne, granice, zapis).</summary>
public class ChartClockTests
{
    private static long Utc(int y, int mo, int d, int h, int mi, int s) => (new DateTime(y, mo, d, h, mi, s, DateTimeKind.Utc) - MarketTime.Epoch).Ticks / TimeSpan.TicksPerSecond;

    [Fact]
    public void Format_Uses_The_Given_Zone_With_Dst_And_24_Or_12_Hours()
    {
        var ny = MarketTime.NewYork;
        Assert.Equal("04.03.2026 10:12:30 New York", ChartClock.Format(Utc(2026, 3, 4, 15, 12, 30), ny, true));
        Assert.Equal("09.03.2026 11:12:30 New York", ChartClock.Format(Utc(2026, 3, 9, 15, 12, 30), ny, true));   // po zmianie na czas letni
        Assert.Equal("04.03.2026 03:12:30 PM UTC", ChartClock.Format(Utc(2026, 3, 4, 15, 12, 30), TimeZoneInfo.Utc, false));
        Assert.Equal("04.03.2026 15:12:30 UTC", ChartClock.Format(Utc(2026, 3, 4, 15, 12, 30), TimeZoneInfo.Utc, true));
    }

    [Fact]
    public void Defaults_Are_Off_Bottom_Right_24h_And_Countdown_On()
    {
        var o = new ChartOptions();
        Assert.False(o.Clock.Enabled); Assert.Equal(ClockCorner.BottomRight, o.Clock.Corner); Assert.True(o.Clock.Hour24); Assert.True(o.CandleCountdown);
    }

    [Fact]
    public void Old_File_Without_The_Fields_Loads_With_Defaults_And_Values_Are_Clamped()
    {
        var o = JsonSerializer.Deserialize<ChartOptions>("{}")!;
        o.Normalize();
        Assert.True(o.CandleCountdown); Assert.False(o.Clock.Enabled);
        o.Clock.FontSize = 500; o.Clock.Corner = (ClockCorner)9; o.Normalize();
        Assert.Equal(ChartClockSettings.MaxFont, o.Clock.FontSize); Assert.Equal(ClockCorner.BottomRight, o.Clock.Corner);
        var back = JsonSerializer.Deserialize<ChartOptions>(JsonSerializer.Serialize(new ChartOptions { CandleCountdown = false, Clock = new() { Enabled = true, Corner = ClockCorner.TopRight, Hour24 = false, FontSize = 16 } }))!;
        Assert.False(back.CandleCountdown); Assert.True(back.Clock.Enabled); Assert.Equal(ClockCorner.TopRight, back.Clock.Corner); Assert.False(back.Clock.Hour24); Assert.Equal(16, back.Clock.FontSize);
    }
}
