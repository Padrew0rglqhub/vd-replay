using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class SessionDaysTests
{
    private static long Us(int y, int mo, int d, int h, int mi = 0) =>
        (new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).Ticks / 10;
    private static long Sec(int y, int mo, int d, int h, int mi = 0) => Us(y, mo, d, h, mi) / 1_000_000L;

    [Fact]
    public void Monday_Starts_On_Sunday_18_NY()
    {
        // pon 2026-12-07 -> niedziela 06.12 18:00 EST = 23:00 UTC = poniedziałek 00:00 PL
        var us = SessionDays.StartUs(new DateOnly(2026, 12, 7));
        Assert.Equal(Us(2026, 12, 6, 23), us);
        Assert.Equal("2026-12-07", PlTime.Split(us).Date);
        Assert.Equal("00:00", PlTime.Split(us).Time);
    }

    [Fact]
    public void Midweek_Starts_Previous_Evening_18_NY()
    {
        // śr 2026-12-09 -> wtorek 08.12 18:00 EST = 23:00 UTC
        Assert.Equal(Us(2026, 12, 8, 23), SessionDays.StartUs(new DateOnly(2026, 12, 9)));
    }

    [Theory]
    // US w lecie (od 08.03), PL jeszcze w zimie (do 29.03): 18:00 EDT = 22:00 UTC = 23:00 PL
    [InlineData(2026, 3, 25, 2026, 3, 24, 22)]
    // poniedziałek tuż po zmianie US (niedziela 08.03 18:00 EDT)
    [InlineData(2026, 3, 9, 2026, 3, 8, 22)]
    // poniedziałek przed zmianą US: niedziela 01.03 18:00 EST = 23:00 UTC
    [InlineData(2026, 3, 2, 2026, 3, 1, 23)]
    // oba w lecie (po 29.03): niedziela 29.03 18:00 EDT = 22:00 UTC = 00:00 PL (CEST)
    [InlineData(2026, 3, 30, 2026, 3, 29, 22)]
    // jesień: US zmienia 01.11 (nd) — poniedziałek 02.11 startuje niedzielę 01.11 18:00 EST = 23:00 UTC
    [InlineData(2026, 11, 2, 2026, 11, 1, 23)]
    // jesień: PL już w zimie (od 25.10), US jeszcze w lecie: wtorek 27.10 -> pon 26.10 18:00 EDT = 22:00 UTC = 23:00 PL
    [InlineData(2026, 10, 27, 2026, 10, 26, 22)]
    public void Start_Follows_US_Dst(int y, int m, int d, int uy, int um, int ud, int utcHour)
    {
        var us = SessionDays.StartUs(new DateOnly(y, m, d));
        Assert.Equal(Us(uy, um, ud, utcHour), us);
    }

    [Fact]
    public void Polish_Wall_Time_Shifts_With_Dst_Mismatch()
    {
        // w okresie rozjazdu DST start przypada na 23:00 PL dnia poprzedniego, poza nim — o północy
        Assert.Equal(("2026-03-24", "23:00"), PlTime.Split(SessionDays.StartUs(new DateOnly(2026, 3, 25))));
        Assert.Equal(("2026-03-30", "00:00"), PlTime.Split(SessionDays.StartUs(new DateOnly(2026, 3, 30))));
    }

    [Fact]
    public void TradingDay_Rolls_Over_At_18_NY()
    {
        Assert.Equal(new DateOnly(2026, 12, 7), SessionDays.TradingDay(Sec(2026, 12, 6, 23)));      // nd 18:00 EST
        Assert.Equal(new DateOnly(2026, 12, 6), SessionDays.TradingDay(Sec(2026, 12, 6, 22, 59)));  // nd 17:59 EST
        Assert.Equal(new DateOnly(2026, 12, 7), SessionDays.TradingDay(Sec(2026, 12, 7, 14)));
        Assert.Equal(new DateOnly(2026, 3, 9), SessionDays.TradingDay(Sec(2026, 3, 8, 22)));        // EDT
        Assert.Equal(new DateOnly(2026, 3, 8), SessionDays.TradingDay(Sec(2026, 3, 8, 21, 59)));
    }

    [Fact]
    public void StartUs_And_TradingDay_Are_Consistent_Over_A_Year()
    {
        for (var d = new DateOnly(2025, 1, 1); d < new DateOnly(2026, 12, 31); d = d.AddDays(1))
        {
            var us = SessionDays.StartUs(d);
            Assert.Equal(d, SessionDays.TradingDay(us / 1_000_000L));
            Assert.Equal(d.AddDays(-1), SessionDays.TradingDay(us / 1_000_000L - 1));
        }
    }

    [Fact]
    public void Available_Skips_Weekends_And_Days_Outside_Range()
    {
        var ticks = new[] { "2026-12-04", "2026-12-05", "2026-12-06", "2026-12-07", "2026-12-08", "junk", "2026-11-30" };
        // zakres: od wtorku 01.12 00:00 UTC do wtorku 08.12 12:00 UTC
        var av = SessionDays.Available(ticks, [], Sec(2026, 12, 1, 0), Sec(2026, 12, 8, 12));
        Assert.Equal([new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 8)], av.ToArray());
        // 30.11 odpada: start pon 29.11 23:00 UTC leży przed początkiem zakresu
        Assert.DoesNotContain(new DateOnly(2026, 11, 30), av);
    }

    [Fact]
    public void Available_Drops_Day_Without_File_Holiday()
    {
        var ticks = new[] { "2026-11-25", "2026-11-27" };  // brak 26.11 (Thanksgiving) w zbiorze
        var av = SessionDays.Available(ticks, [], Sec(2026, 11, 1, 0), Sec(2026, 12, 1, 0));
        Assert.DoesNotContain(new DateOnly(2026, 11, 26), av);
        Assert.Contains(new DateOnly(2026, 11, 27), av);
    }

    [Fact]
    public void Legacy_Days_Need_Enough_Minutes()
    {
        var times = new List<long>();
        for (var i = 0; i < 300; i++) times.Add(Sec(2024, 7, 9, 14) + i * 60);   // wtorek, 300 min
        for (var i = 0; i < 10; i++) times.Add(Sec(2024, 7, 10, 14) + i * 60);   // kikut
        var days = SessionDays.LegacyDays(times);
        Assert.Equal([new DateOnly(2024, 7, 9)], days);
        var av = SessionDays.Available([], days, Sec(2024, 7, 1, 0), Sec(2024, 7, 31, 0));
        Assert.Equal([new DateOnly(2024, 7, 9)], av.ToArray());
    }

    [Fact]
    public void DefaultDay_Is_Last_Minus_14_Snapped_Back()
    {
        var av = new SortedSet<DateOnly>();
        for (var d = new DateOnly(2026, 7, 1); d <= new DateOnly(2026, 8, 21); d = d.AddDays(1))
            if (SessionDays.IsWeekday(d)) av.Add(d);
        Assert.Equal(new DateOnly(2026, 8, 7), SessionDays.DefaultDay(av));      // 21.08 - 14
        av.Remove(new DateOnly(2026, 8, 7));
        Assert.Equal(new DateOnly(2026, 8, 6), SessionDays.DefaultDay(av));      // najbliższy wcześniejszy
        Assert.Equal(new DateOnly(2026, 7, 1), SessionDays.DefaultDay([new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 2)]));  // za krótki archiwum -> pierwszy
        Assert.Null(SessionDays.DefaultDay([]));
    }

    [Fact]
    public void Load_Reads_Tick_Files_And_Legacy_M1_From_Disk()
    {
        using var tmp = new TempDir();
        var archive = Path.Combine(tmp.Path, "arch"); var cache = Path.Combine(tmp.Path, "cache");
        Directory.CreateDirectory(cache);
        var inst = Instrument.Nq;
        var tickDir = Path.Combine(archive, "tiki", inst.DataName); Directory.CreateDirectory(tickDir);
        foreach (var n in new[] { "2026-12-03", "2026-12-04", "2026-12-05", "2026-12-07" }) File.WriteAllBytes(Path.Combine(tickDir, n + ".parquet"), []);
        File.WriteAllBytes(Path.Combine(tickDir, "_wzorzec.parquet"), []);
        // M1: legacy od 30.11 23:00 UTC (otwarcie dnia 01.12, 120 min) + era ticków od 03.12 00:00 UTC do 08.12 00:00 UTC
        var bars = new List<M1Bar>();
        for (var i = 0; i < 120; i++) bars.Add(new M1Bar { Time = Sec(2026, 11, 30, 23) + i * 60 });
        long firstTick = Sec(2026, 12, 3, 0);
        for (long t = firstTick; t <= Sec(2026, 12, 8, 0); t += 3600) bars.Add(new M1Bar { Time = t });
        M1Cache.Write(M1Cache.BinPath(cache, inst.DataName), bars.ToArray());
        M1Cache.WriteState(M1Cache.StatePath(cache, inst.DataName), new CacheState { Symbol = inst.DataName, FirstTickTime = firstTick, LegacyDone = true });

        var av = new ChartDataService(archive, cache).TradingDays(inst);
        // 01.12 (legacy), 03.12/04.12/07.12 (pliki); 05.12 sobota; plik '_wzorzec' pominięty
        Assert.Equal([new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 7)], av.ToArray());
        Assert.Empty(new ChartDataService(archive, cache).TradingDays(Instrument.Es));
    }
}
