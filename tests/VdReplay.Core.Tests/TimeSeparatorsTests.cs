using VdReplay.Core.Charting;

namespace VdReplay.Core.Tests;

/// <summary>Separatory czasu: granice roku/miesiąca/tygodnia/dnia handlowego/godziny/sesji, DST USA i Polski (różne daty zmian), weekend, gęstość.</summary>
public class TimeSeparatorsTests
{
    private static long U(int y, int mo, int d, int h, int mi = 0) => (new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).Ticks / TimeSpan.TicksPerSecond;
    private static Candle[] Cs(params long[] times) => times.Select(t => new Candle { Time = t, Open = 1, High = 1, Low = 1, Close = 1 }).ToArray();
    private static List<SeparatorMark> Find(Candle[] c, Func<SepKind, bool> en, bool days = false, Instrument? inst = null) => TimeSeparators.Find(c, 0, c.Length - 1, inst ?? Instrument.Nq, days, en);
    private static Func<SepKind, bool> Only(params SepKind[] k) => x => k.Contains(x);

    [Fact]
    public void Year_Boundary_Is_Polish_Midnight_And_Beats_Month()
    {
        // 31.12.2026 23:00 UTC = 01.01.2027 00:00 PL
        var c = Cs(U(2026, 12, 31, 22, 55), U(2026, 12, 31, 23, 0), U(2026, 12, 31, 23, 5));
        var m = Find(c, Only(SepKind.Year, SepKind.Month, SepKind.Week));
        var one = Assert.Single(m);
        Assert.Equal(1, one.Index); Assert.Equal(SepKind.Year, one.Kind); Assert.Equal("2027", one.Label);
    }

    [Fact]
    public void Month_And_Week_Labels()
    {
        // pn 31.08.2026 22:00 UTC = wt 01.09 00:00 PL (nowy miesiąc, ale tydzień zaczął się dzień wcześniej); pn 24.08 00:00 PL = nowy tydzień
        var c = Cs(U(2026, 8, 31, 21, 55), U(2026, 8, 31, 22, 0), U(2026, 8, 23, 21, 55), U(2026, 8, 23, 22, 0));
        var m = TimeSeparators.Find(c.OrderBy(x => x.Time).ToArray(), 0, 3, Instrument.Nq, false, Only(SepKind.Month, SepKind.Week));
        Assert.Contains(m, x => x.Kind == SepKind.Month && x.Label == "Sep");
        Assert.Contains(m, x => x.Kind == SepKind.Week && x.Label == "W35");   // 24.08.2026 = tydzień ISO 35
    }

    [Fact]
    public void Trading_Day_Starts_At_18_NY_Also_When_US_And_Poland_Clocks_Differ()
    {
        // 10.03.2026: USA już w DST (EDT, 18:00 NY = 22:00 UTC), Polska jeszcze nie (CET) -> 23:00 PL
        var a = Cs(U(2026, 3, 10, 21, 55), U(2026, 3, 10, 22, 0));
        Assert.Equal(1, Assert.Single(Find(a, Only(SepKind.Day))).Index);
        // po 29.03.2026 oba w DST: 18:00 EDT = 22:00 UTC; wcześniej 17:55 NY to nadal ten sam dzień
        var b = Cs(U(2026, 4, 7, 21, 55), U(2026, 4, 7, 22, 0));
        Assert.Equal(1, Assert.Single(Find(b, Only(SepKind.Day))).Index);
        // zimą 18:00 EST = 23:00 UTC; 22:00 UTC (17:00 NY) jeszcze należy do poprzedniego dnia
        var w = Cs(U(2027, 1, 12, 22, 55), U(2027, 1, 12, 23, 0));
        Assert.Equal(1, Assert.Single(Find(w, Only(SepKind.Day))).Index);
        var none = Cs(U(2027, 1, 12, 22, 50), U(2027, 1, 12, 22, 55));
        Assert.Empty(Find(none, Only(SepKind.Day)));
    }

    [Fact]
    public void Weekend_Gap_Puts_The_Separator_On_The_First_Candle_After_It()
    {
        // pt 15.01.2027 21:55 UTC (16:55 NY) ... nd 17.01.2027 23:00 UTC (18:00 NY) = pn 00:00 PL
        var c = Cs(U(2027, 1, 15, 21, 55), U(2027, 1, 17, 23, 0), U(2027, 1, 17, 23, 5));
        var withWeek = Find(c, Only(SepKind.Week, SepKind.Day));
        var w = Assert.Single(withWeek);
        Assert.Equal(1, w.Index); Assert.Equal(SepKind.Week, w.Kind);                   // silniejszy rodzaj wygrywa
        var dayOnly = Assert.Single(Find(c, Only(SepKind.Day)));
        Assert.Equal(1, dayOnly.Index); Assert.Equal("Mon 18", dayOnly.Label);          // dzień handlowy poniedziałek zaczyna się w niedzielę wieczorem
    }

    [Fact]
    public void Session_Defaults_Are_Asia_0000_London_0800_Poland_NewYork_0930_NY()
    {
        // zima (CET = UTC+1): Asia 00:00 PL = 23:00 UTC dnia poprzedniego, London 08:00 PL = 07:00 UTC, New York 15:30 PL = 14:30 UTC
        var c = Cs(U(2027, 1, 11, 22, 55), U(2027, 1, 11, 23, 0), U(2027, 1, 12, 6, 55), U(2027, 1, 12, 7, 0), U(2027, 1, 12, 14, 25), U(2027, 1, 12, 14, 30), U(2027, 1, 12, 21, 5));
        var m = Find(c, Only(SepKind.Session));
        Assert.Equal([1, 3, 5], m.Select(x => x.Index));
        Assert.Equal(["Asia", "London", "New York"], m.Select(x => x.Label));
        // lato (CEST = UTC+2): Asia 22:00 UTC, London 06:00 UTC, New York 13:30 UTC
        var s = Find(Cs(U(2027, 7, 12, 21, 55), U(2027, 7, 12, 22, 0), U(2027, 7, 13, 5, 55), U(2027, 7, 13, 6, 0), U(2027, 7, 13, 13, 25), U(2027, 7, 13, 13, 30)), Only(SepKind.Session));
        Assert.Equal([1, 3, 5], s.Select(x => x.Index));
    }

    [Fact]
    public void Session_From_Settings_Uses_Its_Own_Zone_With_DST_Working_Days_And_Name()
    {
        // „NY RTH” 09:30 New York: 16.03.2027 USA już w DST (EDT), Polska jeszcze nie -> 13:30 UTC = 14:30 PL (a nie 15:30)
        List<SessionDef> list = [new("NY RTH", 9 * 60 + 30, SessionZone.NewYork), new("Off", 3 * 60, SessionZone.Poland, enabled: false)];
        var c = Cs(U(2027, 3, 16, 13, 25), U(2027, 3, 16, 13, 30), U(2027, 3, 16, 14, 30));
        var m = TimeSeparators.Find(c, 0, c.Length - 1, Instrument.Nq, false, Only(SepKind.Session), list);
        var one = Assert.Single(m);
        Assert.Equal(1, one.Index); Assert.Equal("NY RTH", one.Label);
        // wyłączona sesja nic nie stawia; zmiana nazwy = nowa etykieta
        Assert.Empty(TimeSeparators.Find(Cs(U(2027, 1, 12, 1, 55), U(2027, 1, 12, 2, 0)), 0, 1, Instrument.Nq, false, Only(SepKind.Session), list));
        // Tokyo 09:00 (bez DST) = 00:00 UTC; sobota w Tokio się nie liczy: separator w poniedziałek
        List<SessionDef> tk = [new("Tokyo", 9 * 60, SessionZone.Tokyo)];
        var w = Cs(U(2027, 1, 14, 23, 55), U(2027, 1, 15, 0, 0), U(2027, 1, 16, 0, 5), U(2027, 1, 17, 23, 55), U(2027, 1, 18, 0, 0));
        Assert.Equal([1, 4], TimeSeparators.Find(w, 0, w.Length - 1, Instrument.Nq, false, Only(SepKind.Session), tk).Select(x => x.Index));
        // London 08:00 Londyn: zimą 08:00 UTC, latem 07:00 UTC
        List<SessionDef> ld = [new("LDN", 8 * 60, SessionZone.London)];
        Assert.Equal(1, Assert.Single(TimeSeparators.Find(Cs(U(2027, 1, 12, 7, 55), U(2027, 1, 12, 8, 0)), 0, 1, Instrument.Nq, false, Only(SepKind.Session), ld)).Index);
        Assert.Equal(1, Assert.Single(TimeSeparators.Find(Cs(U(2027, 7, 13, 6, 55), U(2027, 7, 13, 7, 0)), 0, 1, Instrument.Nq, false, Only(SepKind.Session), ld)).Index);
    }

    [Fact]
    public void Session_Settings_Migration_And_Cache_Follows_Edits()
    {
        // stary settings.json bez listy sesji = domyślne; pusta lista zostaje pusta
        var o = System.Text.Json.JsonSerializer.Deserialize<ChartOptions>("""{"Separators":{},"Levels":{}}""")!;
        o.Normalize();
        Assert.Equal(["Asia/True/0/Poland", "London/True/480/Poland", "New York/True/570/NewYork"], o.Sessions!.Select(x => x.ToString()));
        var e = System.Text.Json.JsonSerializer.Deserialize<ChartOptions>("""{"Sessions":[]}""")!;
        e.Normalize();
        Assert.Empty(e.Sessions!);
        var bad = new ChartOptions { Sessions = [new("  ", 5000, (SessionZone)9)] };
        bad.Normalize();
        Assert.Equal("Session/True/1439/Poland", bad.Sessions![0].ToString());
        // pamięć separatorów liczy od nowa po zmianie godziny sesji
        var c = Series();
        var cache = new SeparatorCache();
        var list = ChartOptions.DefaultSessions();
        cache.Update(c, c.Length, Instrument.Nq, false, Only(SepKind.Session), list);
        list[1].StartMin = 9 * 60;
        cache.Update(c, c.Length, Instrument.Nq, false, Only(SepKind.Session), list);
        Assert.Equal(2, cache.FullBuilds);
        Assert.Equal(TimeSeparators.Find(c, 1, c.Length - 1, Instrument.Nq, false, Only(SepKind.Session), list), cache.Marks);
    }

    [Fact]
    public void Session_In_An_Rth_Only_Series_Is_The_First_Candle_Of_Each_Day()
    {
        var c = Cs(U(2027, 1, 12, 14, 30), U(2027, 1, 12, 14, 35), U(2027, 1, 13, 14, 30));
        Assert.Equal([2], Find(c, Only(SepKind.Session)).Select(m => m.Index));   // pierwsza świeca nie ma poprzedniej
    }

    [Fact]
    public void Hour_And_Minute_Use_The_Chart_Clock_And_Daily_Charts_Only_Get_Calendar_Kinds()
    {
        var c = Cs(U(2027, 1, 12, 9, 55), U(2027, 1, 12, 10, 0), U(2027, 1, 12, 10, 5));
        var m = Find(c, Only(SepKind.Hour, SepKind.Minute));
        Assert.Equal(SepKind.Hour, m[0].Kind); Assert.Equal("11:00", m[0].Label);   // 10:00 UTC = 11:00 PL
        Assert.Equal(SepKind.Minute, m[1].Kind);
        Assert.Empty(Find(c, Only(SepKind.Hour, SepKind.Minute, SepKind.Day, SepKind.Session), days: true));
    }

    [Fact]
    public void Thin_Drops_A_Kind_When_Its_Lines_Are_Closer_Than_The_Limit()
    {
        var marks = new List<SeparatorMark> { new(10, SepKind.Minute, "a"), new(11, SepKind.Minute, "b"), new(20, SepKind.Hour, "c") };
        Assert.Equal([20], TimeSeparators.Thin(marks, i => i * 3.0).Select(m => m.Index));          // minuty co 3 px znikają, godzina zostaje
        Assert.Equal(3, TimeSeparators.Thin(marks, i => i * 8.0).Count);                            // co 8 px — wszystkie
    }

    /// <summary>3 tygodnie świec 5m bez weekendów (prawdziwe luki), od czwartku przed zmianą czasu w USA.</summary>
    private static Candle[] Series()
    {
        var l = new List<long>();
        for (var t = U(2027, 3, 4, 0); t < U(2027, 3, 25, 0); t += 300)
        {
            var d = DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime.DayOfWeek;
            if (d is DayOfWeek.Saturday) continue;
            l.Add(t);
        }
        return Cs([.. l]);
    }

    [Fact]
    public void Cache_Equals_Full_Find_And_Replay_Tail_And_Rewind()
    {
        var c = Series(); var all = Only(SepKind.Year, SepKind.Month, SepKind.Week, SepKind.Day, SepKind.Hour, SepKind.Session);
        var full = TimeSeparators.Find(c, 1, c.Length - 1, Instrument.Nq, false, all);
        var cache = new SeparatorCache();
        cache.Update(c, c.Length, Instrument.Nq, false, all);
        Assert.Equal(full, cache.Marks);
        Assert.Equal(1, cache.FullBuilds);
        // wycinek widocznych = Find po tych samych świecach
        Assert.Equal(TimeSeparators.Find(c, 1500, 2600, Instrument.Nq, false, all), cache.Slice(1500, 2600));
        // replay: bufor większy niż liczba ważnych świec, świece dochodzą po jednej i po kilka — tylko ogon
        var r = new SeparatorCache();
        for (var n = 1; n <= c.Length; n += n % 7 + 1) r.Update(c, n, Instrument.Nq, false, all);
        r.Update(c, c.Length, Instrument.Nq, false, all);
        Assert.Equal(full, r.Marks);
        Assert.Equal(1, r.FullBuilds);
        Assert.True(r.TailBuilds > 100);
        // cofnięcie = obcięcie; dalej znowu ogon
        r.Update(c, 2000, Instrument.Nq, false, all);
        Assert.Equal(TimeSeparators.Find(c, 1, 1999, Instrument.Nq, false, all), r.Marks);
        r.Update(c, c.Length, Instrument.Nq, false, all);
        Assert.Equal(full, r.Marks);
        Assert.Equal(1, r.FullBuilds);
        // inne ustawienia albo inna tablica świec = od zera
        r.Update(c, c.Length, Instrument.Nq, false, Only(SepKind.Session));
        Assert.Equal(TimeSeparators.Find(c, 1, c.Length - 1, Instrument.Nq, false, Only(SepKind.Session)), r.Marks);
        r.Update((Candle[])c.Clone(), c.Length, Instrument.Nq, false, Only(SepKind.Session));
        Assert.Equal(3, r.FullBuilds);
    }

    [Fact]
    public void Pixel_Columns_Keep_The_Same_Min_Max_Open_Close_And_Volume()
    {
        var rnd = new Random(5);
        var c = Enumerable.Range(0, 5000).Select(i =>
        {
            var o = 100 + rnd.NextDouble() * 10; var cl = 100 + rnd.NextDouble() * 10;
            return new Candle { Time = i * 60, Open = o, Close = cl, High = Math.Max(o, cl) + rnd.NextDouble(), Low = Math.Min(o, cl) - rnd.NextDouble(), Volume = rnd.Next(1, 1000) };
        }).ToArray();
        var cols = new List<PixelColumn>();
        foreach (var barW in new[] { 1.7, 0.6, 0.07 })
        {
            double plotW = 1200, right = 4800;
            var first = (int)Math.Floor(right - plotW / barW); first = Math.Max(first, 0); var last = 4799;
            PixelColumns.Aggregate(c, first, last, right, barW, plotW, cols);
            Assert.Equal(first, cols[0].First); Assert.Equal(last, cols[^1].Last);
            for (var k = 0; k < cols.Count; k++)
            {
                var col = cols[k]; var seg = c[col.First..(col.Last + 1)];
                if (k > 0) { Assert.Equal(cols[k - 1].Last + 1, col.First); Assert.True(col.Col > cols[k - 1].Col); }
                Assert.All(seg.Select((_, j) => col.First + j), i => Assert.Equal(col.Col, PixelColumns.ColumnOf(i, right, barW, plotW)));
                Assert.Equal(seg.Max(x => x.High), col.High); Assert.Equal(seg.Min(x => x.Low), col.Low);
                Assert.Equal(seg[0].Open, col.Open); Assert.Equal(seg[^1].Close, col.Close); Assert.Equal(seg.Max(x => x.Volume), col.MaxVolume);
            }
            Assert.True(cols.Count <= plotW + 1);
        }
    }
}
