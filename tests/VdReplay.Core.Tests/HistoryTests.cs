using System.Collections.Concurrent;
using System.Text.Json;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

/// <summary>Ustawienie „History” narzędzi analizy wolumenu: granica (godziny/dni/tygodnie/miesiące/All, zmiana czasu), odniesienie w replayu, migracja domyślnych i brak ładowania dni za granicą.</summary>
public class HistoryTests
{
    private static long Utc(int y, int mo, int d, int h, int mi) => new DateTimeOffset(y, mo, d, h, mi, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    private static long Warsaw(int y, int mo, int d, int h, int mi) =>
        (long)(TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified), MarketTime.Warsaw) - MarketTime.Epoch).TotalSeconds;

    // ───────────────────────── granica ─────────────────────────

    [Fact]
    public void Hours_Are_Exact_Seconds()
    {
        var r = Utc(2026, 8, 20, 13, 30);
        Assert.Equal(r - 4 * 3600, HistorySpan.Hours(4).Boundary(r));
        Assert.Equal(r - 1 * 3600, HistorySpan.Hours(1).Boundary(r));
        Assert.Equal(r - 100 * 3600, HistorySpan.Hours(100).Boundary(r));
    }

    [Fact]
    public void All_Has_No_Boundary()
    {
        Assert.Equal(long.MinValue, HistorySpan.Unlimited().Boundary(Utc(2026, 8, 20, 13, 30)));
        Assert.Equal("All", HistorySpan.Unlimited().Label);
    }

    [Fact]
    public void Days_Weeks_Months_Are_Calendar_In_Chart_Time()
    {
        var r = Warsaw(2026, 8, 20, 15, 30);
        Assert.Equal(Warsaw(2026, 8, 19, 15, 30), HistorySpan.Days(1).Boundary(r));
        Assert.Equal(Warsaw(2026, 8, 13, 15, 30), HistorySpan.Weeks(1).Boundary(r));
        Assert.Equal(Warsaw(2026, 7, 20, 15, 30), HistorySpan.Months(1).Boundary(r));
        Assert.Equal(Warsaw(2026, 5, 20, 15, 30), HistorySpan.Months(3).Boundary(r));
        // koniec miesiąca: 31 marca minus miesiąc = 28 lutego
        Assert.Equal(Warsaw(2026, 2, 28, 10, 0), HistorySpan.Months(1).Boundary(Warsaw(2026, 3, 31, 10, 0)));
    }

    [Fact]
    public void One_Day_Keeps_The_Clock_Time_Across_Spring_And_Autumn_Dst()
    {
        // wiosna (2026-03-29 02:00 → 03:00): doba przez zmianę czasu ma 23 godziny, „1 day” to nadal ta sama godzina na zegarze (12:00)
        var spring = Warsaw(2026, 3, 29, 12, 0);
        Assert.Equal(Warsaw(2026, 3, 28, 12, 0), HistorySpan.Days(1).Boundary(spring));
        Assert.Equal(spring - 23 * 3600, HistorySpan.Days(1).Boundary(spring));
        // jesień (2026-10-25 03:00 → 02:00): doba ma 25 godzin
        var autumn = Warsaw(2026, 10, 25, 12, 0);
        Assert.Equal(Warsaw(2026, 10, 24, 12, 0), HistorySpan.Days(1).Boundary(autumn));
        Assert.Equal(autumn - 25 * 3600, HistorySpan.Days(1).Boundary(autumn));
        // doby poza zmianą czasu mają równo 24 godziny
        Assert.Equal(Warsaw(2026, 3, 30, 12, 0) - 24 * 3600, HistorySpan.Days(1).Boundary(Warsaw(2026, 3, 30, 12, 0)));
        // tydzień przez zmianę czasu: ta sama godzina, 7 dób
        Assert.Equal(Warsaw(2026, 3, 25, 12, 0), HistorySpan.Weeks(1).Boundary(Warsaw(2026, 4, 1, 12, 0)));
        // godziny NIE zależą od zegara: 24 h wstecz przez zmianę czasu to 24 h (czyli 11:00 poprzedniej doby na zegarze)
        Assert.Equal(spring - 24 * 3600, HistorySpan.Hours(24).Boundary(spring));
        Assert.Equal(Warsaw(2026, 3, 28, 11, 0), HistorySpan.Hours(24).Boundary(spring));
    }

    [Fact]
    public void Day_Back_Into_The_Spring_Gap_Uses_The_Nearest_Existing_Hour()
    {
        // 2026-03-30 02:30 minus 1 dzień = 2026-03-29 02:30, której nie ma (02:00 → 03:00): bierzemy 03:30
        var r = Warsaw(2026, 3, 30, 2, 30);
        Assert.Equal(Warsaw(2026, 3, 29, 3, 30), HistorySpan.Days(1).Boundary(r));
    }

    [Fact]
    public void Absurd_Values_Do_Not_Throw()
    {
        var h = new HistorySpan(int.MaxValue, HistoryUnit.Months); h.Normalize();
        var b = h.Boundary(Utc(2026, 8, 20, 13, 30));
        Assert.True(b < Utc(2026, 8, 20, 13, 30));
        Assert.InRange(h.Value, 1, 160);
    }

    [Theory]
    [InlineData(1, HistoryUnit.Hours, "1 hour")]
    [InlineData(4, HistoryUnit.Hours, "4 hours")]
    [InlineData(1, HistoryUnit.Days, "1 day")]
    [InlineData(2, HistoryUnit.Weeks, "2 weeks")]
    [InlineData(1, HistoryUnit.Months, "1 month")]
    public void Label_Reads_Naturally(int v, HistoryUnit u, string label) => Assert.Equal(label, new HistorySpan(v, u).Label);

    // ───────────────────────── indeks świecy / replay ─────────────────────────

    private static Candle Cd(long t) => new() { Time = t, Open = 100, High = 101, Low = 99, Close = 100, Volume = 10 };

    private static Candle[] Minutes(long from, int count) =>
        Enumerable.Range(0, count).Select(i => Cd(from + i * 60L)).ToArray();

    [Fact]
    public void First_Index_Is_The_First_Candle_At_Or_After_The_Boundary()
    {
        var t0 = Utc(2026, 8, 20, 0, 0);
        var c = Minutes(t0, 600);                                   // 10 godzin co minutę
        var last = c[^1].Time + 60;                                 // koniec ostatniej świecy = 09:59 + 1 min
        long Time(int i) => c[i].Time;
        // 4 godziny od końca ostatniej świecy: granica 06:00 → świeca 360
        Assert.Equal(360, HistoryWindow.FirstIndex(Time, c.Length, HistorySpan.Hours(4), last));
        Assert.Equal(540, HistoryWindow.FirstIndex(Time, c.Length, HistorySpan.Hours(1), last));
        Assert.Equal(0, HistoryWindow.FirstIndex(Time, c.Length, HistorySpan.Unlimited(), last));
        Assert.Equal(0, HistoryWindow.FirstIndex(Time, c.Length, HistorySpan.Days(1), last));   // historia dłuższa niż wykres
        // granica dokładnie na świecy: ta świeca jest objęta (>=)
        Assert.Equal(360, HistoryWindow.FirstIndex(Time, c.Length, new HistorySpan(4, HistoryUnit.Hours), c[360].Time + 4 * 3600));
    }

    [Fact]
    public void Last_Candle_Is_Always_Covered_Even_When_History_Is_Shorter_Than_The_Candle()
    {
        var t0 = Utc(2026, 8, 20, 0, 0);
        var c = Enumerable.Range(0, 10).Select(i => Cd(t0 + i * 86400L)).ToArray();   // świece dzienne
        long Time(int i) => c[i].Time;
        Assert.Equal(c.Length - 1, HistoryWindow.FirstIndex(Time, c.Length, HistorySpan.Hours(1), c[^1].Time + 86400));
    }

    [Fact]
    public void In_A_Replay_The_Reference_Is_The_Cursor_Minute_Not_The_Future_Candle_End()
    {
        // wykres 1h: świeca w budowie kończy się godzinę po T, ale „ostatnie dane” to T (koniec minuty kursora)
        var t0 = Utc(2026, 8, 20, 0, 0);
        var c = Enumerable.Range(0, 48).Select(i => Cd(t0 + i * 3600L)).ToArray();
        var cursorMinute = c[40].Time + 20 * 60;                    // T = 16:20:xx → minuta 16:20
        var lastEnd = c[40].Time + 3600;
        var refReplay = HistoryWindow.Reference(lastEnd, cursorMinute);
        Assert.Equal(cursorMinute + 60, refReplay);
        Assert.Equal(lastEnd, HistoryWindow.Reference(lastEnd, null));
        long Time(int i) => c[i].Time;
        // 4 godziny wstecz od 16:21 = 12:21 → pierwsza świeca >= to 13:00 (indeks 37)
        Assert.Equal(37, HistoryWindow.FirstIndex(Time, 41, HistorySpan.Hours(4), refReplay));
        // bez replaya (koniec świecy 17:00) granica 13:00 → indeks 37 także, ale z krótszą historią widać różnicę: 20 minut
        Assert.Equal(40, HistoryWindow.FirstIndex(Time, 41, HistorySpan.Hours(1), refReplay));   // 15:21 → 16:00
        Assert.Equal(40, HistoryWindow.FirstIndex(Time, 41, HistorySpan.Hours(1), lastEnd));     // 16:00 → 16:00 (świeca objęta, bo >=)
    }

    [Fact]
    public void Boundary_Is_Stable_Within_A_Minute_Of_Replay_Time()
    {
        var h = HistorySpan.Days(1);
        var c0 = Utc(2026, 8, 20, 13, 30);
        // dwa kolejne klatki replaya w tej samej minucie dają tę samą granicę (cache nie przepada co klatkę)
        Assert.Equal(h.Boundary(HistoryWindow.Reference(c0 + 3600, c0)), h.Boundary(HistoryWindow.Reference(c0 + 3600, c0)));
    }

    // ───────────────────────── domyślne i migracja ─────────────────────────

    [Fact]
    public void Defaults_Per_Tool()
    {
        Assert.Equal("4 hours", new FootprintSettings().History.Label);
        Assert.Equal("1 day", new PowerTradeSettings().History.Label);
        Assert.Equal("1 month", new StepProfileSettings().History.Label);
        Assert.Equal("1 day", new TimeStatsSettings().History.Label);
        Assert.Equal("1 day", new TimeHistSettings().History.Label);
        Assert.Equal("1 week", new VwapSettings().History.Label);
        Assert.Equal("1 day", new IndicatorSettings().History.Label);
        var v = new VaSettings();
        Assert.All(v.Steps, s => Assert.Equal("1 month", s.History.Label));
        Assert.All(v.Vwaps, s => Assert.Equal("1 week", s.History.Label));
        Assert.All(v.Power, s => Assert.Equal("1 day", s.History.Label));
        // instancje nie dzielą jednego obiektu
        v.Steps[0].History.Value = 5; v.Power[0].History.All = true;
        Assert.Equal(1, v.Steps[1].History.Value); Assert.False(v.Power[1].History.All);
    }

    [Fact]
    public void Old_Saved_Settings_Without_History_Migrate_To_The_Defaults()
    {
        var oldVa = JsonSerializer.Deserialize<VaSettings>("""{"Steps":[{"Enabled":true,"Value":3}],"Vwaps":[{"Enabled":true}],"Power":[{"Enabled":true,"TotalVolume":70}],"TimeStats":{"Enabled":true},"TimeHist":{"Enabled":true}}""")!;
        oldVa.Normalize();
        Assert.Equal("1 month", oldVa.Steps[0].History.Label); Assert.Equal("1 month", oldVa.Steps[4].History.Label);
        Assert.Equal("1 week", oldVa.Vwaps[0].History.Label);
        Assert.Equal("1 day", oldVa.Power[0].History.Label); Assert.Equal(70, oldVa.Power[0].TotalVolume);
        Assert.Equal("1 day", oldVa.TimeStats.History.Label); Assert.Equal("1 day", oldVa.TimeHist.History.Label);

        var oldFp = JsonSerializer.Deserialize<FootprintSettings>("""{"Enabled":true,"Left":2}""")!; oldFp.Normalize();
        Assert.Equal("4 hours", oldFp.History.Label);
        var oldInd = JsonSerializer.Deserialize<IndicatorSettings>("""{"Delta":true,"Cvd":true}""")!; oldInd.Normalize();
        Assert.Equal("1 day", oldInd.History.Label);

        // pole null / śmieci w pliku też kończą na domyślnych albo w zakresie
        var broken = JsonSerializer.Deserialize<FootprintSettings>("""{"History":null}""")!; broken.Normalize();
        Assert.Equal("4 hours", broken.History.Label);
        var wild = JsonSerializer.Deserialize<PowerTradeSettings>("""{"History":{"Value":-5,"Unit":99}}""")!; wild.Normalize();
        Assert.Equal(1, wild.History.Value); Assert.Equal(HistoryUnit.Days, wild.History.Unit);
    }

    [Fact]
    public void History_Survives_Json_Round_Trip_In_Chart_Spec_And_Clones_Are_Independent()
    {
        var spec = ChartSpec.Of("NQ", "1m", "ETH");
        spec.Footprint = new FootprintSettings { Enabled = true, History = HistorySpan.Hours(8) };
        spec.Va = new VaSettings();
        spec.Va.Steps[1].History = HistorySpan.Weeks(2); spec.Va.Vwaps[2].History = HistorySpan.Unlimited(); spec.Va.Power[0].History = HistorySpan.Hours(3);
        spec.Va.TimeStats.History = HistorySpan.Days(2); spec.Va.TimeHist.History = HistorySpan.Months(1);
        spec.Indicators = new IndicatorSettings { Delta = true, History = HistorySpan.Hours(12) };
        var back = JsonSerializer.Deserialize<ChartSpec>(JsonSerializer.Serialize(spec.Clone()))!;
        Assert.Equal("8 hours", back.Footprint!.History.Label);
        Assert.Equal("2 weeks", back.Va!.Steps[1].History.Label); Assert.True(back.Va.Vwaps[2].History.All);
        Assert.Equal("3 hours", back.Va.Power[0].History.Label);
        Assert.Equal("2 days", back.Va.TimeStats.History.Label); Assert.Equal("1 month", back.Va.TimeHist.History.Label);
        Assert.Equal("12 hours", back.Indicators!.History.Label);

        var fp = new FootprintSettings(); var copy = fp.Clone(); copy.History.Value = 9;
        Assert.Equal(4, fp.History.Value);
        var ind = new IndicatorSettings(); var ic = ind.Clone(); ic.History.All = true;
        Assert.False(ind.History.All);
    }

    // ───────────────────────── brak ładowania za granicą ─────────────────────────

    private static (FootprintStore Store, ConcurrentDictionary<string, int> Loads, Candle[] Candles, int Days) Setup()
    {
        // 12 dób co 1 minuta ruchu: tiki i świece 1m z 12 dni (UTC)
        var days = new Dictionary<string, TickDay>(); var m1 = new List<M1Bar>();
        for (var d = 0; d < 12; d++)
        {
            var a = Syn.Us(2026, 5, 4 + d, 0, 0); var b = Syn.Us(2026, 5, 4 + d + 1, 0, 0);
            var td = Syn.Ticks(a, b, 100 + d, 20000, maxGapMs: 60_000);
            days[$"2026-05-{4 + d:00}"] = td; m1.AddRange(Syn.M1(td));
        }
        var loads = new ConcurrentDictionary<string, int>();
        var store = new FootprintStore(Instrument.Nq, days.Keys, k => { loads.AddOrUpdate(k, 1, (_, n) => n + 1); return days[k]; }, maxDays: 40);
        var candles = Aggregator.Aggregate(m1.ToArray(), ChartInterval.M5, SessionMode.Eth, Instrument.Nq);
        return (store, loads, candles, 12);
    }

    private static void GetBlocking(FootprintFeed feed, Candle[] c, int first, int last)
    {
        for (var i = 0; i < 600; i++)
        {
            feed.Get(c, c.Length, first, last, ChartInterval.M5, SessionMode.Eth, 1, null, out var pending);
            if (!pending) return;
            Thread.Sleep(10);
        }
        throw new InvalidOperationException("dzień się nie policzył");
    }

    /// <summary>Tak samo jak wykres: widoczny zakres ucięty do historii narzędzia.</summary>
    private static (int First, int Last) Limit(Candle[] c, int viewFirst, int viewLast, HistorySpan h)
    {
        var refSec = HistoryWindow.Reference(c[^1].Time + 300, null);
        var hIdx = HistoryWindow.FirstIndex(i => c[i].Time, c.Length, h, refSec);
        return (Math.Max(viewFirst, hIdx), viewLast);
    }

    [Fact]
    public void Scrolling_Left_Past_The_Boundary_Loads_No_Older_Days_For_The_Tool()
    {
        var (store, loads, c, days) = Setup();
        using var feed = new FootprintFeed(Instrument.Nq, store);
        var h = HistorySpan.Hours(4);

        // widok na końcu danych: ostatnie 150 świec 5m
        var (f1, l1) = Limit(c, c.Length - 150, c.Length - 1, h);
        GetBlocking(feed, c, f1, l1);
        var afterEnd = loads.Keys.OrderBy(x => x).ToArray();
        Assert.True(afterEnd.Length <= 2, string.Join(",", afterEnd));        // 4 godziny leżą w najwyżej dwóch dobach UTC

        // przewijanie w lewo o 5 dni: zakres ucięty do granicy — żadnych nowych dni, ani jednego nowego wywołania ładowania
        var before = loads.Values.Sum();
        foreach (var back in new[] { 100, 300, 864, 2000 })
        {
            var (f, l) = Limit(c, c.Length - 150 - back, c.Length - 1 - back, h);
            if (l >= f) GetBlocking(feed, c, f, l);
        }
        Assert.Equal(before, loads.Values.Sum());
        Assert.Equal(afterEnd, loads.Keys.OrderBy(x => x).ToArray());
    }

    [Fact]
    public void Without_A_Limit_Scrolling_Left_Loads_Older_Days_Which_Is_What_History_Prevents()
    {
        var (store, loads, c, _) = Setup();
        using var feed = new FootprintFeed(Instrument.Nq, store);
        var h = HistorySpan.Unlimited();
        GetBlocking(feed, c, c.Length - 150, c.Length - 1);
        var one = loads.Count;
        var (f, l) = Limit(c, c.Length - 150 - 864, c.Length - 1 - 864, h);
        GetBlocking(feed, c, f, l);
        Assert.True(loads.Count > one);
    }

    [Fact]
    public void Day_History_Touches_At_Most_The_Days_Inside_The_Boundary()
    {
        var (store, loads, c, days) = Setup();
        using var feed = new FootprintFeed(Instrument.Nq, store);
        var h = HistorySpan.Days(1);
        var (f, l) = Limit(c, 0, c.Length - 1, h);                           // widok „od początku”: cały wykres
        Assert.True(f > c.Length - 400, $"{f} of {c.Length}");              // 1 doba 5m ≈ 288 świec
        GetBlocking(feed, c, f, l);
        Assert.True(loads.Count <= 3, string.Join(",", loads.Keys));
        Assert.True(loads.Count < days);
    }

    // ───────────────────────── wznawialne wykrywanie Big trades ─────────────────────────

    private static TickDay BusyDay() => Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 12, 14, 0), 7, 20000, maxGapMs: 2500);

    [Fact]
    public void Resumed_Power_Scan_Equals_One_Shot_Detect_For_Any_Split()
    {
        var td = BusyDay();
        var s = new PowerTradeSettings { TotalVolume = 30, IntervalSec = 10, FilterDelta = 0 };
        var from = Syn.Us(2026, 5, 12, 12, 0); var to = Syn.Us(2026, 5, 12, 14, 0);
        var oneShot = PowerTrades.Detect(td, from, to, s, 0.25);
        Assert.True(oneShot.Count > 5, "dane testowe muszą dawać strefy: " + oneShot.Count);
        foreach (var parts in new[] { 2, 7, 53 })
        {
            var sc = new PowerTrades.Scan(td, from);
            for (var i = 1; i <= parts; i++) PowerTrades.Advance(sc, from + (to - from) / parts * i + (i == parts ? 1 : 0), s, 0.25);
            Assert.Equal(oneShot, sc.Zones);
        }
    }

    [Fact]
    public void Power_Scan_Only_Scans_New_Ticks_And_Never_Looks_Past_The_Requested_End()
    {
        var td = BusyDay();
        var s = new PowerTradeSettings { TotalVolume = 30, IntervalSec = 10 };
        var from = Syn.Us(2026, 5, 12, 12, 0);
        var sc = new PowerTrades.Scan(td, from);
        var mid = Syn.Us(2026, 5, 12, 13, 0);
        PowerTrades.Advance(sc, mid, s, 0.25);
        var firstHalf = sc.Scanned; var zones = sc.Zones.Count;
        Assert.True(zones > 0);
        Assert.All(sc.Zones, z => Assert.True(z.EndUs < mid));                 // nic z przyszłości (replay: T)
        PowerTrades.Advance(sc, mid, s, 0.25);                                 // ta sama klatka: zero pracy
        Assert.Equal(firstHalf, sc.Scanned);
        PowerTrades.Advance(sc, mid + 5_000_000, s, 0.25);                     // 5 s dalej: tylko nowe ticki
        Assert.True(sc.Scanned - firstHalf < 30);
        var oneShot = PowerTrades.Detect(td, from, mid + 5_000_000, s, 0.25);
        Assert.Equal(oneShot, sc.Zones);
    }

    [Fact]
    public void Power_Zone_Is_Final_Once_Found_Later_Ticks_Never_Change_It()
    {
        var td = BusyDay();
        var s = new PowerTradeSettings { TotalVolume = 30, IntervalSec = 10 };
        var from = Syn.Us(2026, 5, 12, 12, 0);
        var early = PowerTrades.Detect(td, from, Syn.Us(2026, 5, 12, 12, 30), s, 0.25);
        var late = PowerTrades.Detect(td, from, Syn.Us(2026, 5, 12, 14, 0), s, 0.25);
        Assert.Equal(early, late.Take(early.Count).ToList());
    }
}
