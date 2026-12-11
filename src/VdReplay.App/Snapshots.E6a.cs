using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 6a (nowa skorupa): okna paneli jak na makiecie (2 wykresy NQ, watchlista, TPO + T&amp;S w zakładkach, ES na dole),
/// maksymalizacja, Bind, odpięte okno, migracja starego układu. <c>--snapshots &lt;katalog&gt; --set e6a</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need6(bool ok, string what) { if (!ok) throw new InvalidOperationException("e6a: " + what); }

    /// <summary>Układ z makiety kroku 1 (ułamki obszaru).</summary>
    internal static ChartLayoutState MockupLayout()
    {
        var tpo = new VdReplay.Core.Tpo.TpoSettings { HistoryDays = 3 };
        var st = new ChartLayoutState
        {
            Active = 0,
            Charts =
            [
                new ChartSpec { Id = 1, Symbol = "NQ", Interval = "1m", Mode = "ETH" },
                new ChartSpec { Id = 2, Symbol = "NQ", Interval = "5m", Mode = "ETH" },
                new ChartSpec { Id = 3, Symbol = "ES", Interval = "15m", Mode = "ETH" },
                new ChartSpec { Id = 4, Symbol = "NQ", Interval = tpo.BuildInterval.Label, Mode = "ETH", Kind = ChartSpec.KindTpo, Tpo = tpo },
            ],
            Panels = [new PanelSpec { Id = 5, Kind = PanelSpec.KindWatchlist }, new PanelSpec { Id = 6, Kind = PanelSpec.KindTimeSales }],
            Windows =
            [
                new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.47, 0.6), Z = 1 },
                new PanelNode { Id = 2, Rect = new PRect(0.47, 0, 0.35, 0.6), Z = 2 },
                new PanelNode { Id = 5, Rect = new PRect(0.82, 0, 0.18, 0.3), Z = 3 },
                new PanelNode { Kind = PanelNode.KindGroup, Rect = new PRect(0.82, 0.3, 0.18, 0.3), Z = 4, Children = [new PanelNode { Id = 4 }, new PanelNode { Id = 6 }] },
                new PanelNode { Id = 3, Rect = new PRect(0, 0.6, 1, 0.4), Z = 5 },
            ],
        };
        return st;
    }

    private static ShellViewModel E6Session(ChartDataService svc, SessionStore store, ChartLayoutState state, int? maxDays, long tSec, string name, AppSettings? settings = null)
    {
        settings ??= new AppSettings();
        var ws = new ChartWorkspace(svc, settings) { SyncLoads = true };
        WatchlistViewModel.MaxDays = maxDays;
        var rv = new ReplayViewModel(ws, svc, store, settings);
        var shell = new ShellViewModel(ws, rv);
        foreach (var inst in state.Charts.Select(c => Instrument.ByUiName(c.Symbol)).Distinct()) Warm(svc, inst, tSec - 86400, tSec);
        var info = store.Create(name, tSec * 1_000_000L, state);
        rv.OpenForSnapshot(info, maxDays);
        ws.NotifyFrame();
        return shell;
    }

    private static MainShell E6Shell(ShellViewModel vm)
    {
        var shell = new MainShell { DataContext = vm };
        shell.Width = 1600; shell.Height = 900;
        for (var i = 0; i < 2; i++) { shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout(); }
        return shell;
    }

    /// <summary>Okienko (popup) narysowane nad powłoką pod elementem <paramref name="anchor"/> — RenderTargetBitmap nie widzi popupów.</summary>
    private static FrameworkElement WithPopup(MainShell shell, FrameworkElement card, FrameworkElement anchor, double dx = 0)
    {
        var at = anchor.TranslatePoint(new Point(0, anchor.ActualHeight + 4), shell);
        var canvas = new Canvas { IsHitTestVisible = false, Width = 1600, Height = 900 };
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(card, Math.Min(at.X + dx, 1600 - card.DesiredSize.Width - 8)); Canvas.SetTop(card, at.Y);
        canvas.Children.Add(card);
        return new Grid { Children = { shell, canvas } };
    }

    private static void E6aSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        // kontrola poza Do nie może wywrócić aplikacji (okno błędu blokuje tryb zrzutów) — trafia do raportu
        try { E6aBody(svc, maxDays, Do); }
        catch (Exception ex) { CrashLog.Write("e6a checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
    }

    private static void E6aBody(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e6a-" + Guid.NewGuid().ToString("N")[..8]));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);

        // ── migracja: stary zapis 2×2 → prostokąty, ustawienia wykresów zostają ──
        {
            var old = JsonSerializer.Deserialize<ChartLayoutState>("{\"Layout\":\"4\",\"SplitA\":0.6,\"SplitB\":0.45,\"Charts\":[{\"Symbol\":\"NQ\",\"Interval\":\"1m\",\"Slot\":0,\"VaToolbar\":true},{\"Symbol\":\"ES\",\"Interval\":\"5m\",\"Slot\":1},{\"Symbol\":\"MGC\",\"Interval\":\"1m\",\"Slot\":2},{\"Symbol\":\"NQ\",\"Interval\":\"5m\",\"Kind\":\"TPO\",\"Slot\":3}]}")!;
            var ws = new ChartWorkspace(null, new AppSettings { Workspace = old });
            Need6(ws.Windows.Count == 4 && ws.Charts.All(c => ws.TopOf(c) is not null), "migracja: 4 okna");
            Need6(Math.Abs(ws.TopOf(ws.Charts[0])!.W - 0.6) < 1e-9 && Math.Abs(ws.TopOf(ws.Charts[3])!.Y - 0.45) < 1e-9, "migracja: rozdzielacze");
            Need6(ws.Charts[0].VaToolbar && ws.Charts[3].IsTpo, "migracja: ustawienia wykresów");
        }

        ShellViewModel? vm = null; MainShell? shell = null;
        Do("Workspace-mockup.png", 1600, 900, () =>
        {
            vm = E6Session(svc, store, MockupLayout(), maxDays, t, "NQ 20.08 rano");
            shell = E6Shell(vm);
            Need6(shell.Area.Frames.Count == 5, "5 okien w obszarze");
            Need6(vm.Charts.Extras.Values.OfType<WatchlistViewModel>().Single().Rows.First(r => r.Symbol == "NQ").Last != "—", "watchlista ma cenę NQ");
            return shell;
        });
        if (vm is null || shell is null) return;
        var ws6 = vm.Charts;

        Do("Analytics-popover.png", 1600, 900, () =>
        {
            var s = E6Shell(vm);
            var card = new CategoryPopoverView(vm, PanelCatalog.Of("Analytics"), () => { });
            Need6(PanelCatalog.Of("Analytics").Count(t => t.Open is not null) == 3 && PanelCatalog.Of("Informational").All(t => t.Open is null), "kafelki: Chart/TPO/Watchlist działają, Informational wyszarzone (Trading działa od e6b)");
            return WithPopup(s, card, (FrameworkElement)s.Bar.FindName("AnalyticsButton"));
        });

        // kafelek Chart: nowy wykres w pierwszym wolnym miejscu albo kaskadą (obszar pełny → kaskada +24 px nad najwyższym oknem)
        {
            var before = ws6.Windows.Count;
            var top = ws6.Windows.OrderByDescending(w => w.Z).First();
            var added = ws6.AddChart() ?? throw new InvalidOperationException("e6a: AddChart");
            var n = ws6.TopOf(added)!;
            Need6(ws6.Windows.Count == before + 1 && n.Z == ws6.Windows.Max(w => w.Z), "nowy panel na wierzchu");
            Need6(Math.Abs(n.X - Math.Min(top.X + 24 / ws6.AreaSize.Width, 1 - n.W)) < 1e-6, "kaskada +24 px");
            ws6.Remove(added);
            var cap = 0;
            while (ws6.CanAddPanel && cap++ < 20) ws6.AddExtra(PanelSpec.KindWatchlist);
            Need6(!ws6.CanAddPanel && ws6.AddChart() is null, "limit paneli");
            foreach (var id in ws6.Extras.Keys.Where(k => k > 6).ToList()) ws6.RemovePanel(id);
            Need6(ws6.Windows.Count == 5, "panele limitu zamknięte");
        }

        // klik w symbol watchlisty = prośba o symbol aktywnego wykresu
        {
            string? asked = null;
            void On(string s) => asked = s;
            ws6.SymbolRequested += On;
            var wl = ws6.Extras.Values.OfType<WatchlistViewModel>().Single();
            wl.Pick(wl.Rows.First(r => r.Symbol == "MGC"));
            ws6.SymbolRequested -= On;
            Need6(asked == "MGC", "watchlista: klik zmienia symbol aktywnego wykresu");
        }

        Do("Session-screen.png", 1600, 900, () =>
        {
            vm.IsSessionScreen = true;
            return E6Shell(vm);
        });

        Do("Workspace-list.png", 1600, 900, () =>
        {
            vm.IsSessionScreen = false;
            var settings = new AppSettings { Workspaces = [new WorkspaceEntry { Name = "Main", Layout = MockupLayout() }, new WorkspaceEntry { Name = "Scalping 1m", Layout = MockupLayout() }], ActiveWorkspace = "Main" };
            var list = new WorkspaceList(ws6, vm.Replay, settings);
            Need6(list.SaveAs("Gold") && settings.ActiveWorkspace == "Gold" && settings.Workspaces.Count == 3, "Save as");
            Need6(!list.SaveAs("main"), "nazwa zajęta");
            Need6(list.Rename("Gold + NQ") && settings.Workspaces.Any(w => w.Name == "Gold + NQ"), "Rename");
            Need6(settings.Workspaces.Single(w => w.Name == "Gold + NQ").Layout is { Drawings: null, Windows.Count: 5 }, "workspace bez rysunków, z oknami");
            var s = E6Shell(vm);
            return WithPopup(s, TopBarView.BuildWorkspaceList(list, () => { }), (FrameworkElement)s.Bar.FindName("WorkspaceButton"));
        });

        Do("Trade-history-open.png", 1600, 900, () =>
        {
            vm.IsHistoryOpen = true; vm.HistoryHeight = 170;
            return E6Shell(vm);
        });
        vm.IsHistoryOpen = false;

        // watchlista: cena = zamknięcie ostatniej pełnej minuty przed T
        {
            var wl = ws6.Extras.Values.OfType<WatchlistViewModel>().Single();
            var nq = ws6.Charts.First(c => c.Instrument.UiName == "NQ" && !c.IsTpo);
            var q = WatchQuotes.At(nq.M1, t);
            Need6(q is { } v && wl.Rows.First(r => r.Symbol == "NQ").Last == v.Last.ToString("N2", System.Globalization.CultureInfo.InvariantCulture), "watchlista = M1 do T");
            Need6(q!.Value.BarTime + 60 <= t, "zero przecieku");
        }

        Do("Workspace-maximized.png", 1600, 900, () =>
        {
            ws6.ToggleMaximize(ws6.TopOf(2)!);
            var s = E6Shell(vm);
            Need6(Math.Abs(s.Area.Frames.Single(f => f.Node.Maximized).Width - s.Area.ActualWidth) < 1.5, "maksymalizacja na cały obszar");
            ws6.ToggleMaximize(ws6.TopOf(2)!);
            return s;
        });

        Do("Workspace-bind.png", 1600, 900, () =>
        {
            var b = ws6.CreateBind([ws6.TopOf(1)!, ws6.TopOf(2)!]) ?? throw new InvalidOperationException("e6a: Bind");
            Need6(Math.Abs(PanelLayout.ChildRect(b.Rect, b.Children!.Single(c => c.Id == 2)).X - 0.47) < 1e-9, "Bind zachowuje położenie dziecka");
            return E6Shell(vm);
        });

        Do("Detached-bind-window.png", 1100, 600, () =>
        {
            var b = ws6.Windows.Single(w => w.IsBind);
            ws6.Detach(b);
            var frame = new PanelFrame(ws6, b, null, inWindow: true);
            var host = new Border { Background = (Brush)Application.Current.FindResource("BackBrush"), Padding = new Thickness(8), Child = frame };
            host.Width = 1100; host.Height = 600; host.Measure(new Size(1100, 600)); host.Arrange(new Rect(0, 0, 1100, 600)); host.UpdateLayout();
            frame.ForceBindLayout();
            return host;
        });
        {
            var b = ws6.Windows.Single(w => w.IsBind);
            ws6.Pin(b);
            ws6.Unbind(b);
            Need6(ws6.Windows.Count == 5 && Math.Abs(ws6.TopOf(2)!.X - 0.47) < 1e-9, "Unbind przywraca okna");
        }

        // ── część C: pędzel Bind ──
        {
            var s = E6Shell(vm);
            s.Area.StartBrush();
            Need6(BindBrush.Active, "pędzel włączony");
            s.Area.BrushLayerView!.Paint(new Point(200, 200));
            s.Area.BrushLayerView.Finish();
            Need6(Toast.Last == BindBrush.TooFew && !ws6.Windows.Any(w => w.IsBind), "jedno okno = dymek, bez Binda");
            s.Area.StartBrush();
            s.Area.BrushLayerView!.Paint(new Point(200, 200)); s.Area.BrushLayerView.Paint(new Point(900, 220));
            s.Area.BrushLayerView.Cancel();
            Need6(!BindBrush.Active && !ws6.Windows.Any(w => w.IsBind), "Esc / prawy klik anuluje");
        }
        Do("Bind-brush-painting.png", 1600, 900, () =>
        {
            var s = E6Shell(vm);
            s.Area.StartBrush();
            var layer = s.Area.BrushLayerView!;
            foreach (var x in new[] { 260.0, 420, 600, 760, 900, 1050, 1150 }) layer.Paint(new Point(x, 230 + Math.Sin(x / 140) * 40));
            Need6(layer.Picked.Count == 2, "dwa okna podświetlone");
            for (var i = 0; i < 2; i++) { s.Measure(new Size(1600, 900)); s.Arrange(new Rect(0, 0, 1600, 900)); s.UpdateLayout(); }
            return s;
        });
        Do("Bind-done.png", 1600, 900, () =>
        {
            var area = PanelAreaView.Of(ws6)!;
            area.BrushLayerView!.Finish();
            var b = ws6.Windows.SingleOrDefault(w => w.IsBind) ?? throw new InvalidOperationException("e6a: brak Binda po pędzlu");
            Need6(b.PanelIds().OrderBy(i => i).SequenceEqual(new[] { 1, 2 }), "Bind z NQ 1m i NQ 5m");
            var s = E6Shell(vm);
            foreach (var f in s.Area.Frames) f.ForceBindLayout();
            return s;
        });
        {
            var b = ws6.Windows.Single(w => w.IsBind);
            var st = ws6.ToState();
            var back = JsonSerializer.Deserialize<ChartLayoutState>(JsonSerializer.Serialize(st))!; back.Normalize();
            Need6(back.Windows!.Count(w => w.IsBind) == 1 && back.Windows!.Count(w => w.IsGroup) == 1, "Bind i Group w zapisie");
        }


        // ── jeden pasek rysunków: rysunek na drugim wykresie (NQ 5m) ──
        Do("Drawbar-second-chart.png", 1600, 900, () =>
        {
            var s = E6Shell(vm);
            var second = ws6.ChartOf(2)!;
            ws6.SetActive(second);
            var bar = s.DrawBar ?? throw new InvalidOperationException("e6a: brak paska");
            Need6(bar.Target == second, "pasek rysuje na aktywnym (drugim) wykresie");
            var card = s.Cards.First(c => c.DataContext == second);
            Need6(card.DrawBar == bar, "karta widzi wspólny pasek");
            bar.Buttons.First(b => Equals(b.Tag, VdReplay.Core.Drawing.DrawingTools.Rect)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Need6(second.DrawTool == VdReplay.Core.Drawing.DrawingTools.Rect, "klik w pasku uzbraja narzędzie drugiego wykresu");
            var p = card.Plot; var n0 = second.Drawings.Count;
            var a = new Point(p.ActualWidth * 0.35, p.ActualHeight * 0.3); var z = new Point(p.ActualWidth * 0.7, p.ActualHeight * 0.55);
            p.SimDown(a); p.SimMove(new Point((a.X + z.X) / 2, (a.Y + z.Y) / 2)); p.SimMove(z); p.SimUp(z);
            Need6(second.Drawings.Count == n0 + 1, "prostokąt narysowany na drugim wykresie");
            ws6.SetActivePanel(5);
            Need6(bar.Target is null, "Watchlist aktywna = pasek wyszarzony");
            ws6.SetActive(second);
            Need6(bar.Target == second, "powrót na wykres");
            return s;
        });
    }
}
