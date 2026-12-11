using System.IO;
using System.Text.Json;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 6b (symulator SIM): Trade panel z propozycją LONG na wykresie, otwarta pozycja z SL/TP, historia z kilkoma trade'ami
/// i podsumowaniem, stan po cofnięciu replaya (późniejszy trade znika), DOM z naszymi zleceniami. <c>--snapshots &lt;katalog&gt; --set e6b</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need6b(bool ok, string what) { if (!ok) throw new InvalidOperationException("e6b: " + what); }

    internal static ChartLayoutState TradingLayout(bool dom) => new()
    {
        Active = 0,
        Charts = [new ChartSpec { Id = 1, Symbol = "NQ", Interval = "1m", Mode = "ETH" }],
        Panels = dom
            ? [new PanelSpec { Id = 2, Kind = PanelSpec.KindTradePanel }, new PanelSpec { Id = 3, Kind = PanelSpec.KindDom }]
            : [new PanelSpec { Id = 2, Kind = PanelSpec.KindTradePanel }],
        Windows = dom
            ?
            [
                new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.44, 1), Z = 1 },
                new PanelNode { Id = 3, Rect = new PRect(0.44, 0, 0.36, 1), Z = 2 },
                new PanelNode { Id = 2, Rect = new PRect(0.8, 0, 0.2, 1), Z = 3 },
            ]
            :
            [
                new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.75, 1), Z = 1 },
                new PanelNode { Id = 2, Rect = new PRect(0.75, 0, 0.25, 1), Z = 2 },
            ],
    };

    private static void E6bSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        try { E6bBody(svc, maxDays, Do); }
        catch (Exception ex) { CrashLog.Write("e6b checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
    }

    private static void E6bBody(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var root = Path.Combine(Path.GetTempPath(), "vdr-snap-e6b-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new SessionStore(root);
        var t0 = UtcSec(2026, 8, 20, 13, 36, 0);   // 09:36 NY, 15:36 PL
        const long M = 60_000_000L;
        var us0 = t0 * 1_000_000L;

        var vm = E6Session(svc, store, TradingLayout(dom: false), maxDays, t0, "NQ 20.08 SIM");
        var hub = vm.Charts.Trading;
        var rv = vm.Replay;
        Need6b(hub.HasSession && hub.Mark("NQ") is not null, "konto SIM otwarte, jest cena NQ");
        Need6b(hub.ActiveContract == "MNQ", "domyślny kontrakt MNQ");
        var bk = hub.Broker!;

        // 1) propozycja LONG: SL 30 pkt, dwa cele
        hub.StartProposal(1);
        var p = hub.Proposal;
        Need6b(p.Active && p.Anchored, "propozycja LONG");
        p.MoveSl(p.Entry - 30); p.MoveTarget(0, p.Entry + 30); p.AddTarget();
        var view = p.Describe(hub.Desk!.RiskAmount, 10)!;
        Need6b(view.Contracts == 3 && view.TargetQty.Sum() == 3, "3 kontrakty z $200 przy SL 30 pkt MNQ");
        Do("TradePanel-long-proposal.png", 1600, 900, () => E6Shell(vm));

        // 2) TRADE → pozycja z SL/TP; dwa trade'y (podział celów)
        var r = hub.Run(d => d.Trade(p));
        Need6b(r.Ok && bk.Trades.Count == 2 && bk.Trades.All(x => x.Sl is not null && x.Tp is not null), "TRADE: 2 trade'y z SL i TP — " + r.Message);
        rv.MoveForSnapshot(us0 + 3 * M);
        Need6b(bk.Trades.Count + bk.History.Count >= 2, "pozycja po 3 min");
        Do("Position-sl-tp.png", 1600, 900, () => E6Shell(vm));

        // 3) kilka trade'ów: zamknięcie, szybkie wejścia, Flatten
        rv.MoveForSnapshot(us0 + 6 * M); hub.Run(d => d.Flatten("MNQ"));
        rv.MoveForSnapshot(us0 + 8 * M); hub.Run(d => d.QuickEntry("MNQ", 1, QuickPrice.Market, 2));
        rv.MoveForSnapshot(us0 + 12 * M); hub.Run(d => d.Flatten("MNQ"));
        rv.MoveForSnapshot(us0 + 14 * M); hub.Run(d => d.QuickEntry("MNQ", -1, QuickPrice.Market, 1));
        rv.MoveForSnapshot(us0 + 19 * M); hub.Run(d => d.Flatten("MNQ"));
        rv.MoveForSnapshot(us0 + 20 * M);
        var n = bk.History.Count;
        Need6b(n >= 4, $"co najmniej 4 zamknięte trade'y (jest {n})");
        rv.SaveCursor();
        var sessionDir = Path.Combine(store.Root, rv.Active!.Id);
        var trades = JsonDocument.Parse(File.ReadAllText(Path.Combine(sessionDir, SimStore.TradesFile)));
        Need6b(trades.RootElement.GetProperty("trades").GetArrayLength() == n && File.Exists(Path.Combine(sessionDir, SimStore.SimFile)), "trades.json i sim.json obok session.json");
        Do("History-expanded.png", 1600, 900, () =>
        {
            vm.IsHistoryOpen = true; vm.HistoryHeight = 250;
            return E6Shell(vm);
        });

        // 4) cofnięcie replaya między wejściem a wyjściem ostatniego trade'u: wyjście znika, pozycja wraca
        var lastExit = bk.History[^1].ExitUs;
        rv.MoveForSnapshot(us0 + 16 * M);
        Need6b(bk.History.Count == n - 1 && bk.Trades.Count == 1 && bk.History.All(h => h.ExitUs <= us0 + 16 * M), "po cofnięciu ostatni trade zniknął, short znów otwarty");
        Need6b(lastExit > us0 + 16 * M, "ostatnie wyjście było po punkcie cofnięcia");
        Do("After-rewind.png", 1600, 900, () =>
        {
            vm.IsHistoryOpen = true; vm.HistoryHeight = 250;
            return E6Shell(vm);
        });
        vm.IsHistoryOpen = false;

        // 5) zapis → ponowne otwarcie sesji: konto i historia wracają
        rv.SaveCursor();
        var info = store.Load(rv.Active!.Id)!;
        var ws2 = new ChartWorkspace(svc, new AppSettings()) { SyncLoads = true };
        var rv2 = new ReplayViewModel(ws2, svc, store, new AppSettings());
        rv2.OpenForSnapshot(info, maxDays);
        Need6b(ws2.Trading.Broker!.History.Count == n - 1 && ws2.Trading.Broker.Trades.Count == 1, "po ponownym otwarciu: historia i pozycja z pliku");
        ws2.Trading.Close();

        E6bDom(svc, store, maxDays, t0, Do);
    }

    /// <summary>DOM trader z naszymi zleceniami: pozycja z SL/TP, limit kupna, limit sprzedaży, wolumen sesji po agresorze.</summary>
    private static void E6bDom(ChartDataService svc, SessionStore store, int? maxDays, long t0, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var t = t0 + 40 * 60;
        var vm = E6Session(svc, store, TradingLayout(dom: true), maxDays, t, "NQ 20.08 DOM");
        var hub = vm.Charts.Trading; var rv = vm.Replay;
        var mark = hub.Mark("NQ") ?? throw new InvalidOperationException("e6b: DOM bez ceny");
        Need6b(hub.Run(d => d.QuickEntry("MNQ", 1, QuickPrice.Market, 2)).Ok, "DOM: kupno MKT 2");
        var tr = hub.Broker!.Trades[0];
        Need6b(hub.Run(d => { d.Broker.ModifyTrade(tr.Id, sl: mark - 4, tp: mark + 4.5); return new DeskResult(true, "SL/TP"); }).Ok, "DOM: SL/TP pozycji");
        Need6b(hub.Run(d => d.PlaceAt("MNQ", 1, mark - 2, 1)).Ok && hub.Run(d => d.PlaceAt("MNQ", -1, mark + 2.5, 1)).Ok && hub.Run(d => d.PlaceAt("MNQ", 1, mark + 3.5, 1)).Ok, "DOM: limity z drabinki");
        // bez ruchu replaya: szybki rynek wypełniłby bliskie zlecenia, a zrzut ma je pokazać na drabince
        var dom = vm.Charts.Extras.Values.OfType<DomViewModel>().Single();
        Do("DOM-our-orders.png", 1600, 900, () =>
        {
            var shell = E6Shell(vm);
            var view = (DomPanelView)((System.Windows.Controls.Grid)((System.Windows.Controls.Border)dom.View).Child).Children[2];
            view.Ladder.UpdateLayout();
            Need6b(view.Ladder.ActualHeight > 100, "DOM: drabinka ma wysokość");
            return shell;
        });
        var lad = ((DomPanelView)((System.Windows.Controls.Grid)((System.Windows.Controls.Border)dom.View).Child).Children[2]).Ladder;
        Need6b(lad.CellCount >= 3 && lad.VolumeLevels > 10, $"DOM: nasze zlecenia na drabince ({lad.CellCount}) i wolumen sesji ({lad.VolumeLevels} cen)");
        hub.Close();
    }
}
