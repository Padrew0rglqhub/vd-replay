using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>BRAIN Trade Panel na symulatorze: rachunki, propozycja, TRADE, części, BE, szybkie wejścia, linie wykresu.</summary>
public class TradeDeskTests
{
    private const long U = 1_000_000L;
    private static readonly ContractSpec Mnq = Contracts.Get("MNQ");

    private static (SimBroker B, TradeDesk D) Desk(double price = 20000, double risk = 200)
    {
        var b = new SimBroker(Contracts.Get);
        b.SetMark("MNQ", price, 1000 * U);
        return (b, new TradeDesk(b, new TradeSettings { Risk = risk }));
    }

    [Fact]
    public void Sizing_Contracts_From_Risk_And_Cap()
    {
        Assert.Equal(20, Sizing.MoneyPerContract(Mnq, 20000, 20010));          // 40 ticków × $0,50
        Assert.Equal(10, Sizing.Contracts(Mnq, 20000, 19990, 200, 0));
        Assert.Equal(6, Sizing.Contracts(Mnq, 20000, 19990, 200, 6));
        Assert.Equal(0, Sizing.Contracts(Mnq, 20000, 19900, 150, 10));         // $200 na kontrakt > ryzyko
        Assert.Equal(500, Sizing.RiskAmount(true, 1, 50_000));
        Assert.Equal([2, 1, 1], Sizing.Distribute(4, [40, 30, 30]));
        Assert.Equal(10, Sizing.Distribute(10, Sizing.Weights(3, null)).Sum());
    }

    [Fact]
    public void Proposal_Follows_Price_Until_Entry_Is_Dragged()
    {
        var p = new TradeProposal();
        p.Start(Mnq, 1, 20000, stopTicks: 40, targetR: 2);
        Assert.Equal((19990.0, 20020.0), (p.Sl, p.Targets[0]));
        p.Follow(20002.5);
        Assert.Equal(20002.5, p.Entry);
        Assert.Equal(19990, p.Sl);                       // SL stoi
        p.MoveEntry(19995);
        Assert.False(p.Anchored);
        Assert.Equal((19982.5, 20012.5), (p.Sl, p.Targets[0])); // cała pozycja przesunięta
        p.Follow(20010);
        Assert.Equal(19995, p.Entry);                    // LMT już nie jedzie
        Assert.False(p.MoveSl(19996));                   // SL po złej stronie
        Assert.True(p.AddTarget());
        Assert.Equal(2, p.Targets.Count);
    }

    [Fact]
    public void Trade_Splits_Targets_Into_Separate_Trades_With_Own_Brackets()
    {
        var (b, d) = Desk();
        var p = new TradeProposal();
        p.Start(Mnq, 1, 20000, stopTicks: 40, targetR: 1); // SL 19990, TP1 20010
        p.AddTarget();                                     // TP2 20020
        var view = p.Describe(d.RiskAmount, 10)!;
        Assert.Equal(10, view.Contracts);
        Assert.Equal(200, view.Risk);
        Assert.Equal(1.5, view.Rr, 9);
        var r = d.Trade(p);
        Assert.True(r.Ok, r.Message);
        Assert.False(p.Active);                            // propozycja zdjęta
        Assert.Equal([(5, 20010.0), (5, 20020.0)], b.Trades.Select(t => (t.Qty, t.Tp!.Value)));
        Assert.All(b.Trades, t => Assert.Equal(19990, t.Sl));
        b.OnTick("MNQ", 1001 * U, 20010);
        Assert.Single(b.History);
        Assert.Equal(1, b.History[0].R!.Value, 9);
    }

    [Fact]
    public void Trade_Caps_At_10_Contracts_And_Dragged_Entry_Becomes_Limit_Or_Stop()
    {
        var (b, d) = Desk(risk: 5000);
        var p = new TradeProposal();
        p.Start(Mnq, 1, 20000);
        p.MoveEntry(19990);
        Assert.True(d.Trade(p).Ok);
        Assert.Equal((OrderType.Limit, 10, 19990.0), (b.Orders[0].Type, b.Orders[0].Qty, b.Orders[0].Price!.Value));
        p.Start(Mnq, 1, 20000);
        p.MoveEntry(20010);                                 // wejście nad ceną dla longa = wybicie
        Assert.True(d.Trade(p).Ok);
        Assert.Equal(OrderType.Stop, b.Orders[1].Type);
    }

    [Fact]
    public void Trade_Refuses_Zero_Contracts_And_Far_Levels()
    {
        var (_, d) = Desk(risk: 10);
        var p = new TradeProposal();
        p.Start(Mnq, 1, 20000);
        Assert.Contains("0 contracts", d.Trade(p).Message);
        var (_, d2) = Desk(risk: 100_000);
        p.Start(Mnq, -1, 20000);
        p.MoveTarget(0, 17000);                              // > 10% od wejścia
        Assert.Contains("10%", d2.Trade(p).Message);
    }

    [Fact]
    public void Close_Part_Takes_Farthest_Targets_First_And_Break_Even()
    {
        var (b, d) = Desk();
        var p = new TradeProposal();
        p.Start(Mnq, 1, 20000, stopTicks: 40, targetR: 1);
        p.AddTarget();
        d.Trade(p);                                          // 5 @ TP 20010, 5 @ TP 20020
        Assert.False(d.BreakEven("MNQ").Ok);                // cena jeszcze nie za wejściem
        b.OnTick("MNQ", 1001 * U, 20005);
        var r = d.ClosePart("MNQ", 0.25);
        Assert.Equal("Closed 2 of 10", r.Message);
        Assert.Equal(20020, b.History[0].Tp);
        Assert.True(d.BreakEven("MNQ").Ok);
        Assert.All(b.Trades, t => Assert.Equal(20000, t.Sl));
    }

    [Fact]
    public void Quick_Entries_Reverse_Flatten_Cancel()
    {
        var (b, d) = Desk();
        Assert.True(d.QuickEntry("MNQ", 1, QuickPrice.Market, 3).Ok);
        Assert.True(d.QuickEntry("MNQ", 1, QuickPrice.Ask, 1).Ok);     // limit po ostatniej cenie
        Assert.Equal((OrderType.Limit, 20000.0), (b.Orders[0].Type, b.Orders[0].Price!.Value));
        Assert.True(d.Reverse("MNQ").Ok);
        Assert.Empty(b.Orders);
        Assert.Equal((-3, 20000.0), b.Position("MNQ"));
        Assert.True(d.PlaceAt("MNQ", 1, 19990, 1).Ok);
        Assert.True(d.PlaceAt("MNQ", 1, 20010, 1).Ok);
        Assert.Equal([OrderType.Limit, OrderType.Stop], b.Orders.Select(o => o.Type));
        Assert.True(d.Cancel("MNQ", OrderType.Stop).Ok);
        Assert.True(d.Flatten("MNQ").Ok);
        Assert.Empty(b.Trades); Assert.Empty(b.Orders);
        Assert.False(d.Flatten("MNQ").Ok);
    }

    [Fact]
    public void Lines_Merge_Same_Levels_And_Move_Drags_All_Of_Them()
    {
        var (b, d) = Desk();
        var p = new TradeProposal();
        p.Start(Mnq, 1, 20000, stopTicks: 40, targetR: 1);
        p.AddTarget();
        d.Trade(p);
        var lines = d.Lines("MNQ", null);
        var sl = lines.Single(l => l.Kind == LevelKind.PositionSl);
        Assert.Equal(2, sl.Ids.Count);
        Assert.StartsWith("SL x10 @ 19990.00", sl.Text);
        Assert.Equal(2, lines.Count(l => l.Kind == LevelKind.PositionTp));
        Assert.Empty(lines.Single(l => l.Kind == LevelKind.PositionEntry).Ids);
        Assert.True(d.Move(sl.Ids, 19995).Ok);
        Assert.All(b.Trades, t => Assert.Equal(19995, t.Sl));
        Assert.False(d.Move(sl.Ids, 15000).Ok);              // bezpiecznik 10%
        Assert.Empty(d.Lines("ES", null));
        Assert.Equal(4, d.OrderRows("MNQ").Count);           // 2 × SL + 2 × TP
    }

    [Fact]
    public void Moving_A_Pending_Entry_Moves_Its_Brackets()
    {
        var (b, d) = Desk();
        var id = b.PlaceOrder("MNQ", 1, OrderType.Limit, 1, 19990, sl: 19980, tp: 20010);
        Assert.True(d.Move(["o:" + id], 19985).Ok);
        Assert.Equal((19985.0, 19975.0, 20005.0), (b.Orders[0].Price!.Value, b.Orders[0].Sl!.Value, b.Orders[0].Tp!.Value));
        Assert.True(d.Remove("otp:" + id).Ok);
        Assert.Null(b.Orders[0].Tp);
    }

    [Fact]
    public void Boxes_Proposal_Then_One_Position_Box_Then_Closed_Box()
    {
        var (b, d) = Desk();
        var p = new TradeProposal();
        p.Start(Mnq, 1, 20000, stopTicks: 40, targetR: 1);
        p.AddTarget(); p.AddTarget();
        var box = Assert.Single(d.Boxes("MNQ", p));
        Assert.Equal(BoxKind.Proposal, box.Kind);
        Assert.Equal(0, box.StartUs);
        Assert.Equal(["1.0R", "2.0R", "3.0R"], box.Targets.Select(t => t.Text[^4..]));
        Assert.All(box.Targets, t => Assert.True(t.Removable));
        Assert.Equal(["p:sl"], box.Stops.Single().Ids);

        Assert.True(d.Trade(p).Ok);
        Assert.Equal(3, b.Trades.Count);
        box = Assert.Single(d.Boxes("MNQ", null));                       // 3 trade'y z jednego TRADE = jedno pudełko
        Assert.Equal(BoxKind.Position, box.Kind);
        Assert.Equal(3, box.Targets.Count);
        Assert.Equal(3, box.Stops.Single().Ids.Count);                   // wspólny SL rusza wszystkie
        Assert.StartsWith("LONG x10 MNQ @ 20000.00", box.Head);
        Assert.Equal(b.Trades[0].EntryUs, box.StartUs);
        Assert.Equal(0, box.EndUs);

        b.OnTick("MNQ", 1001 * U, 20010);                                 // TP1
        var boxes = d.Boxes("MNQ", null);
        Assert.Equal(2, Assert.Single(boxes, x => x.Kind == BoxKind.Position).Targets.Count);
        var closed = Assert.Single(boxes, x => x.Kind == BoxKind.Closed);
        Assert.Equal(1001 * U, closed.EndUs);
        Assert.Contains("+", closed.Head);
        Assert.EndsWith("R", closed.Head);
        Assert.Empty(closed.Stops.SelectMany(x => x.Ids));                 // zamknięte = nieprzesuwalne

        b.Flatten("MNQ");
        Assert.Single(d.Boxes("MNQ", null));                              // całe TRADE = jedno zamknięte pudełko
        Assert.Empty(d.Boxes("ES", null));
    }

    [Fact]
    public void Boxes_Pending_Orders_From_One_Click_Are_One_Box()
    {
        var (b, d) = Desk();
        b.PlaceOrder("MNQ", 1, OrderType.Limit, 2, 19990, sl: 19980, tp: 20010);
        b.PlaceOrder("MNQ", 1, OrderType.Limit, 1, 19990, sl: 19980, tp: 20020);
        var box = Assert.Single(d.Boxes("MNQ", null));
        Assert.Equal(BoxKind.Order, box.Kind);
        Assert.True(box.Entry.Removable);
        Assert.Equal(2, box.Entry.Ids.Count);
        Assert.StartsWith("BUY LMT x3 MNQ @ 19990.00", box.Entry.Text);
        Assert.Equal(2, box.Targets.Count);
        Assert.StartsWith("TP1 x2 @ 20010.00", box.Targets[0].Text);
        Assert.StartsWith("SL x3 @ 19980.00", box.Stops.Single().Text);
    }
}
