using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class TickIntervalParseTests
{
    [Theory]
    [InlineData("1000V", "1000V")] [InlineData("500v", "500V")] [InlineData("100T", "100T")] [InlineData(" 1t ", "1T")] [InlineData("5000V", "5000V")]
    [InlineData("120T", "120T")]   // T nie jest przeliczane na godziny jak 120m
    public void Parses_Volume_And_Tick_Intervals(string text, string label)
    {
        Assert.True(ChartInterval.TryParse(text, out var iv, out var err), err);
        Assert.Equal(label, iv.Label);
        Assert.True(iv.IsTickBased);
        Assert.False(iv.IsTime);
        Assert.Equal(0, iv.Minutes);
        Assert.False(iv.IsPreset);
        Assert.Equal(iv, ChartInterval.Parse(iv.Label));   // zapis układu = etykieta
    }

    [Theory]
    [InlineData("0V")] [InlineData("0T")] [InlineData("V")] [InlineData("1.5T")] [InlineData("-5V")] [InlineData("1000001V")] [InlineData("99999999T")]
    public void Rejects_Bad_Tick_Intervals(string text)
    {
        Assert.False(ChartInterval.TryParse(text, out _, out var err));
        Assert.NotEmpty(err);
    }

    [Fact]
    public void Time_Intervals_Are_Unchanged()
    {
        Assert.True(ChartInterval.M5.IsTime);
        Assert.Equal(5, ChartInterval.M5.Minutes);
        Assert.False(ChartInterval.H1.IsTickBased);
        Assert.Equal("5m", ChartInterval.Parse("5m").Label);
        Assert.Equal(1440, ChartInterval.D1.Minutes);
    }

    [Fact]
    public void Layout_Roundtrips_Tick_Interval_And_Keeps_Old_Ones()
    {
        var st = new ChartLayoutState { Charts = [ChartSpec.Of("MNQ", "1000V", "ETH"), ChartSpec.Of("MNQ", "90m", "ETH"), ChartSpec.Of("MNQ", "nonsense", "ETH")] };
        st.Normalize();
        Assert.Equal(["1000V", "90m", "5m"], st.Charts.Select(c => c.Interval).ToArray());
    }

    [Fact]
    public void Locator_And_Aggregator_Do_Not_Take_Tick_Intervals()
    {
        var iv = ChartInterval.Parse("100T");
        Assert.Throws<ArgumentException>(() => new CandleLocator(iv, SessionMode.Eth, Instrument.Nq));
        Assert.Empty(Aggregator.Aggregate([], iv, SessionMode.Eth, Instrument.Nq));
    }

    [Fact]
    public void Countdown_Text_For_Remaining_Units()
    {
        Assert.Equal("312 left", CandleCountdown.FormatLeft(312));
        Assert.Equal("0 left", CandleCountdown.FormatLeft(-4));
        Assert.Equal("1 250 left", CandleCountdown.FormatLeft(1250));
    }
}

public class TickCandleBuilderTests
{
    private static readonly Instrument Nq = Instrument.Nq;
    private static TickCandleBuilder B(string iv, SessionMode m = SessionMode.Eth) => new(ChartInterval.Parse(iv), m, Nq);
    private static readonly long T0 = Syn.Us(2026, 5, 12, 14, 0);   // 10:00 NY (RTH)

    [Fact]
    public void Tick_Candles_Close_After_N_Trades_And_Next_Opens_On_Next_Trade()
    {
        var b = B("3T");
        for (var i = 0; i < 7; i++) b.Add(T0 + i * 1_000_000L, 100 + i, 2);
        Assert.Equal(3, b.Count);                       // 3 + 3 + 1
        Assert.Equal(2, b.ClosedCount);
        Assert.True(b.HasOpen);
        Assert.Equal(2, b.Remaining);
        Assert.Equal(100, b.Items[0].Open); Assert.Equal(102, b.Items[0].High); Assert.Equal(102, b.Items[0].Close); Assert.Equal(6, b.Items[0].Volume);
        Assert.Equal(103, b.Items[1].Open); Assert.Equal(100, b.Items[0].Low);
        Assert.Equal(106, b.Items[2].Open); Assert.Equal(2, b.Items[2].Volume);
        // czasy: otwarcie = pierwsza transakcja, zamknięcie = ostatnia
        Assert.Equal(T0, b.OpenUs[0]); Assert.Equal(T0 + 2_000_000L, b.CloseUs[0]);
        Assert.Equal(T0 + 3_000_000L, b.OpenUs[1]); Assert.Equal(T0 + 5_000_000L, b.CloseUs[1]);
        Assert.Equal(T0 / 1_000_000L, b.Items[0].Time);
    }

    [Fact]
    public void Exactly_N_Trades_Leaves_No_Empty_Candle()
    {
        var b = B("3T");
        for (var i = 0; i < 6; i++) b.Add(T0 + i, 100, 1);
        Assert.Equal(2, b.Count); Assert.False(b.HasOpen); Assert.Equal(3, b.Remaining);
    }

    [Fact]
    public void Volume_Candles_Split_The_Crossing_Trade_And_Carry_The_Excess()
    {
        var b = B("5V");
        b.Add(T0, 100, 4);
        b.Add(T0 + 1, 101, 4);      // 1 domyka świecę, 3 przechodzi dalej
        b.Add(T0 + 2, 102, 4);      // 2 domyka drugą, 2 w trzeciej
        Assert.Equal(3, b.Count);
        Assert.Equal([5L, 5L, 2L], b.Items.Take(3).Select(c => c.Volume).ToArray());
        Assert.Equal(101, b.Items[0].High); Assert.Equal(101, b.Items[0].Close);
        Assert.Equal(101, b.Items[1].Open); Assert.Equal(102, b.Items[1].Close);
        Assert.Equal(102, b.Items[2].Open);
        Assert.Equal(3, b.Remaining);
        Assert.Equal(T0 + 1, b.CloseUs[0]); Assert.Equal(T0 + 1, b.OpenUs[1]);
    }

    [Fact]
    public void Huge_Trade_Makes_Several_Full_Candles()
    {
        var b = B("5V");
        Assert.True(b.Add(T0, 100, 12));
        Assert.Equal([5L, 5L, 2L], b.Items.Take(3).Select(c => c.Volume).ToArray());
        Assert.Equal(3, b.Count); Assert.Equal(3, b.Remaining);
    }

    [Fact]
    public void Volume_Candle_Of_Exact_N_Is_Complete_And_Zero_Volume_Does_Not_Open_One()
    {
        var b = B("5V");
        b.Add(T0, 100, 3); b.Add(T0 + 1, 101, 2);
        Assert.Equal(1, b.Count); Assert.False(b.HasOpen); Assert.Equal(5, b.Remaining);
        b.Add(T0 + 2, 105, 0);
        Assert.Equal(1, b.Count);
    }

    [Fact]
    public void Candle_Never_Crosses_The_Trading_Day_Boundary()
    {
        var b = B("1000T");
        var before = Syn.NyUs(2026, 5, 12, 16, 59);   // jeszcze dzień handlowy 12.05 (kończy się 17:00 NY)
        var after = Syn.NyUs(2026, 5, 12, 18, 0);     // początek dnia handlowego 13.05
        b.Add(before, 100, 1); b.Add(before + 1_000_000, 101, 1);
        b.Add(after, 102, 1); b.Add(after + 1_000_000, 103, 1);
        Assert.Equal(2, b.Count);
        Assert.Equal(2, b.Items[0].Volume); Assert.Equal(101, b.Items[0].Close);
        Assert.Equal(102, b.Items[1].Open); Assert.Equal(2, b.Items[1].Volume);
        Assert.Equal(after / 1_000_000L, b.Items[1].Time);
        // przy wolumenie też: nadmiar nie przechodzi przez granicę — nowy dzień zaczyna od zera
        var v = B("5V");
        v.Add(before, 100, 3); v.Add(after, 101, 4);
        Assert.Equal([3L, 4L], v.Items.Take(2).Select(c => c.Volume).ToArray());
        Assert.Equal(1, v.ClosedCount);
    }

    [Fact]
    public void Rth_Mode_Skips_Trades_Outside_The_Session()
    {
        var b = B("2T", SessionMode.Rth);
        b.Add(Syn.NyUs(2026, 5, 12, 9, 29), 100, 1);    // przed otwarciem 9:30
        b.Add(Syn.NyUs(2026, 5, 12, 9, 30), 101, 1);
        b.Add(Syn.NyUs(2026, 5, 12, 16, 0), 102, 1);    // zamknięcie: poza sesją
        b.Add(Syn.NyUs(2026, 5, 12, 15, 59), 103, 1);
        Assert.Equal(1, b.Count); Assert.Equal(2, b.Items[0].Volume);   // 9:30 i 15:59, dwie transakcje
        Assert.Equal(101, b.Items[0].Open);
        Assert.Equal(103, b.Items[0].Close);
    }

    [Theory]
    [InlineData("25T")] [InlineData("40V")] [InlineData("7V")] [InlineData("1T")]
    public void Incremental_Equals_One_Shot(string iv)
    {
        var a = Syn.Ticks(Syn.Us(2026, 5, 12, 21, 0), Syn.Us(2026, 5, 13, 23, 0), 7, maxGapMs: 3000);   // przechodzi przez 18:00 NY
        var one = B(iv); one.AddRange(a, 0, a.Count);
        var inc = B(iv);
        var rnd = new Random(3); var i = 0;
        while (i < a.Count) { var k = Math.Min(a.Count, i + rnd.Next(1, 300)); inc.AddRange(a, i, k); i = k; }
        Assert.True(one.Count > 20);
        Assert.Equal(one.Count, inc.Count);
        for (var j = 0; j < one.Count; j++)
        {
            Assert.Equal(one.Items[j], inc.Items[j]);
            Assert.Equal(one.OpenUs[j], inc.OpenUs[j]); Assert.Equal(one.CloseUs[j], inc.CloseUs[j]);
        }
        Assert.Equal(one.Remaining, inc.Remaining);
        // suma wolumenów = wolumen ticków w sesji (nic nie ginie przy dzieleniu)
        Assert.Equal(Enumerable.Range(0, a.Count).Sum(x => a.Volume[x]), one.Items.Take(one.Count).Sum(c => c.Volume));
    }

    [Theory]
    [InlineData("40V")] [InlineData("25T")]
    public void Restore_Checkpoint_Then_Refeed_Equals_Building_To_That_Moment(string iv)
    {
        var a = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 14, 12, 0), 9, maxGapMs: 3000);   // 2 doby, przechodzi przez 18:00 NY
        Assert.True(a.Count > 30000);
        var live = B(iv); live.AddRange(a, 0, a.Count);
        var rnd = new Random(5);
        // kolejne cofnięcia (malejące czasy, z przerwami w tym samym dniu i na poprzedni dzień)
        var targets = Enumerable.Range(0, 12).Select(_ => a.TimeUs[rnd.Next(a.Count)]).OrderByDescending(x => x).ToList();
        foreach (var t in targets)
        {
            var cp = live.RestoreBefore(t);
            if (cp is null) { live = B(iv); cp = 0; }
            var from = 0; while (from < a.Count && a.TimeUs[from] < cp) from++;
            var to = 0; while (to < a.Count && a.TimeUs[to] <= t) to++;
            live.AddRange(a, from, to);
            var fresh = B(iv); fresh.AddRange(a, 0, to);
            Assert.Equal(fresh.Count, live.Count);
            for (var j = 0; j < fresh.Count; j++)
            {
                Assert.True(fresh.Items[j].Equals(live.Items[j]), $"t={t} świeca {j}");
                Assert.Equal(fresh.OpenUs[j], live.OpenUs[j]); Assert.Equal(fresh.CloseUs[j], live.CloseUs[j]);
            }
            Assert.Equal(fresh.Remaining, live.Remaining);
        }
    }

    [Fact]
    public void Volume_Candles_Have_Exactly_N_Except_Last_Of_A_Day()
    {
        var a = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 12, 20, 0), 5, maxGapMs: 2000);
        var b = B("50V"); b.AddRange(a, 0, a.Count);
        for (var i = 0; i < b.ClosedCount; i++) Assert.Equal(50, b.Items[i].Volume);
    }
}

public class TickTimeAxisTests
{
    [Fact]
    public void Per_Candle_Axis_Interpolates_To_The_Next_Open_And_Survives_Equal_Times()
    {
        var c = new Candle[] { new() { Time = 100 }, new() { Time = 130 }, new() { Time = 130 }, new() { Time = 200 } };
        var ax = new VdReplay.Core.Drawing.TimeAxis(c, 4, 60, perCandle: true);
        Assert.Equal(0.5, ax.Index(115), 6);
        Assert.Equal(2.0, ax.Index(130), 6);        // równe czasy: ostatnia świeca z tym czasem
        Assert.Equal(2.5, ax.Index(165), 6);
        Assert.Equal(3.0, ax.Index(200), 6);
        Assert.Equal(115, ax.Time(0.5));
        Assert.Equal(130, ax.Time(1.5));            // świeca o zerowej długości nie dzieli przez zero
        Assert.Equal(230, ax.Time(3.5));            // za ostatnią: span
        var fixedAx = new VdReplay.Core.Drawing.TimeAxis(c, 4, 60);
        Assert.Equal(2.0, fixedAx.Index(130), 6);   // oś czasowa bez zmian
    }
}

public class TickCandleEngineTests
{
    private static readonly Instrument Nq = Instrument.Nq;

    private static (MemoryTicks prov, M1Bar[] m1, long ts) Setup()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 11, 12, 0), Syn.Us(2026, 5, 12, 0, 0), 1, maxGapMs: 8000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 12, 0, 0), Syn.Us(2026, 5, 13, 0, 0), 2, d1.Price[d1.Count - 1], maxGapMs: 8000);
        var d3 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 16, 0), 3, d2.Price[d2.Count - 1], maxGapMs: 8000);
        var prov = new MemoryTicks();
        prov.Add("2026-05-11", d1); prov.Add("2026-05-12", d2); prov.Add("2026-05-13", d3);
        var m1 = Syn.M1(d1, d2, d3);
        return (prov, m1, m1[0].Time);
    }

    /// <summary>Doczytuje wszystkie starsze dni (jak przewijanie wykresu do początku archiwum) — historia silników zaczynających w różnych chwilach staje się porównywalna.</summary>
    internal static void LoadAllOlder(ReplayEngine e) { while (e.LoadOlderSync() >= 0) { } }

    private static void SameItems(ReplayEngine a, ReplayEngine b, string what)
    {
        LoadAllOlder(a); LoadAllOlder(b);
        Assert.True(a.Count == b.Count, $"{what}: {a.Count} != {b.Count}");
        for (var i = 0; i < a.Count; i++) Assert.True(a.Items[i].Equals(b.Items[i]), $"{what}: świeca {i}");
        Assert.Equal(a.TickCandles!.Remaining, b.TickCandles!.Remaining);
        for (var i = 0; i < a.Count; i++) { Assert.Equal(a.TickCandles.OpenUs[i], b.TickCandles.OpenUs[i]); Assert.Equal(a.TickCandles.CloseUs[i], b.TickCandles.CloseUs[i]); }
    }

    [Theory]
    [InlineData("100T")] [InlineData("60V")]
    public void Stepping_Equals_Fresh_Seek_And_Rewind(string ivText)
    {
        var (prov, m1, ts) = Setup();
        var iv = ChartInterval.Parse(ivText);
        var start = Syn.Us(2026, 5, 12, 20, 0);
        var mid = Syn.Us(2026, 5, 13, 3, 17);
        var end = Syn.Us(2026, 5, 13, 11, 5);

        var live = new ReplayEngine(Nq, m1, prov, ts, iv, SessionMode.Eth);
        Syn.Sync(prov, () => live.Seek(start));
        Assert.NotNull(live.TickCandles);
        var n0 = live.Count;
        Assert.True(n0 > 0);     // historia z poprzednich dni (w tym 4 dni wstecz)

        // odtwarzanie tik po tiku przez północ UTC do `mid`
        Syn.Sync(prov, () => live.AdvanceTo(mid));
        var fresh = new ReplayEngine(Nq, m1, prov, ts, iv, SessionMode.Eth);
        Syn.Sync(prov, () => fresh.Seek(mid));
        SameItems(live, fresh, "AdvanceTo vs Seek");

        // skok do przodu (nie gubi ticków pomiędzy)
        Syn.Sync(prov, () => live.Seek(end));
        var fresh2 = new ReplayEngine(Nq, m1, prov, ts, iv, SessionMode.Eth);
        Syn.Sync(prov, () => fresh2.Seek(end));
        SameItems(live, fresh2, "Seek vs fresh Seek");

        // cofnięcie
        Syn.Sync(prov, () => live.Rewind(mid));
        SameItems(live, fresh, "Rewind vs fresh Seek");

        // zmiana interwału na czasowy i z powrotem
        live.Rebuild(ChartInterval.M5, SessionMode.Eth);
        Assert.Null(live.TickCandles);
        live.Rebuild(iv, SessionMode.Eth);
        SameItems(live, fresh, "Rebuild");
    }

    [Fact]
    public void Candle_Step_Advances_To_The_First_Trade_Of_A_New_Candle()
    {
        var (prov, m1, ts) = Setup();
        var e = new ReplayEngine(Nq, m1, prov, ts, ChartInterval.Parse("30T"), SessionMode.Eth);
        prov.PreloadAll();
        Syn.Sync(prov, () => e.Seek(Syn.Us(2026, 5, 12, 20, 0)));
        for (var i = 0; i < 5; i++)
        {
            var n = e.Count;
            Syn.Sync(prov, () => e.StepCandle());
            Assert.Equal(n + 1, e.Count);
            Assert.Equal(1, e.TickCandles!.Items[e.Count - 1].Volume > 0 ? 1 : 0);
        }
    }

    [Fact]
    public void Time_Candles_Are_Untouched()
    {
        var (prov, m1, ts) = Setup();
        var e = new ReplayEngine(Nq, m1, prov, ts, ChartInterval.M5, SessionMode.Eth);
        Syn.Sync(prov, () => e.Seek(Syn.Us(2026, 5, 13, 3, 0)));
        Assert.Null(e.TickCandles);
        Assert.True(e.Count > 100);
    }
}

/// <summary>Dostawca ticków z odciskiem plików (jak prawdziwy magazyn) — pozwala testować cache na dysku.</summary>
internal sealed class StampedTicks(MemoryTicks inner, long stamp = 4242) : ITickDayProvider
{
    public IReadOnlyList<string> Days => inner.Days;
    public bool TryGet(string day, out TickDay ticks) => inner.TryGet(day, out ticks);
    public TickDay Load(string day) => inner.Load(day);
    public void Prefetch(string day) { }
    public long Stamp(string day) => stamp;
}

public class TickCandleHistoryTests
{
    private static readonly Instrument Nq = Instrument.Nq;

    private static MemoryTicks Week()
    {
        // pięć dób UTC ciągłych ticków (pon 11.05 – pt 15.05), 18:00 NY wypada w środku każdej doby
        var prov = new MemoryTicks(); var px = 20000.0;
        for (var d = 11; d <= 15; d++)
        {
            var t = Syn.Ticks(Syn.Us(2026, 5, d, 0, 0), Syn.Us(2026, 5, d + 1, 0, 0), d, px, maxGapMs: 6000);
            px = t.Price[t.Count - 1];
            prov.Add($"2026-05-{d:00}", t);
        }
        return prov;
    }

    private static TickCandleBuilder Continuous(MemoryTicks prov, string iv, SessionMode mode)
    {
        var b = new TickCandleBuilder(ChartInterval.Parse(iv), mode, Nq);
        foreach (var day in prov.Days) { var td = prov.Load(day); b.AddRange(td, 0, td.Count); }
        return b;
    }

    [Theory]
    [InlineData("40V", SessionMode.Eth)] [InlineData("40V", SessionMode.Rth)] [InlineData("25T", SessionMode.Eth)] [InlineData("25T", SessionMode.Rth)]
    public void Assembled_Days_Equal_Continuous_Building(string ivText, SessionMode mode)
    {
        var prov = Week(); var iv = ChartInterval.Parse(ivText); var rth = mode == SessionMode.Rth;
        var one = Continuous(prov, ivText, mode);
        // dni od najnowszego do najstarszego, składane przez Prepend (tak jak doczytywanie przy przewijaniu)
        var key0 = VtDay.KeyOf(Syn.Us(2026, 5, 15, 23, 59), rth);   // doba 15.05 UTC kończy się już w dniu handlowym 16.05
        var asm = new TickCandleBuilder(iv, mode, Nq);
        var last = VtHistory.GetDay(prov, Nq, mode, iv, key0, null, prov.Load);
        asm.Prepend(last);
        for (var k = key0 - 1; k >= key0 - 7; k--) asm.Prepend(VtHistory.GetDay(prov, Nq, mode, iv, k, null, prov.Load));
        Assert.True(one.Count > 50);
        Assert.Equal(one.Count, asm.Count);
        for (var i = 0; i < one.Count; i++)
        {
            Assert.True(one.Items[i].Equals(asm.Items[i]), $"świeca {i}");
            Assert.Equal(one.OpenUs[i], asm.OpenUs[i]); Assert.Equal(one.CloseUs[i], asm.CloseUs[i]);
        }
    }

    [Fact]
    public void Cache_Hit_Miss_And_Disk_Roundtrip_With_Stamp()
    {
        var mem = Week(); var prov = new StampedTicks(mem); var iv = ChartInterval.Parse("40V");
        var dir = Path.Combine(Path.GetTempPath(), "vdr-vt-" + Guid.NewGuid().ToString("N"));
        try
        {
            var key = VtDay.KeyOf(Syn.Us(2026, 5, 13, 12, 0), false);
            var c1 = new TickCandleDayCache(dir);
            var a = VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, key, c1, prov.Load);
            Assert.Equal(1, c1.Misses); Assert.Equal(0, c1.MemoryHits);
            var b = VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, key, c1, prov.Load);
            Assert.Same(a, b); Assert.Equal(1, c1.MemoryHits); Assert.Equal(1, c1.Misses);
            // inny interwał i inny tryb = inny wpis
            VtHistory.GetDay(prov, Nq, SessionMode.Eth, ChartInterval.Parse("41V"), key, c1, prov.Load);
            VtHistory.GetDay(prov, Nq, SessionMode.Rth, iv, key, c1, prov.Load);
            Assert.Equal(3, c1.Misses);
            // nowy proces: dysk
            var loadsBefore = mem.Loads;
            var c2 = new TickCandleDayCache(dir);
            var d = VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, key, c2, day => throw new InvalidOperationException("nie powinno czytać ticków"));
            Assert.Equal(1, c2.DiskHits); Assert.Equal(0, c2.Misses); Assert.Equal(loadsBefore, mem.Loads);
            Assert.Equal(a.Count, d.Count);
            for (var i = 0; i < a.Count; i++) { Assert.True(a.Items[i].Equals(d.Items[i])); Assert.Equal(a.OpenUs[i], d.OpenUs[i]); Assert.Equal(a.CloseUs[i], d.CloseUs[i]); }
            // zmiana pliku źródłowego (inny odcisk) unieważnia wpis na dysku
            var c3 = new TickCandleDayCache(dir);
            VtHistory.GetDay(new StampedTicks(mem, 7), Nq, SessionMode.Eth, iv, key, c3, prov.Load);
            Assert.Equal(0, c3.DiskHits); Assert.Equal(1, c3.Misses);
            // uszkodzony plik = brak trafienia, bez wyjątku
            var file = Directory.GetFiles(dir, "*.vtc", SearchOption.AllDirectories).First();
            File.WriteAllBytes(file, [1, 2, 3]);
            var c4 = new TickCandleDayCache(dir);
            VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, VtDay.KeyOf(Syn.Us(2026, 5, 13, 12, 0), false), c4, prov.Load);
            Assert.Equal(0, c4.DiskHits);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Memory_Cache_Evicts_Least_Recently_Used_By_Candle_Count()
    {
        var prov = Week(); var iv = ChartInterval.Parse("40V");
        var cache = new TickCandleDayCache(null, maxCandles: 1);   // limit niższy niż jeden dzień: zostaje tylko ostatni wpis
        var k = VtDay.KeyOf(Syn.Us(2026, 5, 12, 12, 0), false);
        VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, k, cache, prov.Load);
        VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, k + 1, cache, prov.Load);
        Assert.Equal(1, cache.Entries);
        VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, k, cache, prov.Load);
        Assert.Equal(3, cache.Misses);
    }

    [Fact]
    public void Disk_Cache_Is_Trimmed_To_The_Limit_Oldest_First()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-vt-trim-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "MNQ", "Eth_40V"));
            for (var i = 0; i < 10; i++)
            {
                var f = Path.Combine(dir, "MNQ", "Eth_40V", $"2026-05-{10 + i}.vtc");
                File.WriteAllBytes(f, new byte[1000]);
                File.SetLastWriteTimeUtc(f, new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(i));
            }
            var c = new TickCandleDayCache(dir) { MaxDiskBytes = 5000 };
            Assert.Equal(6, c.TrimDisk());                       // do ~80% limitu = 4000 B
            var left = Directory.GetFiles(dir, "*.vtc", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).Order().ToArray();
            Assert.Equal(new[] { "2026-05-16.vtc", "2026-05-17.vtc", "2026-05-18.vtc", "2026-05-19.vtc" }, left);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Current_Day_Of_The_Archive_Is_Not_Cached()
    {
        var prov = Week(); var iv = ChartInterval.Parse("40V");
        var cache = new TickCandleDayCache();
        var lastDay = VtDay.KeyOf(Syn.Us(2026, 5, 15, 21, 0), false);   // piątek: plik 15.05 jest ostatni w archiwum (rosnący)
        VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, lastDay + 1, cache, prov.Load);
        Assert.Equal(0, cache.Entries);
    }

    private static (ReplayEngine e, MemoryTicks prov) Engine(string iv, long seek, TickCandleDayCache? cache = null, SessionMode mode = SessionMode.Eth)
    {
        var prov = Week();
        var m1 = Syn.M1(prov.Days.Select(prov.Load).ToArray());
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.Parse(iv), mode, cache);
        Syn.Sync(prov, () => e.Seek(seek));
        return (e, prov);
    }

    [Fact]
    public void Older_Days_Are_Loaded_On_Demand_Down_To_The_Archive_Start_Without_Moving_Later_Candles()
    {
        var (e, _) = Engine("40V", Syn.Us(2026, 5, 15, 15, 0));
        var tc = e.TickCandles!;
        Assert.True(e.Count > 0);
        var n0 = e.Count; var lastBefore = e.Items[e.Count - 1];
        var tail = e.Items.Take(n0).ToArray(); var pre0 = e.VtPrepended;
        var added = e.LoadOlderSync();
        Assert.True(added >= 0);
        Assert.Equal(n0 + added, e.Count);
        Assert.Equal(added, e.VtPrepended - pre0);
        Assert.True(e.Items[e.Count - 1].Equals(lastBefore));
        for (var i = 0; i < n0; i++) Assert.True(tail[i].Equals(e.Items[i + added]));   // świece przesunięte o liczbę dołożonych
        TickCandleEngineTests.LoadAllOlder(e);
        Assert.Equal(-1, e.LoadOlderSync());
        Assert.False(e.BeginOlder().HasValue);
        // po dojściu do początku archiwum = ciągłe budowanie wszystkiego do kursora
        var cont = Continuous(Week(), "40V", SessionMode.Eth);
        var upTo = Syn.Us(2026, 5, 15, 15, 0);
        var n = 0; while (n < cont.Count && cont.OpenUs[n] <= upTo) n++;
        Assert.Equal(n, e.Count);
        for (var i = 0; i < e.Count - 1; i++) Assert.True(cont.Items[i].Equals(e.Items[i]), $"świeca {i}");
        Assert.NotNull(tc);
    }

    [Fact]
    public void Stale_Older_Request_Is_Rejected_After_Rewind_Of_All_Days_Or_New_Interval()
    {
        var (e, prov) = Engine("40V", Syn.Us(2026, 5, 14, 15, 0));
        var req = e.BeginOlder()!.Value;
        var day = e.BuildOlder(req);
        e.Rebuild(ChartInterval.Parse("41V"), SessionMode.Eth);   // nowy budowniczy
        Assert.Equal(-1, e.ApplyOlder(req, day));
        var req2 = e.BeginOlder()!.Value;
        Assert.True(e.ApplyOlder(req2, e.BuildOlder(req2)) >= 0);
        Assert.Equal(-1, e.ApplyOlder(req2, e.BuildOlder(req2)));   // ten sam dzień drugi raz: wygasło
        Assert.NotNull(prov);
    }

    [Theory]
    [InlineData("40V", SessionMode.Eth)] [InlineData("25T", SessionMode.Eth)] [InlineData("25T", SessionMode.Rth)]
    public void Rewind_Equals_Building_From_Scratch_To_The_Same_Moment(string iv, SessionMode mode)
    {
        var (live, prov) = Engine(iv, Syn.Us(2026, 5, 15, 3, 0), null, mode);
        // dalej, potem cofnięcie w obrębie tego samego dnia, na poprzedni dzień, na dzień sprzed pierwszego wczytanego
        Syn.Sync(prov, () => live.Seek(Syn.Us(2026, 5, 15, 19, 0)));
        foreach (var back in new[] { Syn.Us(2026, 5, 15, 14, 33), Syn.Us(2026, 5, 14, 15, 1), Syn.Us(2026, 5, 12, 16, 59), Syn.Us(2026, 5, 12, 2, 0) })
        {
            Syn.Sync(prov, () => live.Rewind(back));
            var (fresh, _) = Engine(iv, back, null, mode);
            TickCandleEngineTests.LoadAllOlder(live); TickCandleEngineTests.LoadAllOlder(fresh);
            Assert.True(fresh.Count == live.Count, $"{back}: {fresh.Count} != {live.Count}");
            for (var i = 0; i < fresh.Count; i++)
            {
                Assert.True(fresh.Items[i].Equals(live.Items[i]), $"{back}: świeca {i}");
                Assert.Equal(fresh.TickCandles!.OpenUs[i], live.TickCandles!.OpenUs[i]); Assert.Equal(fresh.TickCandles.CloseUs[i], live.TickCandles.CloseUs[i]);
            }
            Assert.Equal(fresh.TickCandles!.Remaining, live.TickCandles!.Remaining);
        }
    }

    [Fact]
    public void Shared_Cache_Spares_Rebuilding_History_After_Rewind_And_Interval_Switch()
    {
        var cache = new TickCandleDayCache();
        var (e, prov) = Engine("40V", Syn.Us(2026, 5, 15, 15, 0), cache);
        var misses = cache.Misses;
        Assert.True(misses > 0);
        Syn.Sync(prov, () => e.Rewind(Syn.Us(2026, 5, 15, 10, 0)));     // cofnięcie w obrębie dnia: historia zostaje w buforze
        Assert.Equal(misses, cache.Misses);
        e.Rebuild(ChartInterval.M5, SessionMode.Eth);
        e.Rebuild(ChartInterval.Parse("40V"), SessionMode.Eth);          // powrót do interwału: dni z pamięci
        Assert.Equal(misses, cache.Misses);
        Assert.True(cache.MemoryHits >= 1);
    }
}
