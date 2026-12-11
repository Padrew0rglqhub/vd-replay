using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Settings;

namespace VdReplay.Core.Tests;

/// <summary>Poziomy ceny z M1: dzień handlowy ETH vs RTH, tydzień/miesiąc, „poprzedni”, brak przecieku z przyszłości, zapis ustawień.</summary>
public class PriceLevelsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vdr-test-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static long U(int y, int mo, int d, int h, int mi = 0) => (new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).Ticks / TimeSpan.TicksPerSecond;

    /// <summary>M1 co minutę od-do (UTC) bez weekendu i przerwy 17–18 NY; cena = f(czas), High = cena+1, Low = cena-1.</summary>
    private static M1Bar[] Series(long from, long to, Func<long, double> price)
    {
        var l = new List<M1Bar>();
        for (var t = from; t < to; t += 60)
        {
            var ny = MarketTime.ToNewYork(t);
            if (ny.DayOfWeek == DayOfWeek.Saturday || (ny.DayOfWeek == DayOfWeek.Friday && ny.Hour >= 17) || (ny.DayOfWeek == DayOfWeek.Sunday && ny.Hour < 18) || ny.Hour == 17) continue;
            var p = price(t);
            l.Add(new M1Bar { Time = t, Open = p, High = p + 1, Low = p - 1, Close = p, Volume = 1 });
        }
        return l.ToArray();
    }

    private static readonly LevelPeriod[] AllPeriods = [LevelPeriod.Day, LevelPeriod.Week, LevelPeriod.Month];
    private static PriceLevelDef Def(string key) => PriceLevelDefs.All.Single(d => d.Key == key);
    private static double Get(LevelSet s, string key) => s.TryGet(Def(key), out var v, out _) ? v : double.NaN;

    [Fact]
    public void Definitions_Match_The_Qt_List_Without_Settlement_And_Limits()
    {
        Assert.Equal(25, PriceLevelDefs.All.Count);
        Assert.Equal(PriceLevelDefs.All.Count, PriceLevelDefs.All.Select(d => d.Key).Distinct().Count());
        Assert.Contains(PriceLevelDefs.All, d => d.Title == "PREVIOUS DAY CLOSE");
        Assert.DoesNotContain(PriceLevelDefs.All, d => d.Title.Contains("SETTLEMENT") || d.Title.Contains("LIMIT"));
    }

    [Fact]
    public void Current_Day_Grows_With_T_And_Never_Sees_The_Future()
    {
        // wt 12.01.2027: cena rośnie o 1 pkt na minutę od 18:00 NY pn (23:00 UTC); po T leży ogromny skok, którego nie wolno zobaczyć
        var start = U(2027, 1, 11, 23, 0);
        var m1 = Series(start - 86400 * 3, start + 86400 * 2, t => 1000 + (t - start) / 60.0 * 0.01);
        var t0 = U(2027, 1, 12, 15, 0);                      // 10:00 NY
        for (var i = 0; i < m1.Length; i++) if (m1[i].Time >= t0) m1[i].High = 1_000_000;
        var s1 = PriceLevels.Compute(m1, t0, LevelsSession.Eth, Instrument.Nq, AllPeriods);
        Assert.True(Get(s1, "DayHigh") < 2000, "bieżący HIGH nie może zawierać danych od T");
        Assert.Equal(1000 - 1 + 0.0, Get(s1, "DayLow"), 0.5);
        Assert.Equal(1000, Get(s1, "DayOpen"), 0.5);
        // minuta otwarta (z ticków do T) dokłada się, a następna wyższa High podnosi poziom
        var partial = new M1Bar { Time = t0, Open = 1500, High = 1600, Low = 1490, Close = 1550 };
        var s2 = PriceLevels.WithPartial(s1, partial, LevelsSession.Eth, Instrument.Nq);
        Assert.Equal(1600, Get(s2, "DayHigh")); Assert.Equal(1000, Get(s2, "DayOpen"));
        Assert.True(Get(s1, "DayHigh") < 2000, "WithPartial nie zmienia wyniku zamkniętego");
    }

    [Fact]
    public void Previous_Day_Is_The_Complete_Last_Trading_Day_And_Skips_The_Weekend()
    {
        // poniedziałek 18.01.2027 po otwarciu: poprzedni dzień = piątek 15.01 (dzień handlowy od czwartku 18:00 NY)
        var m1 = Series(U(2027, 1, 10, 23, 0), U(2027, 1, 19, 12, 0), t => 100 + (t % 1000) / 100.0);
        var t0 = U(2027, 1, 18, 15, 0);                       // pn 10:00 NY
        var s = PriceLevels.Compute(m1, t0, LevelsSession.Eth, Instrument.Nq, AllPeriods);
        var fri = m1.Where(b => b.Time >= U(2027, 1, 14, 23, 0) && b.Time < U(2027, 1, 15, 22, 0)).ToArray();
        Assert.Equal(fri.Max(b => b.High), Get(s, "PrevDayHigh")); Assert.Equal(fri.Min(b => b.Low), Get(s, "PrevDayLow"));
        Assert.Equal(fri[0].Open, Get(s, "PrevDayOpen")); Assert.Equal(fri[^1].Close, Get(s, "PrevDayClose"));
        Assert.Equal((fri.Max(b => b.High) + fri.Min(b => b.Low)) / 2, Get(s, "PrevDayMiddle"));
        // bieżący dzień zaczyna się w niedzielę 17.01 o 18:00 NY
        Assert.True(s.TryGet(Def("DayOpen"), out _, out var startSec)); Assert.Equal(U(2027, 1, 17, 23, 0), startSec);
    }

    [Fact]
    public void Eth_Includes_The_Overnight_Spike_Rth_Does_Not_And_Both_Respect_Their_Own_Previous_Day()
    {
        var m1 = Series(U(2027, 1, 10, 23, 0), U(2027, 1, 14, 22, 0), t => 500);
        var spike = U(2027, 1, 13, 8, 0);                      // 03:00 NY, poza RTH
        for (var i = 0; i < m1.Length; i++) if (m1[i].Time == spike) { m1[i].High = 900; m1[i].Low = 400; }
        var t0 = U(2027, 1, 13, 16, 0);                        // 11:00 NY
        var eth = PriceLevels.Compute(m1, t0, LevelsSession.Eth, Instrument.Nq, AllPeriods);
        var rth = PriceLevels.Compute(m1, t0, LevelsSession.Rth, Instrument.Nq, AllPeriods);
        Assert.Equal(900, Get(eth, "DayHigh")); Assert.Equal(400, Get(eth, "DayLow"));
        Assert.Equal(501, Get(rth, "DayHigh")); Assert.Equal(499, Get(rth, "DayLow"));
        Assert.True(rth.TryGet(Def("DayOpen"), out _, out var st)); Assert.Equal(U(2027, 1, 13, 14, 30), st);   // otwarcie RTH 09:30 NY
        Assert.Equal(501, Get(rth, "PrevDayHigh"));            // poprzednia sesja RTH (wtorek)
    }

    [Fact]
    public void Rth_Before_The_Open_Has_No_Current_Day_Yet_And_The_Previous_Is_Yesterdays_Session()
    {
        var m1 = Series(U(2027, 1, 10, 23, 0), U(2027, 1, 14, 22, 0), t => 500);
        var tue = m1.Where(b => b.Time >= U(2027, 1, 12, 14, 30) && b.Time < U(2027, 1, 12, 21, 0)).ToArray();
        for (var i = 0; i < m1.Length; i++) if (m1[i].Time == tue[10].Time) m1[i].High = 777;      // wtorek 09:40 NY
        var s = PriceLevels.Compute(m1, U(2027, 1, 13, 12, 0), LevelsSession.Rth, Instrument.Nq, [LevelPeriod.Day]);   // środa 07:00 NY
        Assert.True(double.IsNaN(Get(s, "DayHigh")));          // środa nie ma jeszcze sesji
        Assert.Equal(777, Get(s, "PrevDayHigh"));              // poprzednia = wtorek, nie poniedziałek
        // otwarta minuta po otwarciu RTH otwiera bieżący dzień, wtorek zostaje „previous”
        var s2 = PriceLevels.WithPartial(s, new M1Bar { Time = U(2027, 1, 13, 14, 30), Open = 520, High = 530, Low = 510, Close = 525 }, LevelsSession.Rth, Instrument.Nq);
        Assert.Equal(530, Get(s2, "DayHigh")); Assert.Equal(777, Get(s2, "PrevDayHigh")); Assert.Equal(520, Get(s2, "DayOpen"));
        // minuta poza RTH niczego nie zmienia
        Assert.Same(s, PriceLevels.WithPartial(s, new M1Bar { Time = U(2027, 1, 13, 13, 0), High = 9999, Low = 1 }, LevelsSession.Rth, Instrument.Nq));
    }

    [Fact]
    public void New_Eth_Trading_Day_Starts_Fresh_At_18_Ny_Even_Before_Its_First_Minute_Is_Closed()
    {
        var m1 = Series(U(2027, 1, 10, 23, 0), U(2027, 1, 13, 20, 0), t => 500);
        var s = PriceLevels.Compute(m1, U(2027, 1, 12, 23, 0), LevelsSession.Eth, Instrument.Nq, [LevelPeriod.Day]);   // wt 18:00 NY: zaczyna się dzień środowy
        Assert.True(double.IsNaN(Get(s, "DayHigh")));
        Assert.Equal(501, Get(s, "PrevDayHigh"));
        Assert.True(s.TryGet(Def("PrevDayHigh"), out _, out var st)); Assert.Equal(U(2027, 1, 12, 23, 0), st);
    }

    [Fact]
    public void Week_And_Month_Roll_Over_Correctly()
    {
        // dane od 1.12.2026 do 6.01.2027; T = wtorek 5.01.2027 15:00 UTC
        var m1 = Series(U(2026, 11, 30, 23, 0), U(2027, 1, 6, 12, 0), t => 100 + ((t - U(2026, 12, 1, 0, 0)) / 86400));   // rośnie o 1 na dobę
        var s = PriceLevels.Compute(m1, U(2027, 1, 5, 15, 0), LevelsSession.Eth, Instrument.Nq, AllPeriods);
        // poprzedni miesiąc = grudzień 2026: ostatni dzień handlowy grudnia to czwartek 31.12 (dzień zaczyna się 30.12 18:00 NY = 30.12 23:00 UTC), cena 100+29
        Assert.Equal(100 + 30 + 1, Get(s, "PrevMonthHigh"), 2);   // 31.12 23:00 UTC kończy wartość 100+30
        Assert.Equal(100, Get(s, "PrevMonthOpen"), 1);
        Assert.True(Get(s, "MonthLow") > Get(s, "PrevMonthHigh") - 5);
        // bieżący tydzień zaczyna się w niedzielę 3.01 18:00 NY; poprzedni = 28.12–1.01 (dzień handlowy 1.01 nie ma danych z piątku)
        Assert.True(s.TryGet(Def("WeekOpen"), out _, out var wk)); Assert.Equal(U(2027, 1, 3, 23, 0), wk);
        Assert.True(Get(s, "PrevWeekHigh") < Get(s, "WeekHigh") + 5);
        // miesiąc: styczeń zaczyna się dniem handlowym 1.01.2027 (od 31.12 18:00 NY = 23:00 UTC), więc 31.12 wieczorem to już styczeń
        Assert.True(s.TryGet(Def("MonthOpen"), out _, out var mo)); Assert.Equal(U(2026, 12, 31, 23, 0), mo);
    }

    [Fact]
    public void Compute_Stops_Early_And_Handles_Empty_Or_Missing_Data()
    {
        Assert.False(PriceLevels.Compute([], long.MaxValue, LevelsSession.Eth, Instrument.Nq, AllPeriods).TryGet(Def("DayHigh"), out _, out _));
        var m1 = Series(U(2027, 1, 11, 23, 0), U(2027, 1, 12, 20, 0), t => 10);
        var s = PriceLevels.Compute(m1, long.MaxValue, LevelsSession.Eth, Instrument.Nq, [LevelPeriod.Day]);
        Assert.False(s.TryGet(Def("PrevDayHigh"), out _, out _));      // tylko jeden dzień danych
        Assert.False(s.TryGet(Def("WeekHigh"), out _, out _));         // okres niewyliczony
        Assert.True(s.TryGet(Def("DayHigh"), out var h, out _)); Assert.Equal(11, h);
    }

    [Fact]
    public void Options_Defaults_Roundtrip_And_Old_Settings_File_Without_The_Field()
    {
        var o = new ChartOptions();
        Assert.Equal(["Year", "Month", "Week", "Session"], o.Separators.Where(kv => kv.Value.Enabled).Select(kv => kv.Key).OrderBy(k => new[] { "Year", "Month", "Week", "Session" }.ToList().IndexOf(k)));
        Assert.Equal(["DayOpen", "PrevDayHigh", "PrevDayLow"], o.Levels.Where(kv => kv.Value.Enabled).Select(kv => kv.Key).Order());
        Assert.Equal(LevelsSession.Eth, o.LevelsBy); Assert.False(o.LevelsToBackground);
        Assert.Equal(7, o.Separators.Count); Assert.Equal(25, o.Levels.Count);
        Assert.Equal(LineKind.DashDot, o.Sep(SepKind.Session).Style); Assert.Equal(LineKind.Dash, o.Level(Def("DayOpen")).Style);

        var store = new SettingsStore(_dir);
        var s = new AppSettings { Chart = o };
        o.Sep(SepKind.Day).Enabled = true; var teal = VdReplay.Core.OrderFlow.ProfileColor.Format(17, 34, 51); o.Sep(SepKind.Day).Color = teal; o.Sep(SepKind.Hour).Style = LineKind.Dot; o.Sep(SepKind.Year).Width = 3;
        o.Level(Def("WeekHigh")).Enabled = true; o.Level(Def("WeekHigh")).Format = LevelLabelFormat.CustomAndValue; o.Level(Def("WeekHigh")).CustomText = "WH";
        o.LevelsBy = LevelsSession.Rth; o.LevelsToBackground = true;
        store.Save(s);
        var back = store.Load().Chart!;
        Assert.True(back.Sep(SepKind.Day).Enabled); Assert.Equal(teal, back.Sep(SepKind.Day).Color); Assert.Equal(LineKind.Dot, back.Sep(SepKind.Hour).Style); Assert.Equal(3, back.Sep(SepKind.Year).Width);
        Assert.True(back.Level(Def("WeekHigh")).Enabled); Assert.Equal("WH", back.Level(Def("WeekHigh")).CustomText); Assert.Equal(LevelLabelFormat.CustomAndValue, back.Level(Def("WeekHigh")).Format);
        Assert.Equal(LevelsSession.Rth, back.LevelsBy); Assert.True(back.LevelsToBackground);

        // stary settings.json bez pola Chart: brak = null (workspace utworzy domyślne), częściowy wpis = reszta domyślna
        File.WriteAllText(store.FilePath, "{ \"ChartSymbol\": \"ES\" }");
        Assert.Null(store.Load().Chart);
        File.WriteAllText(store.FilePath, "{ \"Chart\": { \"Separators\": { \"Day\": { \"Enabled\": true, \"Width\": 99, \"Color\": \"zly\" } } } }");
        var part = store.Load().Chart!;
        Assert.True(part.Sep(SepKind.Day).Enabled); Assert.Equal(5, part.Sep(SepKind.Day).Width); Assert.Null(part.Sep(SepKind.Day).Color);
        Assert.True(part.Sep(SepKind.Year).Enabled); Assert.Equal(25, part.Levels.Count); Assert.True(part.Level(Def("PrevDayHigh")).Enabled);
    }
}
