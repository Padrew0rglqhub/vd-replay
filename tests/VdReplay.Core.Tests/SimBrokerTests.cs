using System.Text.Json;
using VdReplay.Core.Data;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>Port SimBroker.test.ts ze starej platformy (czasy w sekundach → µs) + własne: fill na granicy ticka, zapis, cofanie.</summary>
public class SimBrokerTests
{
    private const string S = "MNQ";
    private const long U = 1_000_000L;

    // MNQ-like: 0,25 tick, $0,50 za tick -> $2 za punkt; underlying = symbol (jak w starych testach)
    private static ContractSpec Spec(string s, double commission = 0) => new(s, s, 0.25, 0.5, commission);

    private static SimBroker Broker(double price = 100, double commission = 0)
    {
        var b = new SimBroker(s => Spec(s, commission), 50_000);
        b.SetMark(S, price, 1000 * U);
        return b;
    }

    private static M1Bar Bar(long time, double o, double h, double l, double c) => new() { Time = time, Open = o, High = h, Low = l, Close = c, Volume = 1 };

    // ---- market ----
    [Fact]
    public void Market_Fills_At_Mark_And_Books_Pnl_On_Close()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 2);
        Assert.Single(b.Trades);
        Assert.Equal(100, b.Trades[0].Entry);
        b.OnTick(S, 1001 * U, 105);
        Assert.Equal(20, b.Unrealized); // 5 pkt * 2 szt * $2
        b.CloseTrade(b.Trades[0].Id);
        Assert.Equal(50_020, b.Balance);
        var h = b.History[0];
        Assert.Equal(105, h.Exit); Assert.Equal(ExitReason.Manual, h.Reason); Assert.Equal(20, h.Pnl); Assert.Null(h.R);
    }

    [Fact]
    public void Rejects_Without_Price_And_With_Bad_Quantity()
    {
        var b = new SimBroker(s => Spec(s));
        Assert.Throws<BrokerException>(() => b.PlaceOrder(S, 1, OrderType.Market, 1));
        Assert.Throws<BrokerException>(() => Broker().PlaceOrder(S, 1, OrderType.Market, 0));
        Assert.Throws<BrokerException>(() => Broker().PlaceOrder(S, 1, OrderType.Market, -2));
    }

    [Fact]
    public void Rejects_Brackets_On_The_Wrong_Side()
    {
        Assert.Contains("SL", Assert.Throws<BrokerException>(() => Broker(100).PlaceOrder(S, 1, OrderType.Market, 1, sl: 101)).Message);
        Assert.Contains("TP", Assert.Throws<BrokerException>(() => Broker(100).PlaceOrder(S, -1, OrderType.Market, 1, tp: 101)).Message);
    }

    // ---- zlecenia oczekujące na tickach ----
    [Fact]
    public void Buy_Limit_Fills_When_Price_Touches_It_Not_Before()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Limit, 1, 98);
        b.OnTick(S, 1001 * U, 98.25);
        Assert.Empty(b.Trades);
        b.OnTick(S, 1002 * U, 98);
        Assert.Equal(98, b.Trades[0].Entry); Assert.Equal(1002 * U, b.Trades[0].EntryUs);
        Assert.Empty(b.Orders);
    }

    [Fact]
    public void Sell_Limit_Buy_Stop_Sell_Stop_Trigger_On_The_Right_Side()
    {
        var b = Broker(100);
        b.PlaceOrder(S, -1, OrderType.Limit, 1, 102);
        b.PlaceOrder(S, 1, OrderType.Stop, 1, 103);
        b.PlaceOrder(S, -1, OrderType.Stop, 1, 97);
        b.OnTick(S, 1001 * U, 102);
        Assert.Equal([-1], b.Trades.Select(t => t.Side));
        b.OnTick(S, 1002 * U, 103.5); // luka przez stop: fill po printcie, nie po stopie
        Assert.Empty(b.Trades);         // buy stop zamknął shorta (netting)
        Assert.Equal((102.0, 103.5, ExitReason.Reverse), (b.History[0].Entry, b.History[0].Exit, b.History[0].Reason));
        b.OnTick(S, 1003 * U, 96.75);
        Assert.Equal((-1, 96.75), (b.Trades[0].Side, b.Trades[0].Entry));
    }

    [Fact]
    public void Rejects_Limit_And_Stop_On_The_Marketable_Side()
    {
        var b = Broker(100);
        Assert.Contains("Limit", Assert.Throws<BrokerException>(() => b.PlaceOrder(S, 1, OrderType.Limit, 1, 101)).Message);
        Assert.Contains("Stop", Assert.Throws<BrokerException>(() => b.PlaceOrder(S, 1, OrderType.Stop, 1, 99)).Message);
        Assert.Contains("Stop", Assert.Throws<BrokerException>(() => b.PlaceOrder(S, -1, OrderType.Stop, 1, 100)).Message);
        Assert.Contains("price", Assert.Throws<BrokerException>(() => b.PlaceOrder(S, 1, OrderType.Limit, 1)).Message);
    }

    [Fact]
    public void Validates_Brackets_Against_The_Order_Price_Not_The_Market()
    {
        var b = Broker(100);
        Assert.Contains("SL", Assert.Throws<BrokerException>(() => b.PlaceOrder(S, 1, OrderType.Limit, 1, 98, sl: 99)).Message);
        b.PlaceOrder(S, 1, OrderType.Limit, 1, 98, sl: 96, tp: 102);
        Assert.Equal((96.0, 102.0), (b.Orders[0].Sl!.Value, b.Orders[0].Tp!.Value));
    }

    [Fact]
    public void Cancel_And_Modify()
    {
        var b = Broker(100);
        var id = b.PlaceOrder(S, 1, OrderType.Limit, 1, 98, sl: 96);
        b.ModifyOrder(id, price: 97, tp: 101, clearSl: true);
        Assert.Equal((97.0, 101.0), (b.Orders[0].Price!.Value, b.Orders[0].Tp!.Value));
        Assert.Null(b.Orders[0].Sl);
        Assert.Contains("SL", Assert.Throws<BrokerException>(() => b.ModifyOrder(id, sl: 98)).Message);
        b.CancelOrder(id);
        b.OnTick(S, 1001 * U, 90);
        Assert.Empty(b.Trades);
    }

    // ---- wyjścia na tickach ----
    [Fact]
    public void Stop_Loss_Fills_At_The_Print_And_Gives_Minus_R()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1, sl: 98, tp: 104);
        b.OnTick(S, 1001 * U, 99);
        b.OnTick(S, 1002 * U, 97.5);
        var h = b.History[0];
        Assert.Equal((97.5, ExitReason.Sl, 4.0), (h.Exit, h.Reason, h.RiskUsd!.Value));
        Assert.Equal(-1.25, h.R!.Value, 9);
    }

    [Fact]
    public void Take_Profit_On_A_Short()
    {
        var b = Broker(100);
        b.PlaceOrder(S, -1, OrderType.Market, 3, sl: 102, tp: 96);
        b.OnTick(S, 1001 * U, 96);
        var h = b.History[0];
        Assert.Equal((96.0, ExitReason.Tp, 24.0, 2.0), (h.Exit, h.Reason, h.Pnl, h.R!.Value));
        Assert.Equal(50_024, b.Balance);
    }

    [Fact]
    public void A_Fresh_Fill_Never_Exits_On_The_Tick_That_Filled_It()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Stop, 1, 101, tp: 101.25);
        b.OnTick(S, 1001 * U, 101.5); // fill powyżej TP
        Assert.Single(b.Trades);
        b.OnTick(S, 1002 * U, 101.5);
        Assert.Equal(ExitReason.Tp, b.History[0].Reason);
    }

    [Fact]
    public void Sl_Moved_To_Break_Even_And_Sl_Added_After_Entry_Defines_1R_Once()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1);
        var id = b.Trades[0].Id;
        b.ModifyTrade(id, sl: 99);
        b.OnTick(S, 1001 * U, 103);
        b.ModifyTrade(id, sl: 100);
        Assert.Contains("SL", Assert.Throws<BrokerException>(() => b.ModifyTrade(id, sl: 103.5)).Message);
        b.OnTick(S, 1002 * U, 100);
        var h = b.History[0];
        Assert.Equal((100.0, ExitReason.Sl, 0.0, 0.0, 2.0), (h.Exit, h.Reason, h.Pnl, h.R!.Value, h.RiskUsd!.Value));
    }

    // ---- netting i częściowe zamknięcia ----
    [Fact]
    public void Opposite_Order_Closes_Fifo_Remainder_Opens_A_New_Trade()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1);
        b.OnTick(S, 1001 * U, 101);
        b.PlaceOrder(S, 1, OrderType.Market, 2);
        b.OnTick(S, 1002 * U, 102);
        b.PlaceOrder(S, -1, OrderType.Market, 4);
        Assert.Equal([(100.0, 1, 4.0), (101.0, 2, 4.0)], b.History.Select(h => (h.Entry, h.Qty, h.Pnl)));
        Assert.Single(b.Trades);
        Assert.Equal((-1, 1, 102.0), (b.Trades[0].Side, b.Trades[0].Qty, b.Trades[0].Entry));
    }

    [Fact]
    public void Partial_Close_Keeps_The_Rest_With_Its_Brackets()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 4, sl: 99);
        b.OnTick(S, 1001 * U, 102);
        b.CloseTrade(b.Trades[0].Id, 1);
        Assert.Equal((3, 99.0), (b.Trades[0].Qty, b.Trades[0].Sl!.Value));
        var h = b.History[0];
        Assert.Equal((1, 4.0, 2.0, 2.0), (h.Qty, h.Pnl, h.RiskUsd!.Value, h.R!.Value));
    }

    [Fact]
    public void Flatten_Closes_Trades_And_Cancels_Orders_Of_The_Symbol_Only()
    {
        var b = Broker(100);
        b.SetMark("ES", 5000, 1000 * U);
        b.PlaceOrder(S, 1, OrderType.Market, 1);
        b.PlaceOrder(S, 1, OrderType.Limit, 1, 90);
        b.PlaceOrder("ES", 1, OrderType.Limit, 1, 4990);
        b.Flatten(S);
        Assert.Empty(b.Trades);
        Assert.Equal(["ES"], b.Orders.Select(o => o.Symbol));
    }

    // ---- prowizja ----
    [Fact]
    public void Commission_Per_Contract_Per_Side_Included_In_Trade_Pnl()
    {
        var b = Broker(100, commission: 0.5);
        b.PlaceOrder(S, 1, OrderType.Market, 2, sl: 99);
        Assert.Equal(49_999, b.Balance);
        b.OnTick(S, 1001 * U, 103);
        b.CloseTrade(b.Trades[0].Id, 1);
        Assert.Equal((5.0, 1.0), (b.History[0].Pnl, b.History[0].Commission)); // 6 brutto - 0,5 wejście - 0,5 wyjście
        b.CloseTrade(b.Trades[0].Id);
        Assert.Equal(50_010, b.Balance);
        Assert.Equal(10, b.History.Sum(h => h.Pnl));
    }

    // ---- całe świece M1 (bez ticków) ----
    [Fact]
    public void Bar_Sl_And_Tp_Inside_One_Bar_Gives_Sl()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1, sl: 98, tp: 102);
        b.OnBar(S, Bar(1020, 100, 103, 97, 101));
        Assert.Equal((98.0, ExitReason.Sl, 1020 * U), (b.History[0].Exit, b.History[0].Reason, b.History[0].ExitUs));
    }

    [Fact]
    public void Bar_Tp_Inside_A_Bar_Fills_At_The_Tp_Price()
    {
        var b = Broker(100);
        b.PlaceOrder(S, -1, OrderType.Market, 1, sl: 102, tp: 98);
        b.OnBar(S, Bar(1020, 100, 101, 97, 99));
        Assert.Equal((98.0, ExitReason.Tp), (b.History[0].Exit, b.History[0].Reason));
    }

    [Fact]
    public void Bar_Gap_Through_Sl_Fills_At_Open_And_Gap_Through_Tp_Too()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1, sl: 98, tp: 104);
        b.OnBar(S, Bar(1020, 96, 97, 95, 96));
        Assert.Equal((96.0, ExitReason.Sl), (b.History[0].Exit, b.History[0].Reason));
        var c = Broker(100);
        c.PlaceOrder(S, 1, OrderType.Market, 1, sl: 98, tp: 104);
        c.OnBar(S, Bar(1020, 106, 107, 97, 106)); // choć świeca sięga też SL
        Assert.Equal((106.0, ExitReason.Tp), (c.History[0].Exit, c.History[0].Reason));
    }

    [Fact]
    public void Bar_Pending_Touch_Fills_At_Its_Price_Gap_Fills_At_Open()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Limit, 1, 98);
        b.PlaceOrder(S, 1, OrderType.Stop, 1, 103);
        b.OnBar(S, Bar(1020, 99.5, 100, 97.5, 99));
        Assert.Equal([98.0], b.Trades.Select(t => t.Entry));
        b.OnBar(S, Bar(1080, 104, 105, 103.5, 104.5));
        Assert.Equal([98.0, 104.0], b.Trades.Select(t => t.Entry));
    }

    [Fact]
    public void Bar_Entry_Bar_Sl_Inside_Is_Assumed_Hit_Tp_Is_Not()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Limit, 1, 98, sl: 97, tp: 101);
        b.OnBar(S, Bar(1020, 99, 102, 96.5, 100));
        Assert.Equal((98.0, 97.0, ExitReason.Sl), (b.History[0].Entry, b.History[0].Exit, b.History[0].Reason));
        var c = Broker(100);
        c.PlaceOrder(S, 1, OrderType.Limit, 1, 98, sl: 97, tp: 101);
        c.OnBar(S, Bar(1020, 99, 102, 97.5, 100));
        Assert.Single(c.Trades); // TP 101 w świecy wejścia nie jest brany
        c.OnBar(S, Bar(1080, 100, 101, 99, 100.5));
        Assert.Equal((101.0, ExitReason.Tp), (c.History[0].Exit, c.History[0].Reason));
    }

    [Fact]
    public void Bar_Updates_The_Mark_To_The_Close()
    {
        var b = Broker(100);
        b.OnBar(S, Bar(1020, 100, 101, 99, 100.75));
        Assert.True(b.TryGetMark(S, out var p, out var us));
        Assert.Equal((100.75, 1080 * U), (p, us));
    }

    // ---- wykonania (markery) ----
    [Fact]
    public void Records_Entry_And_Exit_Fills()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1, tp: 101);
        b.OnTick(S, 1001 * U, 101);
        Assert.Equal([(true, 1, 100.0, 1000 * U), (false, -1, 101.0, 1001 * U)], b.Fills.Select(f => (f.IsEntry, f.Side, f.Price, f.TimeUs)));
    }

    // ---- cofanie ----
    [Fact]
    public void Rewind_Restores_The_Account_At_A_Time()
    {
        var b = Broker(100); // zegar 1000
        b.PlaceOrder(S, 1, OrderType.Market, 1, tp: 103);
        b.OnTick(S, 1010 * U, 101);
        b.SetClock(1020 * U);
        var lmt = b.PlaceOrder(S, 1, OrderType.Limit, 1, 99);
        b.OnTick(S, 1030 * U, 103); // TP
        b.SetClock(1040 * U);
        b.CancelOrder(lmt);
        Assert.Equal(50_006, b.Balance);

        b.Rewind(1035 * U); // po TP, przed anulowaniem
        Assert.Equal([lmt], b.Orders.Select(o => o.Id));
        Assert.Single(b.History);
        b.Rewind(1025 * U); // przed TP
        Assert.Equal(50_000, b.Balance);
        Assert.Single(b.Trades);
        Assert.Empty(b.History);
        b.Rewind(999 * U); // przed wejściem
        Assert.Empty(b.Trades); Assert.Empty(b.Orders); Assert.Empty(b.Fills);
    }

    [Fact]
    public void Rewind_Tick_Boundary_Print_At_T_Is_Kept_Print_After_T_Is_Undone()
    {
        // nasza konwencja (ReplayEngine): tick o czasie <= T jest zużyty przy kursorze T
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1, tp: 101);
        b.OnTick(S, 1030 * U, 101);
        b.Rewind(1030 * U);
        Assert.Single(b.History);
        b.Rewind(1030 * U - 1);
        Assert.Single(b.Trades);
        Assert.Empty(b.History);
    }

    [Fact]
    public void Rewind_Bar_Fill_Is_Undone_Until_The_Bar_Has_Closed()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1, tp: 101);
        b.OnBar(S, Bar(1020, 100, 101.5, 99.5, 101));
        b.Rewind(1080 * U - 1);
        Assert.Single(b.Trades);
        b.OnBar(S, Bar(1020, 100, 101.5, 99.5, 101));
        b.Rewind(1080 * U);
        Assert.Single(b.History);
    }

    [Fact]
    public void Rewind_Then_New_Trades_Continue_With_Fresh_Ids()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1);
        b.OnTick(S, 1010 * U, 102);
        b.CloseTrade(b.Trades[0].Id);
        var firstClose = b.History[0].Id;
        b.Rewind(1005 * U);
        Assert.Empty(b.History);
        b.OnTick(S, 1006 * U, 101);
        b.CloseTrade(b.Trades[0].Id);
        Assert.NotEqual(firstClose, b.History[0].Id);
        Assert.Equal(2, b.History[0].Pnl);
    }

    // ---- zapis i odczyt ----
    [Fact]
    public void Survives_Json_And_Can_Still_Rewind_After_Loading()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1, tp: 103);
        b.OnTick(S, 1030 * U, 103); // TP
        b.SetClock(1040 * U);
        b.PlaceOrder(S, -1, OrderType.Market, 1);
        var json = JsonSerializer.Serialize(b.ToData());
        var c = new SimBroker(s => Spec(s));
        c.Load(JsonSerializer.Deserialize<SimBrokerData>(json)!);
        Assert.Equal(50_006, c.Balance);
        Assert.Equal("f2", c.History[0].EntryFillId);
        Assert.Equal(c.Fills[1].Id, c.History[0].ExitFillId);
        c.Rewind(1035 * U); // przed shortem
        Assert.Empty(c.Trades); Assert.Single(c.History);
        c.Rewind(1000 * U); // pierwsze wejście o 1000: zostaje
        Assert.Single(c.Trades);
        c.Rewind(999 * U);
        Assert.Empty(c.Fills);
        c.SetMark(S, 100, 2000 * U);
        c.PlaceOrder(S, 1, OrderType.Market, 1);
        Assert.NotEqual("f2", c.Fills[0].Id); // id liczą dalej po wczytaniu
    }

    [Fact]
    public void Closed_Trades_Keep_Their_Levels()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Market, 1, sl: 98, tp: 104);
        b.OnTick(S, 1001 * U, 104);
        var h = b.History[0];
        Assert.Equal((98.0, 104.0, ExitReason.Tp, 98.0), (h.Sl!.Value, h.Tp!.Value, h.Reason, h.InitialSl!.Value));
    }

    // ---- własne ----
    [Fact]
    public void Contracts_Share_The_Underlying_Price()
    {
        var b = new SimBroker(Contracts.Get);
        b.SetMark("NQ", 20000, 1000 * U);
        b.PlaceOrder("MNQ", 1, OrderType.Market, 1, sl: 19990);
        b.PlaceOrder("NQ", -1, OrderType.Market, 1);
        b.OnTick("NQ", 1001 * U, 20010);
        Assert.Equal(20, b.TradePnl(b.Trades[0]));   // MNQ $2/pkt
        Assert.Equal(-200, b.TradePnl(b.Trades[1])); // NQ $20/pkt — osobny kontrakt, bez nettingu z MNQ
        b.OnTick("NQ", 1002 * U, 19990);
        Assert.Equal(ExitReason.Sl, b.History[0].Reason);
        Assert.Equal(-1, b.History[0].R!.Value, 9);
    }

    [Fact]
    public void Cancel_Orders_By_Type_And_Position()
    {
        var b = Broker(100);
        b.PlaceOrder(S, 1, OrderType.Limit, 1, 98);
        b.PlaceOrder(S, 1, OrderType.Stop, 1, 103);
        b.PlaceOrder(S, 1, OrderType.Market, 2);
        b.OnTick(S, 1001 * U, 101);
        b.PlaceOrder(S, 1, OrderType.Market, 1);
        Assert.Equal((3, 100 + 1.0 / 3), b.Position(S));
        Assert.Equal(1, b.CancelOrders(S, OrderType.Stop));
        Assert.Equal([OrderType.Limit], b.Orders.Select(o => o.Type));
        Assert.Equal(1, b.CancelOrders(S));
        Assert.Empty(b.Orders);
    }

    [Fact]
    public void Contract_Specs_Match_Cme()
    {
        Assert.Equal(2, Contracts.Get("MNQ").PointValue);
        Assert.Equal(20, Contracts.Get("NQ").PointValue);
        Assert.Equal(50, Contracts.Get("ES").PointValue);
        Assert.Equal(5, Contracts.Get("MES").PointValue);
        Assert.Equal(10, Contracts.Get("MGC").PointValue, 9);
        Assert.Equal(100, Contracts.Get("GC").PointValue, 9);
        Assert.Equal("MNQ", Contracts.DefaultFor("NQ"));
        Assert.Equal(["MGC", "GC"], Contracts.ForUnderlying("MGC").Select(c => c.Symbol));
    }
}
