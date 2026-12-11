using VdReplay.Core.Charting;
using VdReplay.Core.Trading;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.Core.Tests;

/// <summary>Tryb prop (e7c): trzy rodzaje drawdownu, dzień 17:00 NY z DST, dzienny limit, limity kontraktów, godziny, cofanie, zaliczenie, zapis.</summary>
public class PropTests
{
    private const string U = "NQ";   // underlying; NQ = $20 / pkt, MNQ = $2 / pkt

    /// <summary>Czas ścienny Nowego Jorku → µs epoch UTC.</summary>
    private static long Ny(int y, int mo, int d, int h, int mi = 0, int s = 0) =>
        MarketTime.FromZone(new DateTime(y, mo, d, h, mi, s), MarketTime.NewYork) * 1_000_000L;

    private static long Utc(int y, int mo, int d, int h, int mi = 0) =>
        (long)(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).TotalSeconds * 1_000_000L;

    private static SimBroker Broker(PropRules rules, long t0, double price = 20_000)
    {
        var b = new SimBroker(Contracts.Get, 50_000);
        b.StartProp(rules);
        b.SetMark(U, price, t0);
        b.OnTick(U, t0, price);
        return b;
    }

    // ---- drawdown ----

    [Fact]
    public void Static_Floor_Is_Start_Minus_MaxLoss_And_Breach_Fails_The_Challenge()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { MaxLoss = 2000 }, t);
        Assert.Equal(48_000, b.PropFloor);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, t + 1_000_000, 20_100);           // +2000, statyczna podłoga stoi
        Assert.Equal(48_000, b.PropFloor);
        b.OnTick(U, t + 2_000_000, 19_901);           // -1980
        Assert.False(b.Prop!.Failed);
        b.OnTick(U, t + 3_000_000, 19_900);           // -2000 = podłoga
        Assert.True(b.Prop.Failed);
        Assert.Empty(b.Trades);
        Assert.Equal(ExitReason.Prop, b.History[^1].Reason);
        Assert.Equal(PropPhase.Failed, PropStatus.Of(b)!.Phase);
        var ex = Assert.Throws<BrokerException>(() => b.PlaceOrder("NQ", 1, OrderType.Market, 1));
        Assert.Contains("failed", ex.Message);
    }

    [Fact]
    public void Intraday_Trailing_Follows_Equity_And_Giving_Back_Open_Profit_Fails()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { MaxLoss = 2000, Drawdown = DrawdownKind.IntradayTrailing }, t);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, t + 1_000_000, 20_050);           // equity 51 000 (niezrealizowane) → podłoga 49 000
        Assert.Equal(49_000, b.PropFloor);
        b.OnTick(U, t + 2_000_000, 20_000);           // oddane 1000 — pozycja na zero, ale bufor zjedzony do 1000
        Assert.False(b.Prop!.Failed);
        Assert.Equal(1000, PropStatus.Of(b)!.ToMaxLoss);
        b.OnTick(U, t + 3_000_000, 19_950);           // equity 49 000 = podłoga, mimo że start to 50 000
        Assert.True(b.Prop.Failed);
        Assert.Equal(49_000, b.Balance);
    }

    [Fact]
    public void Trailing_Stops_At_The_Given_Balance()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { MaxLoss = 2000, Drawdown = DrawdownKind.IntradayTrailing, TrailingStopsAt = 50_100 }, t);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, t + 1_000_000, 20_050);           // peak 51 000 → 49 000
        Assert.Equal(49_000, b.PropFloor);
        b.OnTick(U, t + 2_000_000, 20_200);           // peak 54 000 → 52 000, ale zatrzymana na 50 100
        Assert.Equal(50_100, b.PropFloor);
        b.OnTick(U, t + 3_000_000, 20_400);
        Assert.Equal(50_100, b.PropFloor);
    }

    [Fact]
    public void Eod_Trailing_Uses_End_Of_Day_Balance_Only()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { MaxLoss = 2000, Drawdown = DrawdownKind.EodTrailing }, t);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, t + 1_000_000, 20_100);           // +2000 niezrealizowane: EOD nie rusza podłogi
        Assert.Equal(48_000, b.PropFloor);
        b.CloseTrade(b.Trades[0].Id);                 // saldo 52 000
        Assert.Equal(48_000, b.PropFloor);            // w trakcie dnia nadal stara
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, Ny(2026, 7, 15, 16, 59), 20_150); // otwarte +1000 na koniec dnia — nie liczy się do szczytu EOD
        b.OnTick(U, Ny(2026, 7, 15, 18, 0), 20_150);  // nowy dzień handlowy
        Assert.Equal(50_000, b.PropFloor);            // szczyt = saldo 52 000 na koniec dnia
    }

    // ---- dzień handlowy 17:00 NY ----

    [Fact]
    public void Day_Ends_At_17_New_York_Across_Dst()
    {
        // lato (EDT, UTC-4) = 21:00 UTC, zima (EST, UTC-5) = 22:00 UTC
        Assert.Equal(Utc(2026, 7, 15, 21), SimBroker.DayEndUs(SimStats.TradingDay(Ny(2026, 7, 15, 10))));
        Assert.Equal(Utc(2026, 1, 14, 22), SimBroker.DayEndUs(SimStats.TradingDay(Ny(2026, 1, 14, 10))));
        // tydzień zmiany czasu (8.03.2026): piątek jeszcze 22:00 UTC, poniedziałek już 21:00 UTC
        Assert.Equal(Utc(2026, 3, 6, 22), SimBroker.DayEndUs(SimStats.TradingDay(Ny(2026, 3, 6, 10))));
        Assert.Equal(Utc(2026, 3, 9, 21), SimBroker.DayEndUs(SimStats.TradingDay(Ny(2026, 3, 9, 10))));
        // 16:59 i 17:00 NY to dwa różne dni handlowe; niedzielny wieczór należy do poniedziałku
        Assert.Equal(SimStats.TradingDay(Ny(2026, 3, 9, 10)), SimStats.TradingDay(Ny(2026, 3, 8, 18)));
        Assert.NotEqual(SimStats.TradingDay(Ny(2026, 3, 9, 16, 59)), SimStats.TradingDay(Ny(2026, 3, 9, 17)));
    }

    [Fact]
    public void No_Overnight_Closes_At_The_Last_Price_Stamped_At_17_Ny_In_Winter_And_Summer()
    {
        foreach (var (y, m, d, utcHour) in new[] { (2026, 1, 14, 22), (2026, 7, 15, 21) })
        {
            var b = Broker(new PropRules { NoOvernight = true }, Ny(y, m, d, 15));
            b.PlaceOrder("MNQ", 1, OrderType.Market, 2);
            b.OnTick(U, Ny(y, m, d, 16, 59), 20_010);   // ostatnia cena przed końcem dnia
            b.OnTick(U, Ny(y, m, d, 18, 0), 20_500);    // otwarcie po przerwie: luka nie może trafić do wyniku
            Assert.Empty(b.Trades);
            var h = b.History[^1];
            Assert.Equal(20_010, h.Exit);
            Assert.Equal(Utc(y, m, d, utcHour), h.ExitUs);
            Assert.Equal(ExitReason.Prop, h.Reason);
            Assert.Contains(b.Prop!.Events, e => e.Kind == PropEventKind.OvernightClose);
        }
    }

    // ---- dzienny limit ----

    [Fact]
    public void Daily_Loss_Limit_Counts_The_Open_Position_Locks_Until_17_And_Unlocks_Next_Day()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { DailyLossLimit = 1000 }, t);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, t + 1_000_000, 19_980);
        b.CloseTrade(b.Trades[0].Id);                  // zamknięte -400
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);    // wejście 19 980
        b.PlaceOrder("NQ", -1, OrderType.Limit, 1, 20_100);
        b.OnTick(U, t + 2_000_000, 19_951);            // otwarte -580 → dzień -980
        Assert.Null(b.Prop!.LockUntilUs);
        Assert.Equal(20, PropStatus.Of(b)!.DailyLeft!.Value, 6);
        b.OnTick(U, t + 3_000_000, 19_950);            // otwarte -600 → dzień -1000
        Assert.Equal(Utc(2026, 7, 15, 21), b.Prop.LockUntilUs);
        Assert.Empty(b.Trades); Assert.Empty(b.Orders);
        Assert.Equal(PropPhase.Locked, PropStatus.Of(b)!.Phase);
        var ex = Assert.Throws<BrokerException>(() => b.PlaceOrder("NQ", 1, OrderType.Market, 1));
        Assert.Contains("Daily loss limit", ex.Message);
        b.OnTick(U, Ny(2026, 7, 15, 18, 0), 19_950);   // nowy dzień handlowy
        Assert.Null(b.Prop.LockUntilUs);
        Assert.Contains(b.Prop.Events, e => e.Kind == PropEventKind.Unlocked && e.Us == Utc(2026, 7, 15, 21));
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        Assert.Single(b.Trades);
    }

    // ---- limity zleceń ----

    [Fact]
    public void Orders_Over_The_Contract_Limit_Are_Rejected_At_Placement()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { MaxMicro = 3, MaxMini = 1 }, t);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 2);
        Assert.Throws<BrokerException>(() => b.PlaceOrder("MNQ", 1, OrderType.Market, 2));          // 4 > 3
        b.PlaceOrder("MNQ", 1, OrderType.Limit, 1, 19_990);                                          // 3 przy fillu
        var ex = Assert.Throws<BrokerException>(() => b.PlaceOrder("MNQ", 1, OrderType.Limit, 1, 19_980));
        Assert.Contains("Max micro contracts is 3", ex.Message);
        b.PlaceOrder("MNQ", -1, OrderType.Market, 2);                                                // zamknięcie zawsze wolno
        Assert.Throws<BrokerException>(() => b.PlaceOrder("NQ", -1, OrderType.Market, 2));           // mini 2 > 1
        b.PlaceOrder("NQ", -1, OrderType.Market, 1);
        var lim = b.Orders.Single();
        Assert.Throws<BrokerException>(() => b.ModifyOrder(lim.Id, qty: 5));                         // podniesienie ilości też sprawdzane
        var desk = new TradeDesk(b, new TradeSettings { Risk = 10_000, MaxContracts = 10 });
        var p = new TradeProposal();
        p.Start(Contracts.Get("MNQ"), 1, 20_000);
        Assert.False(desk.Trade(p).Ok);                                                              // cała paczka sprawdzona z góry
    }

    [Fact]
    public void Trading_Hours_Reject_Outside_And_Close_At_The_End()
    {
        var b = Broker(new PropRules { HoursFrom = new TimeOnly(9, 30), HoursTo = new TimeOnly(16, 0) }, Ny(2026, 1, 14, 8));
        var ex = Assert.Throws<BrokerException>(() => b.PlaceOrder("MNQ", 1, OrderType.Market, 1));
        Assert.Contains("Outside trading hours", ex.Message);
        b.OnTick(U, Ny(2026, 1, 14, 9, 30), 20_000);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 1);
        b.PlaceOrder("MNQ", 1, OrderType.Limit, 1, 19_000);
        b.OnTick(U, Ny(2026, 1, 14, 15, 59), 20_020);
        b.OnTick(U, Ny(2026, 1, 14, 16, 1), 20_300);
        Assert.Empty(b.Trades); Assert.Empty(b.Orders);
        Assert.Equal(20_020, b.History[^1].Exit);
        Assert.Equal(Ny(2026, 1, 14, 16), b.History[^1].ExitUs);
    }

    // ---- cofanie ----

    [Fact]
    public void Rewind_Through_A_Failure_Restores_The_Position_And_Active_Status()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { MaxLoss = 2000, Drawdown = DrawdownKind.IntradayTrailing }, t);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, t + 1_000_000, 20_050);            // podłoga 49 000 (zapisana w dzienniku)
        b.OnTick(U, t + 5_000_000, 19_950);            // oblany
        Assert.True(b.Prop!.Failed);
        b.Rewind(t + 2_000_000);
        Assert.False(b.Prop!.Failed);
        Assert.Single(b.Trades);
        Assert.Equal(49_000, b.PropFloor);              // szczyt intraday sprzed naruszenia przywrócony
        b.Rewind(t);
        Assert.Equal(48_000, b.PropFloor);
    }

    [Fact]
    public void Rewind_Through_A_Daily_Lock_Unlocks()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { DailyLossLimit = 500 }, t);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, t + 5_000_000, 19_975);
        Assert.NotNull(b.Prop!.LockUntilUs);
        b.Rewind(t + 1_000_000);
        Assert.Null(b.Prop!.LockUntilUs);
        Assert.Single(b.Trades);
        Assert.DoesNotContain(b.Prop.Events, e => e.Kind == PropEventKind.DailyLimit);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
    }

    // ---- zaliczenie ----

    [Fact]
    public void Passed_Needs_Target_Min_Days_And_Consistency()
    {
        var rules = new PropRules { ProfitTarget = 1000, ConsistencyPercent = 50, MinTradingDays = 2 };
        // jeden dzień +1200: cel jest, ale 1 dzień i najlepszy dzień = 100% zysku
        var b = Broker(rules, Ny(2026, 7, 15, 10));
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, Ny(2026, 7, 15, 11), 20_060);
        b.CloseTrade(b.Trades[0].Id);
        Assert.False(b.Prop!.Passed);
        Assert.False(b.PropConsistencyOk);
        Assert.Equal(100, PropStatus.Of(b)!.BestDayPercent!.Value, 6);
        // drugi dzień +1200: łącznie 2400, najlepszy 1200 = 50% → zaliczone
        b.OnTick(U, Ny(2026, 7, 16, 10), 20_060);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, Ny(2026, 7, 16, 11), 20_120);
        b.CloseTrade(b.Trades[0].Id);
        Assert.True(b.Prop!.Passed);
        Assert.Contains(b.Prop.Events, e => e.Kind == PropEventKind.Passed);
        Assert.Equal(PropPhase.Passed, PropStatus.Of(b)!.Phase);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);    // po zaliczeniu handel trwa dalej
    }

    [Fact]
    public void Two_Days_But_Consistency_Broken_Is_Not_Passed()
    {
        var b = Broker(new PropRules { ProfitTarget = 1000, ConsistencyPercent = 40 }, Ny(2026, 7, 15, 10));
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, Ny(2026, 7, 15, 11), 20_100);       // +2000
        b.CloseTrade(b.Trades[0].Id);
        b.OnTick(U, Ny(2026, 7, 16, 10), 20_100);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, Ny(2026, 7, 16, 11), 20_110);       // +200 → najlepszy dzień 2000 / 2200 = 91%
        b.CloseTrade(b.Trades[0].Id);
        Assert.False(b.Prop!.Passed);
        Assert.False(PropStatus.Of(b)!.ConsistencyOk);
    }

    [Fact]
    public void Floor_Price_For_The_Chart_Line_Only_When_Unambiguous()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { MaxLoss = 2000 }, t);
        Assert.Null(b.PropFloorPrice(U));                          // bez pozycji
        b.PlaceOrder("MNQ", 1, OrderType.Market, 2);                // $4 / pkt
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);                 // $20 / pkt → $24 / pkt
        var p = b.PropFloorPrice(U)!.Value;
        Assert.Equal(20_000 - 2000 / 24.0, p, 6);
        b.OnTick(U, t + 1_000_000, Math.Ceiling(p * 4) / 4);       // tuż nad podłogą
        Assert.False(b.Prop!.Failed);
        b.SetMark("ES", 6000, t + 1_000_000);
        b.PlaceOrder("MES", 1, OrderType.Market, 1);                // drugi rynek → linia niejednoznaczna
        Assert.Null(b.PropFloorPrice(U));
    }

    // ---- zapis, szablony, eksport ----

    [Fact]
    public void Prop_State_Survives_Save_Load_And_Rewinds_After_Load()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-prop-" + Guid.NewGuid().ToString("N"));
        try
        {
            var t = Ny(2026, 7, 15, 10);
            var b = Broker(new PropRules { DailyLossLimit = 500, MaxLoss = 3000 }, t);
            b.PlaceOrder("NQ", 1, OrderType.Market, 1);
            b.OnTick(U, t + 5_000_000, 19_975);
            SimStore.Save(dir, new SimAccount(), b, "s1", "Test");
            var f = SimStore.Load(dir)!;
            var c = new SimBroker(Contracts.Get, 50_000);
            c.Load(f.Broker);
            Assert.True(c.PropOn);
            Assert.Equal(500, c.PropRules!.DailyLossLimit);
            Assert.NotNull(c.Prop!.LockUntilUs);
            c.Rewind(t + 1_000_000);
            Assert.Null(c.Prop!.LockUntilUs);
            var e = SimStore.LoadExport(dir)!;
            Assert.NotNull(e.Prop);
            Assert.Equal("locked", e.Prop!.Status);
            Assert.Contains(e.Prop.Events, x => x.Kind == "dailyLimit" && x.Utc.EndsWith('Z'));
            Assert.Equal("prop", e.Trades[^1].Reason);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Templates_Save_Rename_Delete_Import_Export()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-propt-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cat = new PropTemplates(dir);
            Assert.Empty(cat.All);                                        // zero wbudowanych
            var rules = new PropRules { AccountSize = 50_000, MaxLoss = 2000, Drawdown = DrawdownKind.EodTrailing, HoursFrom = new TimeOnly(9, 30), HoursTo = new TimeOnly(15, 55), MaxMicro = 20 };
            var t = cat.Save("My 50k", rules);
            Assert.True(File.Exists(Path.Combine(dir, PropTemplates.Folder, "My 50k.json")));
            cat.Rename(t, "Eval 50k");
            Assert.False(File.Exists(Path.Combine(dir, PropTemplates.Folder, "My 50k.json")));
            var again = new PropTemplates(dir);
            var loaded = again.Find("eval 50k")!;
            Assert.Equal(DrawdownKind.EodTrailing, loaded.Rules.Drawdown);
            Assert.Equal(new TimeOnly(15, 55), loaded.Rules.HoursTo);
            Assert.Null(loaded.Rules.DailyLossLimit);
            var exp = Path.Combine(dir, "out.json");
            PropTemplates.Export(loaded, exp);
            Assert.Contains("\"eodTrailing\"", File.ReadAllText(exp), StringComparison.OrdinalIgnoreCase);
            var imp = again.Import(exp);
            Assert.Equal("Eval 50k 2", imp.Name);
            again.Delete(imp);
            Assert.Single(again.All);
            var bad = Path.Combine(dir, "bad.json");
            File.WriteAllText(bad, "{\"format\":\"something\"}");
            Assert.Throws<PropTemplateException>(() => again.Import(bad));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Reset_Challenge_Restores_Account_Size_And_Clears_State()
    {
        var t = Ny(2026, 7, 15, 10);
        var b = Broker(new PropRules { AccountSize = 100_000, MaxLoss = 1000 }, t);
        Assert.Equal(100_000, b.Balance);
        b.PlaceOrder("NQ", 1, OrderType.Market, 1);
        b.OnTick(U, t + 1_000_000, 19_950);
        Assert.True(b.Prop!.Failed);
        b.ResetChallenge();
        Assert.False(b.Prop!.Failed);
        Assert.Equal(100_000, b.Balance);
        Assert.Empty(b.History);
    }
}
