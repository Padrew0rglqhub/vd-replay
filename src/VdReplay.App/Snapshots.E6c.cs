using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 6c (pudełka handlu w stylu Price targets): propozycja LONG z 3 celami, otwarta pozycja (3 trade'y z jednego TRADE =
/// jedno pudełko), zlecenie oczekujące, zamknięty trade obok rysunku Price targets, cofnięcie replaya usuwa pudełko. <c>--snapshots &lt;katalog&gt; --set e6c</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need6c(bool ok, string what) { if (!ok) throw new InvalidOperationException("e6c: " + what); }

    private static void E6cSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        try { E6cBody(svc, maxDays, Do); }
        catch (Exception ex) { CrashLog.Write("e6c checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
    }

    private static void E6cBody(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vdr-snap-e6c-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new SessionStore(root);
        var t0 = UtcSec(2026, 8, 20, 13, 36, 0);   // 09:36 NY, 15:36 PL
        const long M = 60_000_000L;
        var us0 = t0 * 1_000_000L;

        var vm = E6Session(svc, store, TradingLayout(dom: false), maxDays, t0, "NQ 20.08 SIM e6c");
        var hub = vm.Charts.Trading; var rv = vm.Replay; var bk = hub.Broker!;
        var mark0 = hub.Mark("NQ") ?? throw new InvalidOperationException("e6c: brak ceny NQ");

        // 1) propozycja LONG: SL 30 pkt, trzy cele (1R, 2R, 3R)
        hub.StartProposal(1);
        var p = hub.Proposal;
        p.MoveSl(p.Entry - 30); p.MoveTarget(0, p.Entry + 30); p.AddTarget(); p.AddTarget();
        var boxes = hub.Boxes("NQ");
        Need6c(boxes.Count == 1 && boxes[0].Kind == BoxKind.Proposal && boxes[0].Targets.Count == 3 && boxes[0].Stops.Count == 1, "propozycja = 1 pudełko z 3 celami");
        Need6c(boxes[0].Targets.All(t => t.Removable) && boxes[0].Targets[2].Text.EndsWith("3.0R", StringComparison.Ordinal), "cele z krzyżykiem i R na plakietce");
        Do("Proposal-long-3-targets.png", 1600, 900, () => E6Shell(vm));

        // 2) TRADE → 3 trade'y (fill na każdy cel) = jedno pudełko pozycji, rośnie z replayem
        var r = hub.Run(d => d.Trade(p));
        var entryUs = bk.Trades.Count > 0 ? bk.Trades[0].EntryUs : 0;
        Need6c(r.Ok && bk.Trades.Count == 3, "TRADE: 3 trade'y — " + r.Message);
        rv.MoveForSnapshot(us0 + 4 * M);
        boxes = hub.Boxes("NQ");
        var pos = boxes.Where(b => b.Kind == BoxKind.Position).ToList();
        Need6c(pos.Count == 1 && pos[0].Targets.Count == bk.Trades.Count && pos[0].StartUs == bk.Trades[0].EntryUs, $"pozycja = 1 pudełko (trade'ów {bk.Trades.Count}, pudełek {pos.Count})");
        Need6c(pos[0].Stops.Count == 1 && pos[0].Stops[0].Ids.Count == bk.Trades.Count, "wspólny SL ciągnie wszystkie trade'y");
        Do("Position-open.png", 1600, 900, () => E6Shell(vm));

        // 3) zlecenie oczekujące LMT z SL/TP pod rynkiem (obok otwartej pozycji)
        var mark = hub.Mark("NQ")!.Value;
        Need6c(hub.Run(d => { d.Broker.PlaceOrder("MNQ", 1, OrderType.Limit, 2, mark - 40, sl: mark - 60, tp: mark - 10); return new DeskResult(true, "LMT"); }).Ok, "LMT z SL/TP");
        boxes = hub.Boxes("NQ");
        Need6c(boxes.Count(b => b.Kind == BoxKind.Order) == 1 && boxes.Single(b => b.Kind == BoxKind.Order).Entry.Removable, "zlecenie = pudełko z krzyżykiem");
        Do("Pending-order.png", 1600, 900, () => E6Shell(vm));

        // 4) zamknięcie → blade pudełko od wejścia do wyjścia z wynikiem; obok rysunek Price targets do porównania
        rv.MoveForSnapshot(us0 + 9 * M); hub.Run(d => d.Flatten("MNQ"));
        rv.MoveForSnapshot(us0 + 14 * M);
        boxes = hub.Boxes("NQ");
        var closed = boxes.Where(b => b.Kind == BoxKind.Closed && b.StartUs == entryUs).ToList();
        Need6c(closed.Count == 1 && closed[0].EndUs > closed[0].StartUs && closed[0].Head.EndsWith('R'), $"zamknięty TRADE = 1 blade pudełko z wynikiem w R (jest {closed.Count}: {string.Join(" | ", boxes.Select(b => b.Kind + " " + b.Head))})");
        Need6c(!boxes.Any(b => b.Kind is BoxKind.Position or BoxKind.Order), "po Flatten brak pozycji i zleceń");
        var set = vm.Charts.Drawings;
        var pt = new DrawingObject { Id = set.NextId(), Tool = DrawingTools.PriceTargets, Style = DrawingTools.FactoryStyle(DrawingTools.PriceTargets) };
        pt.Points = [new DrawPoint(t0 - 26 * 60, mark0 - 10), new DrawPoint(t0 - 14 * 60, mark0 - 30), new DrawPoint(t0 - 14 * 60, mark0 + 30)];
        set.For("NQ").Add(pt);
        Do("Closed-vs-price-targets.png", 1600, 900, () => E6Shell(vm));

        // 5) cofnięcie replaya przed wyjście (SL trafiony po ~4 min): zamknięte pudełko znika, pozycja wraca
        rv.MoveForSnapshot(us0 + 4 * M);
        boxes = hub.Boxes("NQ");
        Need6c(!boxes.Any(b => b.Kind == BoxKind.Closed && b.EndUs > us0 + 4 * M) && boxes.Count(b => b.Kind == BoxKind.Position && b.StartUs == entryUs) == 1, $"cofnięcie: zamknięte pudełko znika, pozycja wraca ({string.Join(" | ", boxes.Select(b => b.Kind + " " + b.StartUs + "-" + b.EndUs + " " + b.Head))}; entry {entryUs}, now {us0 + 4 * M})");
        hub.Close();
    }
}
