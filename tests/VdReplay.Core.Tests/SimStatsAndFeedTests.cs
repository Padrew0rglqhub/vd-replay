using System.Text.Json;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>Port stats.test.ts (liczone ręcznie) + karmienie brokera z kursora replaya + zapis sim.json / trades.json.</summary>
public class SimStatsTests
{
    private const long U = 1_000_000L;

    private static ClosedTrade Row(int i, double pnl, double? r) => new()
    {
        Id = $"c{i}", TradeId = $"t{i}", Symbol = "MNQ", Side = 1, Qty = 1, Entry = 100, EntryUs = (1000 + i * 100) * U, Exit = 100, ExitUs = (1050 + i * 100) * U,
        Reason = ExitReason.Manual, Pnl = pnl, RiskUsd = r is null ? null : 100, R = r,
    };

    // start 1000 -> 1100 -> 1050 -> 950 -> 1150 -> 1125
    private static readonly ClosedTrade[] H = [Row(0, 100, 1), Row(1, -50, -0.5), Row(2, -100, -1), Row(3, 200, 2), Row(4, -25, null)];

    [Fact]
    public void Counts_WinRate_Pnl()
    {
        var s = SimStats.Of(H, 1000);
        Assert.Equal((5, 2, 3, 0.4, 125.0, 150.0), (s.Trades, s.Wins, s.Losses, s.WinRate, s.NetPnl, s.AvgWin));
        Assert.Equal(-175.0 / 3, s.AvgLoss, 9);
    }

    [Fact]
    public void Profit_Factor() => Assert.Equal(1.7142857, SimStats.Of(H, 1000).ProfitFactor!.Value, 6);

    [Fact]
    public void R_Only_Over_Trades_With_An_Sl()
    {
        var s = SimStats.Of(H, 1000);
        Assert.Equal(4, s.RTrades);
        Assert.Equal(1.5, s.TotalR, 9);
        Assert.Equal(0.375, s.AvgR!.Value, 9);
    }

    [Fact]
    public void Max_Drawdown_1100_To_950()
    {
        var s = SimStats.Of(H, 1000);
        Assert.Equal(150, s.MaxDrawdown);
        Assert.Equal(150.0 / 1100, s.MaxDrawdownPct, 9);
        Assert.Equal([1000.0, 1100, 1050, 950, 1150, 1125], s.Equity.Select(e => e.Balance));
    }

    [Fact]
    public void Per_Trade_Sharpe()
    {
        Assert.Equal(0.2387847, SimStats.Of(H, 1000).Sharpe!.Value, 6);
        Assert.Null(SimStats.Of([Row(0, 10, 1)], 1000).Sharpe);
    }

    [Fact]
    public void Annual_Sharpe_From_Cme_Trading_Days()
    {
        // pon 2025-03-10 13:30 UTC (+100), wt bez trade'u, śr 2025-03-12 23:00 UTC = po 17:00 NY -> czw (-50)
        static ClosedTrade At(int i, double pnl, DateTime exit)
        {
            var us = (exit - DateTime.UnixEpoch).Ticks / 10;
            var r = Row(i, pnl, null); r.EntryUs = us - 60 * U; r.ExitUs = us; return r;
        }
        var s2 = SimStats.Of([At(0, 100, new DateTime(2025, 3, 10, 13, 30, 0, DateTimeKind.Utc)), At(1, -50, new DateTime(2025, 3, 12, 23, 0, 0, DateTimeKind.Utc))], 1000);
        Assert.Equal(3.5236428, s2.SharpeAnnual!.Value, 5);
        Assert.Null(SimStats.Of([Row(0, 10, 1)], 1000).SharpeAnnual);
    }

    [Fact]
    public void Empty_And_Loss_Free_Sessions()
    {
        var e = SimStats.Of([], 1000);
        Assert.Equal((0, 0.0, 0.0), (e.Trades, e.WinRate, e.MaxDrawdown));
        Assert.Null(e.ProfitFactor); Assert.Null(e.AvgR);
        Assert.Equal(double.PositiveInfinity, SimStats.Of([Row(0, 10, 1)], 1000).ProfitFactor);
    }

    [Fact]
    public void Day_Pnl_Counts_Closes_Of_The_Cme_Day()
    {
        static long Us(int d, int h) => (new DateTime(2025, 3, d, h, 0, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks / 10;
        var a = Row(0, 100, null); a.ExitUs = Us(10, 14);  // pon
        var b = Row(1, -30, null); b.ExitUs = Us(10, 23);  // po 17:00 NY = wtorek
        var c = Row(2, 50, null); c.ExitUs = Us(11, 15);   // wtorek
        Assert.Equal(20, SimStats.DayPnl([a, b, c], Us(11, 16)));
        Assert.Equal(100, SimStats.DayPnl([a, b, c], Us(10, 15)));
    }
}

public class SimFeedTests
{
    private const long U = 1_000_000L;
    private static readonly long Day0 = (new DateTime(2026, 8, 12, 0, 0, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks / 10;

    private sealed class FakeTicks(Dictionary<string, TickDay> days) : ITickDayProvider
    {
        public IReadOnlyList<string> Days { get; } = days.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        public bool TryGet(string day, out TickDay ticks) => days.TryGetValue(day, out ticks!);
        public TickDay Load(string day) => days[day];
        public void Prefetch(string day) { }
    }

    private static TickDay Ticks(params (long us, double price)[] t) =>
        new(t.Select(x => x.us).ToArray(), t.Select(x => x.price).ToArray(), t.Select(_ => 1L).ToArray(), t.Select(_ => (byte)1).ToArray(), t.Length);

    private static (SimFeed Feed, SimBroker B) Make(TickDay td, M1Bar[]? m1 = null)
    {
        var b = new SimBroker(Contracts.Get);
        var src = new SimSource(new FakeTicks(new() { ["2026-08-12"] = td }), m1 ?? [], Day0);
        return (new SimFeed(b, u => u == "MNQ" ? src : null), b);
    }

    [Fact]
    public void Feeds_Every_Tick_Between_Cursors_And_Sets_Mark()
    {
        var td = Ticks((Day0 + 10 * U, 100), (Day0 + 20 * U, 99), (Day0 + 30 * U, 101), (Day0 + 40 * U, 97));
        var (f, b) = Make(td);
        f.SyncTo(Day0 + 15 * U, ["MNQ"]);
        Assert.True(b.TryGetMark("MNQ", out var p, out _)); Assert.Equal(100, p);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 1, sl: 98, tp: 103);
        f.SyncTo(Day0 + 30 * U, ["MNQ"]); // tick 30 s jest zużyty przy T = 30 s
        Assert.Equal(2, f.LastFedEvents);
        Assert.Single(b.Trades);
        f.SyncTo(Day0 + 40 * U, ["MNQ"]);
        Assert.Equal((ExitReason.Sl, 97.0, Day0 + 40 * U), (b.History[0].Reason, b.History[0].Exit, b.History[0].ExitUs));
    }

    [Fact]
    public void Without_Orders_Only_The_Mark_Moves()
    {
        var td = Ticks((Day0 + 10 * U, 100), (Day0 + 20 * U, 99), (Day0 + 30 * U, 101));
        var (f, b) = Make(td);
        f.SyncTo(Day0 + 5 * U, ["MNQ"]);
        f.SyncTo(Day0 + 35 * U, ["MNQ"]);
        Assert.Equal(0, f.LastFedEvents);
        Assert.True(b.TryGetMark("MNQ", out var p, out _)); Assert.Equal(101, p);
    }

    [Fact]
    public void Rewinding_The_Cursor_Erases_Later_Trades_And_Restores_The_Price()
    {
        var td = Ticks((Day0 + 10 * U, 100), (Day0 + 20 * U, 104), (Day0 + 30 * U, 99));
        var (f, b) = Make(td);
        f.SyncTo(Day0 + 10 * U, ["MNQ"]);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 1, tp: 103);
        f.SyncTo(Day0 + 25 * U, ["MNQ"]);
        Assert.Single(b.History);
        f.SyncTo(Day0 + 15 * U, ["MNQ"]); // cofnięcie replaya
        Assert.Empty(b.History);
        Assert.Single(b.Trades);
        Assert.True(b.TryGetMark("MNQ", out var p, out _)); Assert.Equal(100, p);
        f.SyncTo(Day0 + 10 * U - 1, ["MNQ"]); // przed wejściem
        Assert.Empty(b.Trades);
        Assert.Empty(b.Fills);
    }

    [Fact]
    public void Without_Ticks_Falls_Back_To_Closed_M1_Bars()
    {
        var m1 = new[]
        {
            new M1Bar { Time = Day0 / U - 120, Open = 100, High = 100, Low = 100, Close = 100 },
            new M1Bar { Time = Day0 / U - 60, Open = 100, High = 101, Low = 96, Close = 99 },
        };
        var b = new SimBroker(Contracts.Get);
        var f = new SimFeed(b, _ => new SimSource(null, m1, long.MaxValue));
        f.SyncTo(Day0 - 60 * U, ["MNQ"]);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 1, sl: 97, tp: 101);
        f.SyncTo(Day0 - 1, ["MNQ"]); // świeca jeszcze otwarta
        Assert.Single(b.Trades);
        f.SyncTo(Day0, ["MNQ"]);     // zamknięta: SL i TP w jednej świecy = SL
        Assert.Equal((ExitReason.Sl, 97.0), (b.History[0].Reason, b.History[0].Exit));
    }

    [Fact]
    public void Two_Underlyings_Are_Merged_In_Time_Order()
    {
        var nq = Ticks((Day0 + 10 * U, 100), (Day0 + 30 * U, 103));
        var es = Ticks((Day0 + 10 * U, 50), (Day0 + 20 * U, 53));
        var b = new SimBroker(Contracts.Get);
        var srcNq = new SimSource(new FakeTicks(new() { ["2026-08-12"] = nq }), [], Day0);
        var srcEs = new SimSource(new FakeTicks(new() { ["2026-08-12"] = es }), [], Day0);
        var f = new SimFeed(b, u => u == "MNQ" ? srcNq : u == "ES" ? srcEs : null);
        f.SyncTo(Day0 + 10 * U, ["MNQ", "ES"]);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 1, tp: 102);
        b.PlaceOrder("MES", 1, OrderType.Market, 1, tp: 52);
        f.SyncTo(Day0 + 40 * U, ["MNQ", "ES"]);
        Assert.Equal(["MES", "MNQ"], b.History.Select(h => h.Symbol));
        f.SyncTo(Day0 + 25 * U, ["MNQ", "ES"]); // cofnięcie między wyjściami: zostaje tylko MES
        Assert.Equal(["MES"], b.History.Select(h => h.Symbol));
    }
}

public class SimStoreTests
{
    [Fact]
    public void Save_Writes_State_And_Readable_Trades_Export()
    {
        using var tmp = new TempDir();
        var acc = new SimAccount { StartBalance = 25_000, Commission = 0.62 };
        var b = new SimBroker(acc.Spec, acc.StartBalance);
        var t0 = (new DateTime(2026, 8, 12, 13, 30, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks / 10;
        b.SetMark("MNQ", 20000, t0);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 2, sl: 19990, tp: 20020);
        b.OnTick("MNQ", t0 + 90_000_000, 20020);
        SimStore.Save(tmp.Path, acc, b, "id1", "NQ test");

        var l = SimStore.Load(tmp.Path)!;
        Assert.Equal(0.62, l.Account.Commission);
        var c = new SimBroker(l.Account.Spec);
        c.Load(l.Broker);
        Assert.Equal(b.Balance, c.Balance, 9);
        Assert.Single(c.History);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, SimStore.TradesFile)));
        var root = doc.RootElement;
        Assert.Equal(SimStore.TradesFormat, root.GetProperty("format").GetString());
        var tr = root.GetProperty("trades")[0];
        Assert.Equal("long", tr.GetProperty("side").GetString());
        Assert.Equal("tp", tr.GetProperty("reason").GetString());
        Assert.Equal("2026-08-12T13:30:00.000Z", tr.GetProperty("entryUtc").GetString());
        Assert.Equal("2026-08-12T15:31:30.000+02:00", tr.GetProperty("exitPl").GetString());
        Assert.Equal(80 - 4 * 0.62, tr.GetProperty("pnl").GetDouble(), 6);
        Assert.Equal(1, root.GetProperty("summary").GetProperty("trades").GetInt32());
    }

    [Fact]
    public void Missing_Or_Broken_File_Loads_As_Null()
    {
        using var tmp = new TempDir();
        Assert.Null(SimStore.Load(tmp.Path));
        File.WriteAllText(Path.Combine(tmp.Path, SimStore.SimFile), "{ broken");
        Assert.Null(SimStore.Load(tmp.Path));
    }
}

public class PriceVolumesTests
{
    private sealed class DayFiles(Dictionary<string, TickDay> days) : ITickDayProvider
    {
        public HashSet<string> Hidden { get; } = [];
        public List<string> Prefetched { get; } = [];
        public IReadOnlyList<string> Days { get; } = days.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        public bool TryGet(string day, out TickDay ticks) { ticks = null!; return !Hidden.Contains(day) && days.TryGetValue(day, out ticks!); }
        public TickDay Load(string day) => days[day];
        public void Prefetch(string day) => Prefetched.Add(day);
    }

    private static long Us(int d, int h, int m = 0) => (new DateTime(2026, 8, d, h, m, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks / 10;
    private static TickDay T(params (long us, double p, long v, byte a)[] t) =>
        new(t.Select(x => x.us).ToArray(), t.Select(x => x.p).ToArray(), t.Select(x => x.v).ToArray(), t.Select(x => x.a).ToArray(), t.Length);

    [Fact]
    public void Session_Volume_By_Aggressor_From_17_Ny_Incremental_And_Reset_On_Rewind()
    {
        Assert.Equal(Us(11, 21), PriceVolumes.SessionStartUs(Us(12, 13)));   // 17:00 EDT = 21:00 UTC poprzedniego dnia
        var src = new DayFiles(new()
        {
            ["2026-08-11"] = T((Us(11, 20, 59), 100, 5, TickDay.AggrBuy), (Us(11, 22), 100, 2, TickDay.AggrBuy), (Us(11, 23), 100.25, 3, TickDay.AggrSell)),
            ["2026-08-12"] = T((Us(12, 13), 100, 4, TickDay.AggrSell), (Us(12, 14), 100.5, 1, TickDay.AggrBuy)),
        });
        var pv = new PriceVolumes();
        pv.Sync(src, 0.25, Us(12, 13, 30));
        Assert.Equal((4L, 2L), pv.ByTick[pv.Key(100)]);           // tick z 20:59 (poprzednia sesja) pominięty
        Assert.Equal((3L, 0L), pv.ByTick[pv.Key(100.25)]);
        Assert.False(pv.ByTick.ContainsKey(pv.Key(100.5)));
        Assert.Equal(100, pv.Last!.Value.Price);
        pv.Sync(src, 0.25, Us(12, 14));
        Assert.Equal((0L, 1L), pv.ByTick[pv.Key(100.5)]);
        pv.Sync(src, 0.25, Us(12, 12));                           // cofnięcie: od nowa
        Assert.Equal((0L, 2L), pv.ByTick[pv.Key(100)]);
        Assert.Equal(3, pv.MaxLevel);
        src.Hidden.Add("2026-08-11");
        var pv2 = new PriceVolumes();
        pv2.Sync(src, 0.25, Us(12, 14));
        Assert.False(pv2.Complete);                               // dzień spoza pamięci pominięty (bez dociągania)
        Assert.Empty(src.Prefetched);
        Assert.Equal((4L, 0L), pv2.ByTick[pv2.Key(100)]);
    }
}
