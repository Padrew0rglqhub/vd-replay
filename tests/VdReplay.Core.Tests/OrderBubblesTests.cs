using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

/// <summary>Order bubbles: agregacja zleceń (strona, odstęp), próg, otwarta grupa, absorpcja, brak przyszłości, wznawialny skan = jednorazowy.</summary>
public class OrderBubblesTests
{
    private const double Tick = 0.25;
    private const long Ms = 1000, Sec = 1_000_000;
    private const byte B = TickDay.AggrBuy, S = TickDay.AggrSell;

    private static TickDay Day(params (long T, double P, long V, byte A)[] x)
    {
        var o = x.OrderBy(z => z.T).ToArray();
        return new TickDay(o.Select(z => z.T).ToArray(), o.Select(z => z.P).ToArray(), o.Select(z => z.V).ToArray(), o.Select(z => z.A).ToArray(), o.Length);
    }

    private static OrderBubbleSettings Cfg(int min = 30, int agg = 5, bool absorb = true, int ticks = 4, int secs = 10) =>
        new() { Enabled = true, MinSize = min, AggregationMs = agg, DetectAbsorption = absorb, AbsorbTicks = ticks, AbsorbSeconds = secs };

    private static List<OrderBubble> Run(TickDay td, long toUs, long nowUs, OrderBubbleSettings s) => OrderBubbles.Detect(td, 0, toUs, nowUs, s, Tick);

    [Fact]
    public void Same_side_within_gap_forms_one_order_with_vwap()
    {
        var td = Day((1 * Sec, 100, 20, B), (1 * Sec + 5 * Ms, 101, 20, B), (1 * Sec + 10 * Ms, 102, 20, B), (5 * Sec, 100, 1, S));
        var r = Run(td, 10 * Sec, 10 * Sec, Cfg());
        var b = Assert.Single(r);
        Assert.Equal(60, b.Size); Assert.True(b.Buy); Assert.Equal(1 * Sec, b.StartUs); Assert.Equal(1 * Sec + 10 * Ms, b.LastUs);
        Assert.Equal(101.0, b.AvgPrice, 9);
    }

    [Fact]
    public void Gap_beyond_limit_or_other_side_splits_and_min_size_filters()
    {
        // 6 ms odstępu > 5 ms: dwa zlecenia po 20 (poniżej progu 30)
        var td = Day((1 * Sec, 100, 20, B), (1 * Sec + 6 * Ms, 100, 20, B));
        Assert.Empty(Run(td, 10 * Sec, 10 * Sec, Cfg()));
        Assert.Single(Run(td, 10 * Sec, 10 * Sec, Cfg(agg: 6)), x => x.Size == 40);
        // przeciwna strona przerywa grupę
        var td2 = Day((1 * Sec, 100, 20, B), (1 * Sec + Ms, 100, 20, S), (1 * Sec + 2 * Ms, 100, 20, B));
        Assert.Empty(Run(td2, 10 * Sec, 10 * Sec, Cfg()));
        // dokładnie próg wchodzi
        Assert.Single(Run(Day((1 * Sec, 100, 30, B)), 10 * Sec, 10 * Sec, Cfg()));
    }

    [Fact]
    public void Zero_aggregation_joins_only_identical_timestamps()
    {
        var td = Day((1 * Sec, 100, 20, B), (1 * Sec, 100, 20, B), (1 * Sec + 1, 100, 20, B));
        var r = Run(td, 10 * Sec, 10 * Sec, Cfg(agg: 0));
        Assert.DoesNotContain(r, x => x.Size > 40);
        Assert.Equal(40, Assert.Single(r).Size);
    }

    [Fact]
    public void Open_group_is_shown_when_big_enough_and_marked_open()
    {
        var td = Day((10 * Sec, 100, 20, B), (10 * Sec + 2 * Ms, 100, 20, B));
        var r = Run(td, 10 * Sec + 3 * Ms, 10 * Sec + 2 * Ms, Cfg());
        var b = Assert.Single(r);
        Assert.True(b.IsOpen); Assert.Equal(BubbleState.Watching, b.State);
        // za mała grupa nie jest pokazywana
        Assert.Empty(Run(td, 10 * Sec + 3 * Ms, 10 * Sec + 2 * Ms, Cfg(min: 50)));
    }

    [Fact]
    public void Follow_through_is_decided_at_once_and_uses_tolerance()
    {
        var td = Day((1 * Sec, 100, 40, B), (3 * Sec, 100.75, 1, B), (4 * Sec, 101.0, 1, B));
        // +4 ticków (1.00) osiągnięte o 4 s: przed tym Watching
        var before = Run(td, 3 * Sec + 1, 3 * Sec, Cfg());
        Assert.Equal(BubbleState.Watching, Assert.Single(before).State);
        var at = Run(td, 4 * Sec + 1, 4 * Sec, Cfg());
        Assert.Equal(BubbleState.FollowedThrough, Assert.Single(at).State);
    }

    [Fact]
    public void Sell_follow_through_goes_down()
    {
        var td = Day((1 * Sec, 100, 40, S), (2 * Sec, 99.0, 1, S));
        Assert.Equal(BubbleState.FollowedThrough, Assert.Single(Run(td, 3 * Sec, 3 * Sec, Cfg())).State);
        var up = Day((1 * Sec, 100, 40, S), (2 * Sec, 101.0, 1, B));
        Assert.Equal(BubbleState.Watching, Assert.Single(Run(up, 3 * Sec, 3 * Sec, Cfg())).State);
    }

    [Fact]
    public void Absorbed_only_when_replay_time_passes_the_window()
    {
        // okno do 11 s: w replayu na 9 s jeszcze Watching, na 12 s już Absorbed (tick z 20 s jeszcze go nie dotyczy)
        var td2 = Day((1 * Sec, 100, 40, B), (5 * Sec, 100.25, 1, B));
        Assert.Equal(BubbleState.Watching, Assert.Single(Run(td2, 9 * Sec + 1, 9 * Sec, Cfg())).State);
        Assert.Equal(BubbleState.Absorbed, Assert.Single(Run(td2, 12 * Sec + 1, 12 * Sec, Cfg())).State);
        // tick spoza okna (20 s) nie zalicza follow-through, a okno jest rozstrzygnięte
        var big = Day((1 * Sec, 100, 40, B), (20 * Sec, 105, 1, B));
        Assert.Equal(BubbleState.Absorbed, Assert.Single(Run(big, 30 * Sec, 30 * Sec, Cfg())).State);
    }

    [Fact]
    public void Absorption_off_keeps_watching()
    {
        var td = Day((1 * Sec, 100, 40, B), (20 * Sec, 100, 1, S));
        Assert.Equal(BubbleState.Watching, Assert.Single(Run(td, 30 * Sec, 30 * Sec, Cfg(absorb: false))).State);
    }

    [Fact]
    public void Idle_open_group_past_gap_gets_its_window_without_next_trade()
    {
        var td = Day((1 * Sec, 100, 40, B));
        var r = Assert.Single(Run(td, 20 * Sec, 20 * Sec - 1, Cfg()));
        Assert.False(r.IsOpen); Assert.Equal(BubbleState.Absorbed, r.State);
    }

    [Fact]
    public void Ticks_from_the_future_are_never_seen()
    {
        var td = Day((1 * Sec, 100, 40, B), (3 * Sec, 110, 1, B), (6 * Sec, 100, 50, B));
        var r = Run(td, 3 * Sec, 3 * Sec - 1, Cfg());
        var b = Assert.Single(r);
        Assert.Equal(BubbleState.Watching, b.State);          // +10 z 3 s jest równe T+1 µs i nie wchodzi
        Assert.Equal(1 * Sec, b.StartUs);
    }

    [Fact]
    public void Incremental_scan_equals_one_shot()
    {
        var rnd = new Random(7);
        var items = new List<(long, double, long, byte)>(); long t = 0; var p = 100.0;
        for (var i = 0; i < 4000; i++)
        {
            t += rnd.Next(0, 4) == 0 ? rnd.Next(1, 3000) * Ms : rnd.Next(0, 8) * Ms;
            p += (rnd.Next(5) - 2) * Tick * (rnd.Next(10) == 0 ? 3 : 0);
            items.Add((t, p, rnd.Next(1, 25), rnd.Next(2) == 0 ? B : S));
        }
        var td = Day(items.ToArray());
        var s = Cfg();
        var sc = new OrderBubbles.Scan(td, 0);
        var end = t + 20 * Sec;
        for (var to = 5 * Sec; to < end; to += 7 * Sec + 123)
        {
            OrderBubbles.Advance(sc, to, s, Tick);
            Assert.Equal(OrderBubbles.Detect(td, 0, to, to - 1, s, Tick), sc.Snapshot(to, to - 1, s));
        }
        OrderBubbles.Advance(sc, end, s, Tick);
        Assert.Equal(OrderBubbles.Detect(td, 0, end, end - 1, s, Tick), sc.Snapshot(end, end - 1, s));
        Assert.True(sc.Scanned <= td.Count);               // każdy tick przeskanowany najwyżej raz
        var again = sc.Scanned; OrderBubbles.Advance(sc, end, s, Tick); Assert.Equal(again, sc.Scanned);
    }

    [Fact]
    public void Visual_settings_do_not_change_signature_but_detection_ones_do()
    {
        var a = Cfg(); var b = Cfg();
        b.MaxRadius = 60; b.Style = BubbleStyle.Ring; b.Opacity = 90; b.ShowMode = BubbleShow.AbsorbedOnly; b.LineCount = 0; b.CenterOnBar = false; b.NewestSeconds = 0; b.BuyColor = "#112233";
        Assert.Equal(OrderBubbles.SigOf(a, Tick), OrderBubbles.SigOf(b, Tick));
        foreach (var c in new[] { Cfg(min: 31), Cfg(agg: 6), Cfg(absorb: false), Cfg(ticks: 5), Cfg(secs: 11) })
            Assert.NotEqual(OrderBubbles.SigOf(a, Tick), OrderBubbles.SigOf(c, Tick));
    }

    [Fact]
    public void Radius_size_text_and_show_mode()
    {
        var s = Cfg();
        Assert.Equal(5, BubbleMarker.Radius(30, 1000, s), 6);
        Assert.Equal(28, BubbleMarker.Radius(1000, 1000, s), 6);
        Assert.Equal(28, BubbleMarker.Radius(5000, 1000, s), 6);
        // refMax = max(max, MinSize*4): mały zbiór nie rozdmuchuje bańki
        Assert.Equal(5 + 23 * Math.Sqrt(10.0 / 90), BubbleMarker.Radius(40, 40, s), 6);
        Assert.Equal("120", BubbleMarker.SizeText(120)); Assert.Equal("1.2k", BubbleMarker.SizeText(1234)); Assert.Equal("12k", BubbleMarker.SizeText(12_345));
        Assert.True(BubbleMarker.Visible(BubbleShow.AbsorbedOnly, BubbleState.Absorbed)); Assert.False(BubbleMarker.Visible(BubbleShow.AbsorbedOnly, BubbleState.Watching));
        Assert.False(BubbleMarker.Visible(BubbleShow.HideAbsorbed, BubbleState.Absorbed)); Assert.True(BubbleMarker.Visible(BubbleShow.HideAbsorbed, BubbleState.FollowedThrough));
    }

    [Fact]
    public void Settings_survive_json_roundtrip_in_va_settings()
    {
        var va = new VaSettings(); va.Bubbles.Enabled = true; va.Bubbles.MinSize = 77; va.Bubbles.Style = BubbleStyle.Ring; va.Bubbles.SellColor = "#010203";
        var c = va.Clone(); c.Normalize();
        Assert.True(c.Bubbles.Enabled); Assert.Equal(77, c.Bubbles.MinSize); Assert.Equal(BubbleStyle.Ring, c.Bubbles.Style); Assert.True(c.Any);
        Assert.False(new VaSettings().Any);
    }
}
