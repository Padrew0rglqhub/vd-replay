using VdReplay.Core.Calendar;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>e6d: sklejanie Time &amp; Sales, Account overview, Account performance, kalendarz makro bez przecieku przyszłości.</summary>
public class TimeSalesTests
{
    private const byte B = TickDay.AggrBuy, S = TickDay.AggrSell;

    private static TickDay Day(params (long Us, double P, long V, byte A)[] t) =>
        new(t.Select(x => x.Us).ToArray(), t.Select(x => x.P).ToArray(), t.Select(x => x.V).ToArray(), t.Select(x => x.A).ToArray(), t.Length);

    // 0 i 500 us: ta sama cena i agresor w 1 ms → 1 wiersz; 1200 us: >1 ms od PIERWSZEJ → nowy; zmiana ceny / agresora → nowy
    private static readonly TickDay D = Day((1000, 10, 1, B), (1500, 10, 2, B), (2200, 10, 3, B), (2300, 10.25, 1, B), (2400, 10.25, 5, S), (2500, 10.25, 1, 0), (2600, 10.25, 1, 0));

    [Fact]
    public void Aggregates_By_Time_From_First_Price_And_Aggressor()
    {
        var r = TimeSales.AggregateRange(D, 0, D.Count, new TimeSalesOptions());
        Assert.Equal([3L, 3, 1, 5, 1, 1], r.Select(x => x.Size));
        Assert.Equal(1000, r[0].TimeUs);      // czas pierwszej transakcji
        Assert.Equal(2, r[0].Ticks);
    }

    [Fact]
    public void Ticks_Without_Aggressor_Never_Join() =>
        Assert.Equal(2, TimeSales.AggregateRange(D, 5, 7, new TimeSalesOptions { DelayMs = 100 }).Count);

    [Fact]
    public void Aggregation_Off_Gives_Raw_Ticks() =>
        Assert.Equal(D.Count, TimeSales.AggregateRange(D, 0, D.Count, new TimeSalesOptions { Aggregate = false }).Count);

    [Fact]
    public void Price_Criterion_Off_Joins_Different_Prices() =>
        Assert.Equal([7L, 5, 1, 1], TimeSales.AggregateRange(D, 0, D.Count, new TimeSalesOptions { DelayMs = 5, ByPrice = false }).Select(x => x.Size));

    [Fact]
    public void Latest_Is_Newest_First_And_Stops_At_Cursor()
    {
        var r = TimeSales.Latest([D], 2300, new TimeSalesOptions());
        Assert.Equal([2300L, 2200, 1000], r.Select(x => x.TimeUs));
    }

    [Fact]
    public void Size_Filter_Applies_After_Aggregation_And_Limit_Holds()
    {
        var r = TimeSales.Latest([D], 10_000, new TimeSalesOptions { MinSize = 3, RowsLimit = 2 });
        Assert.Equal([5L, 3], r.Select(x => x.Size));      // wiersz 1+2 = 3 przeszedłby, ale limit 2
        Assert.Equal(2400, r[0].TimeUs);
    }

    [Fact]
    public void Latest_Reaches_Previous_Day_When_Today_Is_Short()
    {
        var today = Day((90_000, 11, 4, S));
        var r = TimeSales.Latest([today, D], 100_000, new TimeSalesOptions { RowsLimit = 3 });
        Assert.Equal([90_000L, 2600, 2500], r.Select(x => x.TimeUs));
    }

    [Fact]
    public void Window_Widens_On_Long_Day_With_Filter()
    {
        var n = 50_000;
        var ticks = Enumerable.Range(0, n).Select(i => ((long)i * 10_000, 100.0 + i % 3, i == 10 ? 99L : 1L, B)).ToArray();
        var r = TimeSales.Latest([Day(ticks)], long.MaxValue, new TimeSalesOptions { MinSize = 50 });
        Assert.Single(r);
        Assert.Equal(100_000, r[0].TimeUs);
    }
}

public class AccountAndPerformanceTests
{
    private const long U = 1_000_000L;

    [Fact]
    public void Account_Summary_From_Sim()
    {
        var b = new SimBroker(s => new ContractSpec(s, s, 0.25, 0.5, 1), 50_000);
        b.SetMark("MNQ", 100, 1000 * U); b.SetClock(1000 * U);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 2, sl: 90);
        b.PlaceOrder("MNQ", -1, OrderType.Limit, 1, price: 120);
        b.OnTick("MNQ", 1001 * U, 105);
        var a = AccountSummary.Of(b);
        Assert.Equal((1, 1, 1), (a.Positions, a.OpenTrades, a.Orders));
        Assert.Equal(40, a.RiskUsd, 9);                 // (100-90) * 2 * 2 $
        Assert.Equal(20, a.OpenPnl, 9);                 // (105-100) * 2 * 2 $
        Assert.Equal(2, a.Commissions, 9);              // 1 $ * 2 kontrakty przy wejściu
        Assert.Equal(a.Balance + 20, a.Equity, 9);
        Assert.Equal(0, a.UnprotectedTrades);
    }

    private static ClosedTrade T(int side, double pnl, double? r, int y, int mo, int d, int h, int mi) => new()
    {
        Symbol = "MNQ", Side = side, Qty = 1, Pnl = pnl, R = r,
        EntryUs = new DateTimeOffset(y, mo, d, h, mi, 0, TimeSpan.Zero).ToUnixTimeSeconds() * U,
        ExitUs = new DateTimeOffset(y, mo, d, h, mi + 5, 0, TimeSpan.Zero).ToUnixTimeSeconds() * U,
    };

    // czwartek 20.08.2026 (PL = UTC+2): 03:00 UTC = 05 PL Asia, 07:00 UTC = 09 PL London, 13:40 UTC = 09:40 NY → New York
    private static readonly ClosedTrade[] H = [T(1, 100, 1, 2026, 8, 20, 3, 0), T(-1, -50, -0.5, 2026, 8, 20, 7, 0), T(1, 200, 2, 2026, 8, 20, 13, 40), T(-1, -25, null, 2026, 8, 20, 13, 50)];

    [Fact]
    public void Report_Best_Worst_And_Stats()
    {
        var p = PerformanceReport.Of(H, 10_000, ChartOptions.DefaultSessions());
        Assert.Equal((200.0, -50.0), (p.Best!.Value, p.Worst!.Value));
        Assert.Equal((4, 225.0), (p.Stats.Trades, p.Stats.NetPnl));
        Assert.Equal(4.0, p.Stats.ProfitFactor!.Value, 9);   // 300 / 75
        Assert.Equal(5, p.Stats.Equity.Count);
    }

    [Fact]
    public void Report_By_Side_Session_And_Hour()
    {
        var p = PerformanceReport.Of(H, 10_000, ChartOptions.DefaultSessions());
        Assert.Equal([("Long", 2, 300.0), ("Short", 2, -75.0)], p.BySide.Select(g => (g.Name, g.Trades, g.Pnl)));
        Assert.Equal([("Asia", 1), ("London", 1), ("New York", 2)], p.BySession.Select(g => (g.Name, g.Trades)));
        Assert.Equal(["05", "09", "15"], p.ByHour.Select(g => g.Name));
        Assert.Equal(1.5, p.BySession[2].WinRate + 1, 9);
        Assert.Equal(2.0, p.BySession[2].TotalR, 9);
    }

    [Fact]
    public void Empty_History_Has_No_Best() => Assert.Null(PerformanceReport.Of([], 10_000, ChartOptions.DefaultSessions()).Best);
}

public class MacroCalendarTests
{
    private static long Sec(int y, int mo, int d, int h, int mi) => new DateTimeOffset(y, mo, d, h, mi, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static MacroCalendar Cal() => new([
        new MacroEvent { Id = "cpi", UtcSec = Sec(2026, 8, 12, 12, 30), Title = "Inflation Rate YoY", Importance = 1, Actual = 3.4, Forecast = 3.4, Previous = 3.5, Unit = "%" },
        new MacroEvent { Id = "low", UtcSec = Sec(2026, 8, 12, 13, 0), Title = "Low", Importance = -1, Actual = 1 },
        new MacroEvent { Id = "nfp", UtcSec = Sec(2026, 8, 14, 12, 30), Title = "Non Farm Payrolls", Importance = 1, Actual = 256, Scale = "K" },
        new MacroEvent { Id = "late", UtcSec = Sec(2026, 8, 12, 22, 30), Title = "Late PL", Importance = 0 },   // 00:30 PL 13.08
    ]);

    [Fact]
    public void Actual_Hidden_Until_Release()
    {
        var e = Cal().Events.Single(x => x.Id == "cpi");
        Assert.Null(e.ActualAt(e.UtcSec - 1));
        Assert.Equal(3.4, e.ActualAt(e.UtcSec));
        Assert.Equal("—", e.Format(e.ActualAt(e.UtcSec - 1)));
        Assert.Equal("3.4%", e.Format(e.ActualAt(e.UtcSec + 60)));
    }

    [Fact]
    public void Formats_Unit_And_Scale()
    {
        Assert.Equal("256K", MacroEvent.FormatValue(256, null, "K"));
        Assert.Equal("$6.741T", MacroEvent.FormatValue(6.741, "$", "T"));
        Assert.Equal("-0.391M", MacroEvent.FormatValue(-0.391, null, "M"));
        Assert.Equal("65Bcf", MacroEvent.FormatValue(65, "cf", "B"));
    }

    [Fact]
    public void Day_In_Polish_Time_And_Importance_Filter()
    {
        var c = Cal();
        Assert.Equal(["cpi"], c.DayPl(new DateOnly(2026, 8, 12), 0).Select(e => e.Id));
        Assert.Equal(["cpi", "low"], c.DayPl(new DateOnly(2026, 8, 12), -1).Select(e => e.Id));
        Assert.Equal(["late"], c.DayPl(new DateOnly(2026, 8, 13), 0).Select(e => e.Id));
    }

    [Fact]
    public void Next_Is_First_Unreleased()
    {
        var c = Cal();
        Assert.Equal("cpi", c.Next(Sec(2026, 8, 12, 12, 29), 1)!.Id);
        Assert.Equal("nfp", c.Next(Sec(2026, 8, 12, 12, 30), 1)!.Id);     // w chwili publikacji już nie „nadchodzące”
        Assert.Equal(new DateOnly(2026, 8, 14), c.NeighbourDay(new DateOnly(2026, 8, 12), 1, 1));
        Assert.Equal(new DateOnly(2026, 8, 12), c.NeighbourDay(new DateOnly(2026, 8, 14), -1, 1));
    }

    [Fact]
    public void Missing_Or_Bad_File_Gives_Null()
    {
        Assert.Null(MacroCalendar.Load(Path.Combine(Path.GetTempPath(), "nie-ma-" + Guid.NewGuid().ToString("N") + ".json")));
        var bad = Path.Combine(Path.GetTempPath(), "vdr-cal-bad-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(bad, "{\"format\":\"other\"}");
        try { Assert.Null(MacroCalendar.Load(bad)); } finally { File.Delete(bad); }
    }

    [Fact]
    public void Loads_File_Format()
    {
        var p = Path.Combine(Path.GetTempPath(), "vdr-cal-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(p, """{"format":"vd-replay-calendar/1","country":"US","events":[{"id":"1","utc":"2026-08-12T12:30:00Z","title":"CPI","period":"Jul","importance":1,"actual":3.4,"forecast":null,"previous":3.5,"unit":"%","scale":null,"currency":"USD","category":"prce","source":"BLS"}]}""");
        try
        {
            var c = MacroCalendar.Load(p)!;
            var e = Assert.Single(c.Events);
            Assert.Equal((Sec(2026, 8, 12, 12, 30), "Jul", 1, (double?)null), (e.UtcSec, e.Period, e.Importance, e.Forecast));
        }
        finally { File.Delete(p); }
    }
}
