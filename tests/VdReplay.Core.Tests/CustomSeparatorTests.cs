using System.Text.Json;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Tests;

/// <summary>Własne separatory czasu: ustawienia (domyślnie brak, stary plik, granice, zapis) i wystąpienia w strefie z DST i dniami tygodnia.</summary>
public class CustomSeparatorTests
{
    private static long Utc(int y, int mo, int d, int h, int mi = 0) => (new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).Ticks / TimeSpan.TicksPerSecond;

    [Fact]
    public void Default_And_Old_File_Have_No_Custom_Separators()
    {
        Assert.Empty(new ChartOptions().CustomSeparators);
        var old = JsonSerializer.Deserialize<ChartOptions>("{}")!; old.Normalize();
        Assert.Empty(old.CustomSeparators);
        Assert.False(old.AnyCustomSeparator);
        var nul = JsonSerializer.Deserialize<ChartOptions>("{\"CustomSeparators\":null}")!; nul.Normalize();
        Assert.Empty(nul.CustomSeparators);
    }

    [Fact]
    public void Defaults_Of_A_New_Separator_Are_Weekdays_Dash_And_Label_On()
    {
        var s = new CustomSeparator("X", 600, "Europe/London");
        Assert.True(s.Enabled); Assert.True(s.ShowLabel); Assert.Equal(ZonedTimeOfDay.Weekdays, s.Days); Assert.Equal(LineKind.Dash, s.Style); Assert.Equal(1, s.Width);
    }

    [Fact]
    public void Bad_Values_Are_Clamped_And_List_Is_Capped()
    {
        var o = new ChartOptions();
        o.CustomSeparators.Add(new CustomSeparator { Name = new string('a', 60), StartMin = 5000, Zone = "No/Such", Width = 99, Days = 0xFFFF, Color = "zzz", Style = (LineKind)42 });
        for (var i = 0; i < 20; i++) o.CustomSeparators.Add(new CustomSeparator("n" + i, 0, "Etc/UTC"));
        o.Normalize();
        Assert.Equal(ChartOptions.MaxCustomSeparators, o.CustomSeparators.Count);
        var s = o.CustomSeparators[0];
        Assert.Equal(24, s.Name.Length); Assert.Equal(24 * 60 - 1, s.StartMin); Assert.Equal("Etc/UTC", s.Zone); Assert.Equal(5, s.Width);
        Assert.Equal(ZonedTimeOfDay.AllDays, s.Days); Assert.Null(s.Color); Assert.Equal(LineKind.Dash, s.Style);
    }

    [Fact]
    public void Round_Trip_Keeps_Everything_And_Zone_Info_Follows_The_Id()
    {
        var o = new ChartOptions();
        o.CustomSeparators.Add(new CustomSeparator("NY open", 9 * 60 + 30, "America/New_York") { Color = "#FF8800", Style = LineKind.Dot, Width = 2, Days = ZonedTimeOfDay.Bit(DayOfWeek.Monday), ShowLabel = false });
        var back = JsonSerializer.Deserialize<ChartOptions>(JsonSerializer.Serialize(o))!; back.Normalize();
        var s = back.CustomSeparators.Single();
        Assert.Equal(("NY open", 570, "America/New_York"), (s.Name, s.StartMin, s.Zone));
        Assert.Equal("#FF8800", s.Color); Assert.Equal(LineKind.Dot, s.Style); Assert.Equal(2, s.Width); Assert.Equal(1, s.Days); Assert.False(s.ShowLabel);
        Assert.Equal("America/New_York", MarketTime.IanaOf(s.ZoneInfo!));
        s.Zone = "Europe/London";
        Assert.Equal("Europe/London", MarketTime.IanaOf(s.ZoneInfo!));
        Assert.True(back.AnyCustomSeparator);
        s.Enabled = false; Assert.False(back.AnyCustomSeparator);
    }

    [Fact]
    public void Occurrences_Of_A_Separator_Follow_Dst_And_Selected_Days()
    {
        var s = new CustomSeparator("NY", 9 * 60 + 30, "America/New_York") { Days = ZonedTimeOfDay.Bit(DayOfWeek.Monday) | ZonedTimeOfDay.Bit(DayOfWeek.Friday) };
        var l = new List<long>();
        ZonedTimeOfDay.Occurrences(Utc(2026, 3, 2, 0), Utc(2026, 3, 16, 0), s.StartMin, s.ZoneInfo!, s.Days, l);   // zmiana czasu w USA 8.03
        Assert.Equal([Utc(2026, 3, 2, 14, 30), Utc(2026, 3, 6, 14, 30), Utc(2026, 3, 9, 13, 30), Utc(2026, 3, 13, 13, 30)], l);
    }

    [Fact]
    public void Marks_Are_Reused_List_Is_Appended_Not_Replaced()
    {
        var l = new List<long> { 7 };
        ZonedTimeOfDay.Occurrences(Utc(2026, 1, 5, 0), Utc(2026, 1, 6, 23), 8 * 60, MarketTime.TryZone("Europe/London")!, ZonedTimeOfDay.Weekdays, l);
        Assert.Equal(3, l.Count); Assert.Equal(7, l[0]);
    }
}
