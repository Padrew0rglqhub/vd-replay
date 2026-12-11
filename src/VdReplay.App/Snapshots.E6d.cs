using System.Diagnostics;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 6d (panele informacyjne): Time &amp; Sales w trakcie replaya, Account overview z otwartą pozycją,
/// Account performance po kilku trade'ach, News przed odczytem i po nim, znaczniki zdarzeń na wykresie. <c>--snapshots &lt;katalog&gt; --set e6d</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need6d(bool ok, string what) { if (!ok) throw new InvalidOperationException("e6d: " + what); }

    private static void Pump(Func<bool> waiting)
    {
        for (var i = 0; i < 400 && waiting(); i++) { Thread.Sleep(50); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); }
    }

    private static void E6dSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        try { E6dBody(svc, maxDays, Do); }
        catch (Exception ex) { CrashLog.Write("e6d checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
    }

    private static void E6dBody(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vdr-snap-e6d-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new SessionStore(root);
        var t0 = UtcSec(2026, 8, 20, 13, 36, 0);   // 09:36 NY, 15:36 PL
        const long M = 60_000_000L;
        var us0 = t0 * 1_000_000L;

        // ── A: Time & Sales + Account overview ──
        var layout = new ChartLayoutState
        {
            Active = 0,
            Charts = [new ChartSpec { Id = 1, Symbol = "NQ", Interval = "1m", Mode = "ETH" }],
            Panels = [new PanelSpec { Id = 2, Kind = PanelSpec.KindTimeSales }, new PanelSpec { Id = 3, Kind = PanelSpec.KindAccount }],
            Windows =
            [
                new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.52, 1), Z = 1 },
                new PanelNode { Id = 2, Rect = new PRect(0.52, 0, 0.22, 1), Z = 2 },
                new PanelNode { Id = 3, Rect = new PRect(0.74, 0, 0.26, 1), Z = 3 },
            ],
        };
        var vm = E6Session(svc, store, layout, maxDays, t0, "NQ 20.08 SIM e6d");
        var hub = vm.Charts.Trading; var rv = vm.Replay; var bk = hub.Broker!;
        var ts = vm.Charts.Extras.Values.OfType<TimeSalesViewModel>().Single();
        var acc = vm.Charts.Extras.Values.OfType<AccountOverviewViewModel>().Single();
        Pump(() => { ts.Refresh(force: true); return ts.Message.StartsWith("Loading", StringComparison.Ordinal); });
        Need6d(ts.Rows.Count == ts.Options.RowsLimit, $"T&S: pełna lista ({ts.Rows.Count}, {ts.Message})");
        Need6d(ts.Rows[0].TimeUs <= us0 && ts.Rows.Zip(ts.Rows.Skip(1)).All(p => p.First.TimeUs >= p.Second.TimeUs), "T&S: najnowsze na górze, nic po czasie replaya");

        // otwarta pozycja: 2 MNQ market z SL 30 pkt
        var mark = hub.Mark("NQ") ?? throw new InvalidOperationException("e6d: brak ceny NQ");
        Need6d(hub.Run(d => { d.Broker.PlaceOrder("MNQ", 1, OrderType.Market, 2, sl: mark - 30); return new DeskResult(true, "MKT"); }).Ok, "market z SL");
        rv.MoveForSnapshot(us0 + 2 * M);
        ts.Refresh(force: true);
        var cursor = vm.Charts.TimeUs;
        Need6d(ts.Rows[0].TimeUs <= cursor && ts.Rows[0].TimeUs > us0, "T&S idzie z replayem");
        var s = acc.Summary!;
        Need6d(s.OpenTrades == 1 && s.Positions == 1 && Math.Abs(s.RiskUsd - (bk.Trades[0].Entry - bk.Trades[0].Sl!.Value) * 2 * 2) < 1e-6, $"Account: 1 pozycja, ryzyko przy SL ({s.RiskUsd})");
        Need6d(Math.Abs(s.Equity - (s.Balance + s.OpenPnl)) < 1e-6, "equity = saldo + otwarty P/L");

        // wydajność T&S: 200 klatek co 50 ms czasu replaya (≈ 10× przy 5 ms / klatkę)
        var sw = Stopwatch.StartNew();
        for (var i = 1; i <= 200; i++) { vm.Charts.TimeUs = cursor + i * 50_000L; ts.Refresh(force: true); }
        var perFrame = sw.Elapsed.TotalMilliseconds / 200;
        vm.Charts.TimeUs = cursor; ts.Refresh(force: true);
        Bench.Add(new { timeSales = new { msPerRefresh = Math.Round(perFrame, 3), rows = ts.Rows.Count } });
        Need6d(perFrame < 8, $"T&S: przeliczenie {perFrame:0.00} ms");
        Do("TimeSales-and-Account-open-position.png", 1600, 900, () => E6Shell(vm));

        // filtr Min size 10 + próg Big 20: tylko wiersze ≥ 10
        ts.SetOptions(ts.Options with { MinSize = 10, BigSize = 20 });
        Need6d(ts.Rows.Count > 0 && ts.Rows.All(r => r.Size >= 10), "T&S: filtr Min size po sklejeniu");
        Do("TimeSales-min10-big20.png", 1600, 900, () => E6Shell(vm));
        ts.SetOptions(ts.Options with { MinSize = 0 });
        Need6d(vm.Charts.Extras.Values.OfType<TimeSalesViewModel>().Single().ToSpec() is { MinSize: 0, BigSize: 20, Aggregate: true }, "ustawienia T&S do zapisu workspace");
        hub.Close();

        E6dPerformance(svc, store, maxDays, Do);
        E6dNews(svc, store, maxDays, Do);
    }

    private static T? FindIn<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) return t;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) if (FindIn<T>(c) is { } f) return f;
        return null;
    }

    /// <summary>C: News w dniu CPI (12.08.2026, 14:30 PL) — przed odczytem Actual „—”, po nim wartość; znaczniki wysokiej ważności na wykresie.</summary>
    private static void E6dNews(ChartDataService svc, SessionStore store, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        const long M = 60_000_000L;
        var cal = NewsCalendar.Get();
        Need6d(cal is not null, "kalendarz: brak pliku " + NewsCalendar.FilePath);
        var tRel = UtcSec(2026, 8, 12, 12, 30, 0);
        var cpi = cal!.Range(tRel, tRel + 60, 1).FirstOrDefault(e => e.Title == "Inflation Rate YoY") ?? throw new InvalidOperationException("e6d: brak CPI 12.08.2026 w kalendarzu");
        var t0 = tRel - 5 * 60;
        var layout = new ChartLayoutState
        {
            Active = 0,
            Charts = [new ChartSpec { Id = 1, Symbol = "NQ", Interval = "5m", Mode = "ETH" }],
            Panels = [new PanelSpec { Id = 2, Kind = PanelSpec.KindNews }],
            Windows =
            [
                new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.56, 1), Z = 1 },
                new PanelNode { Id = 2, Rect = new PRect(0.56, 0, 0.44, 1), Z = 2 },
            ],
        };
        var vm = E6Session(svc, store, layout, maxDays, t0, "NQ 12.08 CPI e6d");
        var rv = vm.Replay;
        var news = vm.Charts.Extras.Values.OfType<NewsViewModel>().Single();
        Need6d(news.MinImportance == 0 && !news.Markers && news.Day == new DateOnly(2026, 8, 12), "News: domyślnie średnia + wysoka, bez znaczników, dzień replaya");
        Need6d(news.Next?.UtcSec == tRel && news.Events.All(e => e.Importance >= 0), "News: najbliższe = 14:30 PL, filtr ważności");
        Need6d(cpi.ActualAt(news.NowSec) is null, "przed odczytem Actual ukryty");
        var shell = E6Shell(vm);
        var view = FindIn<NewsView>(news.View) ?? throw new InvalidOperationException("e6d: brak widoku News");
        Need6d(view.ActualOf(cpi.Id) == "—" && view.NextText.Contains("00:05:00", StringComparison.Ordinal), $"widok przed: Actual „—”, odliczanie 5 min ({view.ActualOf(cpi.Id)} | {view.NextText})");
        Do("News-before-release.png", 1600, 900, () => shell);

        news.SetMarkers(true);
        Need6d(vm.Charts.NewsMarkers == news && vm.Charts.ToState().Panels!.Single().Markers == true, "znaczniki włączone i w zapisie workspace");
        Do("News-chart-markers-upcoming.png", 1600, 900, () => E6Shell(vm));

        rv.MoveForSnapshot(tRel * 1_000_000L + 1 * M);
        vm.Charts.NotifyFrame();
        Need6d(view.ActualOf(cpi.Id) == cpi.Format(cpi.Actual) && cpi.Actual is not null, $"po odczycie Actual = {cpi.Format(cpi.Actual)} (widok {view.ActualOf(cpi.Id)})");
        Do("News-after-release-chart-markers.png", 1600, 900, () => E6Shell(vm));

        // cofnięcie przed odczyt: Actual znowu „—”
        rv.MoveForSnapshot(t0 * 1_000_000L + 2 * M);
        vm.Charts.NotifyFrame();
        Need6d(view.ActualOf(cpi.Id) == "—", "cofnięcie replaya ukrywa Actual");
        vm.Charts.Trading.Close();
    }

    /// <summary>B: kilka trade'ów w sesji London i New York → krzywa equity, liczby, rozkłady; cofnięcie replaya zdejmuje późniejsze trade'y.</summary>
    private static void E6dPerformance(ChartDataService svc, SessionStore store, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        const long M = 60_000_000L;
        var tL = UtcSec(2026, 8, 20, 6, 30, 0);   // 08:30 PL — London
        var layout = new ChartLayoutState
        {
            Active = 0,
            Charts = [new ChartSpec { Id = 1, Symbol = "NQ", Interval = "5m", Mode = "ETH" }],
            Panels = [new PanelSpec { Id = 2, Kind = PanelSpec.KindPerformance }, new PanelSpec { Id = 3, Kind = PanelSpec.KindAccount }],
            Windows =
            [
                new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.48, 1), Z = 1 },
                new PanelNode { Id = 2, Rect = new PRect(0.48, 0, 0.3, 1), Z = 2 },
                new PanelNode { Id = 3, Rect = new PRect(0.78, 0, 0.22, 1), Z = 3 },
            ],
        };
        var vm = E6Session(svc, store, layout, maxDays, tL, "NQ 20.08 SIM e6d perf");
        var hub = vm.Charts.Trading; var rv = vm.Replay; var bk = hub.Broker!;
        var perf = vm.Charts.Extras.Values.OfType<PerformanceViewModel>().Single();
        var usL = tL * 1_000_000L;
        void Trade(long openUs, int side, int qty, double slPts, long closeUs)
        {
            rv.MoveForSnapshot(openUs);
            var px = hub.Mark("NQ") ?? throw new InvalidOperationException("e6d: brak ceny NQ");
            Need6d(hub.Run(d => { d.Broker.PlaceOrder("MNQ", side, OrderType.Market, qty, sl: px - side * slPts); return new DeskResult(true, "MKT"); }).Ok, "market");
            rv.MoveForSnapshot(closeUs);
            hub.Run(d => d.Flatten("MNQ"));
        }
        var usN = UtcSec(2026, 8, 20, 13, 35, 0) * 1_000_000L;   // 09:35 NY
        Trade(usL + 1 * M, 1, 2, 20, usL + 15 * M);
        Trade(usL + 20 * M, -1, 1, 15, usL + 35 * M);
        Trade(usN, 1, 2, 25, usN + 10 * M);
        Trade(usN + 15 * M, -1, 1, 15, usN + 25 * M);
        Trade(usN + 30 * M, 1, 1, 20, usN + 45 * M);
        rv.MoveForSnapshot(usN + 50 * M);
        perf.Refresh(force: true);
        var rep = perf.Report!;
        Need6d(rep.Stats.Trades == bk.History.Count && rep.Stats.Trades >= 5, $"performance: {rep.Stats.Trades} trade'ów (historia {bk.History.Count})");
        Need6d(rep.BySession.Select(g => g.Name).SequenceEqual(["London", "New York"]), "rozkład po sesji: " + string.Join(",", rep.BySession.Select(g => g.Name)));
        Need6d(rep.ByHour.Select(g => g.Name).SequenceEqual(["08", "15", "16"]), "rozkład po godzinie PL: " + string.Join(",", rep.ByHour.Select(g => g.Name)));
        Need6d(Math.Abs(rep.Stats.NetPnl - (bk.Balance - bk.StartBalance)) < 1e-6 && Math.Abs(rep.Stats.Equity[^1].Balance - bk.Balance) < 1e-6, "suma $ = zmiana salda, krzywa kończy się na saldzie");
        Bench.Add(new { performance = new { trades = rep.Stats.Trades, net = Math.Round(rep.Stats.NetPnl, 2), totalR = Math.Round(rep.Stats.TotalR, 2), pf = rep.Stats.ProfitFactor, maxDd = Math.Round(rep.Stats.MaxDrawdown, 2) } });
        Do("Performance-after-trades.png", 1600, 900, () => E6Shell(vm));

        // cofnięcie przed trzecie wejście: w statystykach tylko trade'y London
        rv.MoveForSnapshot(usN - 5 * M);
        perf.Refresh(force: false);
        Need6d(perf.Report!.BySession.Select(g => g.Name).SequenceEqual(["London"]) && perf.Report.Stats.Trades == bk.History.Count, "cofnięcie: zostają trade'y sprzed czasu replaya");
        hub.Close();
    }
}
