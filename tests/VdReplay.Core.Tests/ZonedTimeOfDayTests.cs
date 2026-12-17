using System.Text.Json;
using VdReplay.Core.Charting;
using VdReplay.Core.Settings;

namespace VdReplay.Core.Tests;

/// <summary>Godzina + strefa → kolejne / poprzednie wystąpienie w UTC (DST, weekendy, maska dni) oraz własne cele „Jump”.</summary>
public class ZonedTimeOfDayTests
{
    private static long Utc(int y, int mo, int d, int h, int mi = 0) => (new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).Ticks / TimeSpan.TicksPerSecond;
    private static readonly TimeZoneInfo Ny = MarketTime.TryZone("America/New_York")!;
    private static readonly TimeZoneInfo London = MarketTime.TryZone("Europe/London")!;

    [Fact]
    public void Next_Is_Strictly_After_And_Uses_The_Offset_Of_That_Day()
    {
        Assert.Equal(Utc(2026, 1, 5, 8), ZonedTimeOfDay.NextUtc(Utc(2026, 1, 5, 7), 8 * 60, London));        // zima: 08:00 London = 08:00Z
        Assert.Equal(Utc(2026, 1, 6, 8), ZonedTimeOfDay.NextUtc(Utc(2026, 1, 5, 8), 8 * 60, London));        // dokładnie o tej chwili = następny dzień
        Assert.Equal(Utc(2026, 7, 1, 7), ZonedTimeOfDay.NextUtc(Utc(2026, 7, 1, 0), 8 * 60, London));        // lato: 07:00Z
        Assert.Equal(Utc(2026, 7, 1, 13, 30), ZonedTimeOfDay.NextUtc(Utc(2026, 7, 1, 0), 9 * 60 + 30, Ny));  // EDT
        Assert.Equal(Utc(2026, 1, 6, 14, 30), ZonedTimeOfDay.NextUtc(Utc(2026, 1, 6, 0), 9 * 60 + 30, Ny));  // EST
    }

    [Fact]
    public void Next_Skips_The_Weekend_And_Crosses_Dst_Change()
    {
        // piątek 6.03.2026 po 09:30 (EST) → poniedziałek 9.03 09:30 już w EDT (zmiana czasu w USA 8.03)
        Assert.Equal(Utc(2026, 3, 9, 13, 30), ZonedTimeOfDay.NextUtc(Utc(2026, 3, 6, 20), 9 * 60 + 30, Ny));
        Assert.Equal(Utc(2026, 3, 9, 13, 30), ZonedTimeOfDay.NextUtc(Utc(2026, 3, 8, 12), 9 * 60 + 30, Ny));
    }

    [Fact]
    public void Day_Of_Week_Is_Taken_In_The_Target_Zone()
    {
        // 02:00 w Sydney w poniedziałek = niedziela 15:00Z (UTC-owa niedziela), a mimo to to poniedziałek w strefie celu
        var syd = MarketTime.TryZone("Australia/Sydney")!;
        var t = ZonedTimeOfDay.NextUtc(Utc(2026, 1, 3, 0), 2 * 60, syd);                                      // sobota
        Assert.Equal(Utc(2026, 1, 4, 15), t);                                                                  // pn 5.01 02:00 AEDT = nd 4.01 15:00Z
    }

    [Fact]
    public void Dst_Gap_Moves_One_Hour_Later()
    {
        // 02:30 NY 8.03.2026 nie istnieje → 03:30 EDT = 07:30Z
        Assert.Equal(Utc(2026, 3, 8, 7, 30), ZonedTimeOfDay.NextUtc(Utc(2026, 3, 7, 12), 2 * 60 + 30, Ny, ZonedTimeOfDay.AllDays));
    }

    [Fact]
    public void Prev_Is_Strictly_Before_And_Skips_The_Weekend()
    {
        Assert.Equal(Utc(2026, 1, 2, 8), ZonedTimeOfDay.PrevUtc(Utc(2026, 1, 5, 8), 8 * 60, London));         // pn 08:00 → piątek
        Assert.Equal(Utc(2026, 1, 5, 8), ZonedTimeOfDay.PrevUtc(Utc(2026, 1, 5, 9), 8 * 60, London));
    }

    [Fact]
    public void Day_Mask_Selects_Days_And_Empty_Mask_Gives_Nothing()
    {
        var mondayOnly = ZonedTimeOfDay.Bit(DayOfWeek.Monday);
        Assert.Equal(1, mondayOnly); Assert.Equal(64, ZonedTimeOfDay.Bit(DayOfWeek.Sunday));
        Assert.Equal(Utc(2026, 1, 12, 8), ZonedTimeOfDay.NextUtc(Utc(2026, 1, 5, 9), 8 * 60, London, mondayOnly));
        Assert.Equal(long.MinValue, ZonedTimeOfDay.NextUtc(0, 0, London, 0));
        Assert.Equal(long.MinValue, ZonedTimeOfDay.PrevUtc(0, 0, London, 0));
    }

    [Fact]
    public void Occurrences_Lists_Weekdays_Only_And_Follows_Dst()
    {
        var l = new List<long>();
        ZonedTimeOfDay.Occurrences(Utc(2026, 10, 19, 0), Utc(2026, 11, 1, 0), 8 * 60, London, ZonedTimeOfDay.Weekdays, l);   // zmiana czasu w Europie 25.10
        Assert.Equal(10, l.Count);
        Assert.Equal(Utc(2026, 10, 19, 7), l[0]); Assert.Equal(Utc(2026, 10, 23, 7), l[4]);
        Assert.Equal(Utc(2026, 10, 26, 8), l[5]); Assert.Equal(Utc(2026, 10, 30, 8), l[9]);
        Assert.True(l.Zip(l.Skip(1), (a, b) => a < b).All(x => x));
        l.Clear();
        ZonedTimeOfDay.Occurrences(Utc(2026, 1, 5, 8), Utc(2026, 1, 5, 8), 8 * 60, London, ZonedTimeOfDay.Weekdays, l);       // granice włącznie
        Assert.Single(l);
        l.Clear();
        ZonedTimeOfDay.Occurrences(Utc(2026, 1, 10, 0), Utc(2026, 1, 11, 23), 8 * 60, London, ZonedTimeOfDay.Weekdays, l);     // sobota-niedziela
        Assert.Empty(l);
    }

    [Fact]
    public void Jump_Defaults_Are_The_Three_Examples_And_Next_Is_In_Microseconds()
    {
        var d = JumpTarget.Defaults();
        Assert.Equal(["London open", "New York open", "Silver Bullet AM"], d.Select(x => x.Name));
        var ny = d[1];
        Assert.Equal(Utc(2026, 7, 1, 13, 30) * 1_000_000L, ny.NextUs(Utc(2026, 7, 1, 0) * 1_000_000L + 123));
        Assert.Equal(Utc(2026, 3, 9, 14, 0) * 1_000_000L, d[2].NextUs(Utc(2026, 3, 6, 15) * 1_000_000L));      // piątek po 10:00 NY → poniedziałek 10:00 EDT
    }

    [Fact]
    public void Old_Settings_File_Gets_Null_Targets_Empty_List_Stays_Empty_And_Bad_Values_Are_Fixed()
    {
        var old = JsonSerializer.Deserialize<AppSettings>("{}")!; old.Normalize();
        Assert.Null(old.JumpTargets);
        var empty = JsonSerializer.Deserialize<AppSettings>("{\"JumpTargets\":[]}")!; empty.Normalize();
        Assert.NotNull(empty.JumpTargets); Assert.Empty(empty.JumpTargets!);
        var s = new AppSettings { JumpTargets = [new JumpTarget(" ", 99999, "Nowhere/Nope")] }; s.Normalize();
        Assert.Equal("Target", s.JumpTargets![0].Name); Assert.Equal(24 * 60 - 1, s.JumpTargets[0].StartMin); Assert.Equal("Etc/UTC", s.JumpTargets[0].Zone);
        var rt = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings { JumpTargets = JumpTarget.Defaults() }))!;
        Assert.Equal(3, rt.JumpTargets!.Count); Assert.Equal("America/New_York", rt.JumpTargets[2].Zone);
    }
}
