using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using VdReplay.Core.Stats;

namespace VdReplay.App.Views.Dashboard;

/// <summary>
/// Dashboard (e7g) — ekran startowy i ekran po kliknięciu logo, wg makiety dashboard-v2: baner z Continue / New session / Platform settings,
/// profil tradera z 6 kafelkami, Performance (wszystkie sesje), Activity i płaska lista sesji z wyszukiwarką, filtrami, sortowaniem
/// i rozwijanym raportem sesji. DataContext = <see cref="ShellViewModel"/>; dane z <see cref="SessionLibrary"/> (cache per sesja).
/// </summary>
internal sealed partial class DashboardView : UserControl
{
    private readonly StackPanel _page = new() { Margin = new Thickness(18, 10, 18, 24) };
    private readonly ScrollViewer _scroll;
    private ShellViewModel? _vm;
    private List<SessionEntry> _all = [];
    private TradeStats? _allStats;
    private string _search = "", _filter = "All";
    private string? _expanded;
    private StackPanel? _rows;
    private CancellationTokenSource? _mfeCts;

    /// <summary>Liczenie MFE w tle po pokazaniu (w zrzutach wyłączone).</summary>
    internal bool BackgroundMfe { get; set; } = true;
    /// <summary>Czas ostatniego zbudowania (ms) — pomiar otwarcia dashboardu.</summary>
    internal long LastBuildMs { get; private set; }
    internal static string? WindowsUser { get; set; }

    public DashboardView()
    {
        Background = Ink.B("BackBrush");
        Foreground = Ink.Text;
        FontFamily = Kit.Res<FontFamily>("UiFont");
        FontSize = 13;
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _page };
        Content = _scroll;
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.DashboardShown -= OnShown;
            _vm = DataContext as ShellViewModel;
            if (_vm is not null) { _vm.DashboardShown += OnShown; if (_vm.IsSessionScreen) Refresh(); }
        };
    }

    private void OnShown(bool shown)
    {
        if (shown) Refresh();
        else _mfeCts?.Cancel();
    }

    /// <summary>Sesje do statystyk „all sessions” — bez sesji w blind mode przed końcem (ich daty odsłaniają się po zakończeniu).</summary>
    private List<SessionEntry> Revealed => _all.Where(e => !e.Info.DatesHidden).ToList();

    private double Be => _vm?.Replay.Settings?.StatsBeThreshold ?? 0;

    /// <summary>Wczytuje sesje (z cache) i buduje cały widok.</summary>
    internal void Refresh()
    {
        if (_vm?.Replay.Library is not { } lib) { _page.Children.Clear(); return; }
        var sw = Stopwatch.StartNew();
        lib.Sessions = _vm.Charts.ChartOptions.Sessions;
        _all = lib.Load();
        var tLoad = sw.ElapsedMilliseconds;
        _allStats = lib.StatsOfAll(Revealed, Be);
        var tStats = sw.ElapsedMilliseconds;
        Build(lib);
        LastBuildMs = sw.ElapsedMilliseconds;
        CrashLog.Info($"dashboard: {_all.Count} sessions, {_allStats.Count} trades, {LastBuildMs} ms (load {tLoad}, stats {tStats - tLoad}, view {LastBuildMs - tStats}; {lib.LastLoad})");
        if (BackgroundMfe) StartMfe(lib);
    }

    private void Build(SessionLibrary lib)
    {
        _page.Children.Clear();
        var prof = ProfileStats.Of(_all, DateTime.Now);
        _page.Children.Add(BannerCard());
        var top = Kit.Section("Trader profile"); top.Name = "TourStatsTop";   // nazwy = cele przewodnika (TourSteps.Dashboard)
        _page.Children.Add(top);
        _page.Children.Add(ProfileRow(prof));
        _page.Children.Add(Kit.Section("Performance — all sessions"));
        _page.Children.Add(PerformanceRow(_allStats!));
        _page.Children.Add(Kit.Section("Activity"));
        var act = ActivityRow(prof, _allStats!); act.Name = "TourStatsBottom";
        _page.Children.Add(act);
        var sh = Kit.Section("Sessions — click a row to expand"); sh.Name = "TourSessionsTop";
        _page.Children.Add(sh);
        var sc = SessionsCard(lib); sc.Name = "TourSessionsBottom";
        _page.Children.Add(sc);
    }

    // ───────────────────────── baner ─────────────────────────
    private Border BannerCard()
    {
        var g = Kit.Cols(1, -280);
        var img = new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/baner-dashboard.png")), Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, MaxHeight = 200 };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        g.Children.Add(Kit.At(img, 0));
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 4, 0) };
        var cont = _vm?.ContinueLabel;
        if (cont is not null)
        {
            var b = Kit.Button("Continue: " + cont, "IconPlay", () => _ = _vm!.ContinueAsync(), "PrimaryButton", _vm!.Replay.HasSession ? "Back to the open session" : "Open the last session");
            b.Height = 38; b.Margin = new Thickness(0, 0, 0, 10); b.FontWeight = FontWeights.SemiBold;
            sp.Children.Add(b);
        }
        var n = Kit.Button("New session", "IconPlus", NewSession, tip: "Start a new replay session");
        n.Height = 38; n.Margin = new Thickness(0, 0, 0, 10);
        sp.Children.Add(n);
        var s = Kit.Button("Platform settings", "IconGear", OpenSettings, tip: "Settings (same as the gear on the top bar)");
        s.Height = 38;
        sp.Children.Add(s);
        g.Children.Add(Kit.At(sp, 1));
        // tło karty = tło obrazka (BannerBrush: VD Dark #111214) — bez ciemniejszego prostokąta wokół banera; Light / High contrast = panel
        var card = Kit.Card(g, 14);
        card.Background = Ink.B("BannerBrush");
        return card;
    }

    private void NewSession()
    {
        if (_vm is null) return;
        _vm.Replay.ShowNewSession();
    }

    private void OpenSettings()
    {
        var shell = FindParent<MainShell>(this);
        shell?.Bar.OpenSettings();
    }

    internal static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = VisualTreeHelper.GetParent(d); p is not null; p = VisualTreeHelper.GetParent(p)) if (p is T t) return t;
        return null;
    }

    // ───────────────────────── profil ─────────────────────────
    private Grid ProfileRow(ProfileStats p)
    {
        var g = Kit.Cols(1.25, 1, 1, 1, 1, 1, 1);
        g.Children.Add(Kit.At(ProfileCard(p), 0));
        var est = "≈ ";
        var bt = p.BacktestSec is { } b ? (p.BacktestEstimated ? est : "") + Fmt.Dur(b) : Fmt.Dash;
        string? btTip = p.BacktestSec is null ? "Sessions created before this version have no history of time spent." : p.BacktestEstimated ? "Older sessions count only from their first opening in this version." : null;
        Tile(g, 1, "Time in backtest", bt, $"this month {Fmt.Dur(p.MonthBacktestSec)}",
            (btTip is null ? "" : btTip + "\n") + "Time with a session open and the app active; breaks over 5 minutes without input or playback do not count.");
        Tile(g, 2, "Market time replayed", (p.MarketEstimated ? est : "") + Fmt.Hours(p.MarketSec), $"≈ {Fmt.Int(p.MarketSec / 3600 / 6.5)} RTH sessions",
            "Market open hours the replay cursor moved through (CME hours; rewinding does not count twice)." + (p.MarketEstimated ? "\nOlder sessions: estimated from session start to the cursor." : ""));
        var ticksSub = string.Join(" · ", p.TicksBySymbol.OrderByDescending(kv => kv.Value).Take(3).Select(kv => $"{kv.Key} {Fmt.Count(kv.Value)}"));
        Tile(g, 3, "Ticks replayed", p.TicksSessions > 0 ? Fmt.Count(p.Ticks) : Fmt.Dash, ticksSub.Length > 0 ? ticksSub : "counted from this version on",
            "Ticks the replay went through, per symbol; older sessions have no tick history.");
        Tile(g, 4, "Sessions", Fmt.Int(p.Sessions), $"{p.ActiveSessions} active · {p.Sessions - p.ActiveSessions} finished", "Active = opened in the last 14 days.");
        Tile(g, 5, "Trades", Fmt.Int(p.Trades), p.Sessions > 0 ? "avg " + ((double)p.Trades / p.Sessions).ToString("0.0", CultureInfo.InvariantCulture) + " / session" : "", "Partial closes of one position count as one trade.");
        Tile(g, 6, "Market days", (p.MarketEstimated ? est : "") + Fmt.Int(p.MarketDays), p.FirstDay is { } f && p.LastDay is { } l ? $"{f:yyyy-MM} → {l:yyyy-MM}" : "", "Unique trading days the replay went through.");
        return g;
    }

    private static void Tile(Grid g, int col, string label, string value, string sub, string? tip)
    {
        var sp = new StackPanel();
        sp.Children.Add(Kit.Label(label, 10.5));
        sp.Children.Add(Kit.Big(value, null, 21));
        sp.Children.Add(Kit.Small(sub, null, 10.5));
        sp.Children[1].SetValue(MarginProperty, new Thickness(0, 6, 0, 2));
        var c = Kit.Card(sp, 14, new Thickness(col == 0 ? 0 : 10, 0, 0, 0));
        if (tip is not null) c.ToolTip = tip;
        g.Children.Add(Kit.At(c, col));
    }

    private Border ProfileCard(ProfileStats p)
    {
        var name = _vm?.Replay.Settings?.TraderName is { Length: > 0 } n ? n : WindowsUser ?? Environment.UserName;
        var g = Kit.Cols(0, 1);
        var initial = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
        var av = new Grid { Width = 46, Height = 46, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        av.Children.Add(new Ellipse { Stroke = Ink.Profit, StrokeThickness = 2 });
        av.Children.Add(new TextBlock { Text = initial, FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        g.Children.Add(Kit.At(av, 0));
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var box = new TextBox
        {
            Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(0), MinHeight = 0, ToolTip = "Your name (click to edit)",
        };
        box.LostFocus += (_, _) => SaveName(box.Text);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { SaveName(box.Text); Keyboard.ClearFocus(); } };
        sp.Children.Add(box);
        sp.Children.Add(Kit.Small(p.Since is { } s ? $"Backtesting since {s:MM.yyyy}" : "No sessions yet", Ink.Soft));
        var streak = Kit.Badge($"{p.Streak}-day streak", "AccentColor", Kit.Icon("IconStreak", 12, Ink.Profit));
        streak.Margin = new Thickness(0, 5, 0, 0);
        streak.ToolTip = "Calendar days in a row with backtesting (today or ending yesterday).";
        sp.Children.Add(streak);
        g.Children.Add(Kit.At(sp, 1));
        return Kit.Card(g, 14);
    }

    private void SaveName(string text)
    {
        if (_vm?.Replay.Settings is not { } s) return;
        var t = text.Trim();
        var v = t.Length == 0 || t == Environment.UserName ? null : t;
        if (s.TraderName == v) return;
        s.TraderName = v;
        _vm.Replay.MarkSettingsDirty();
    }

    // ───────────────────────── performance ─────────────────────────
    private Grid PerformanceRow(TradeStats st)
    {
        var g = Kit.Cols(1.15, 2.5, 1.35);
        // pierścień WR
        var rg = Kit.Cols(0, 1);
        Kit.Rows(rg, 2);
        rg.VerticalAlignment = VerticalAlignment.Center;
        var ring = new RingChart { Width = 112, Height = 112, Value = st.WinRate, Center = Fmt.Pct(st.Count > 0 ? st.WinRate : null), Sub = "WIN RATE", Thickness = 12, Margin = new Thickness(0, 0, 14, 0) };
        rg.Children.Add(Kit.At(ring, 0));
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(Kit.Label("Wins / losses / BE"));
        var wl = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 10) };
        wl.Inlines.Add(new System.Windows.Documents.Run(st.Wins.ToString(CultureInfo.InvariantCulture)) { Foreground = Ink.Profit });
        wl.Inlines.Add(new System.Windows.Documents.Run(" / "));
        wl.Inlines.Add(new System.Windows.Documents.Run(st.Losses.ToString(CultureInfo.InvariantCulture)) { Foreground = Ink.Loss });
        wl.Inlines.Add(new System.Windows.Documents.Run(" / " + st.Breakeven.ToString(CultureInfo.InvariantCulture)));
        info.Children.Add(wl);
        info.Children.Add(Kit.Label("Long vs short WR"));
        info.Children.Add(new TextBlock { Text = $"{Fmt.Pct(st.WinRateLong)} · {Fmt.Pct(st.WinRateShort)}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        var deep = Kit.Button("Deep analysis", "IconDeepAnalysis", () => DeepAnalysisWindow.Open(Window.GetWindow(this), null, Revealed, Be, _vm?.Charts.ChartOptions.Sessions), tip: "Deep analysis of all sessions");
        deep.Height = 30; deep.HorizontalAlignment = HorizontalAlignment.Stretch; deep.Margin = new Thickness(0, 14, 0, 0);
        rg.Children.Add(Kit.At(info, 1));
        rg.Children.Add(Kit.At(deep, 0, 1, 2));
        g.Children.Add(Kit.At(Kit.Card(rg, 16), 0));

        // 12 KPI
        var kg = new UniformGrid { Columns = 4, Rows = 3 };
        var props = _all.Where(e => e.Prop is not null).ToList();
        void K(string l, string v, Brush? b = null, string? tip = null) => kg.Children.Add(Kit.Tile(Kit.Kpi(l, v, b, tip: tip)));
        K("Net result", Fmt.R(st.NetR), Ink.Of(st.NetR));
        K("Net P/L", Fmt.Usd(st.NetUsd), Ink.Of(st.NetUsd));
        K("Profit factor", Fmt.Ratio(st.ProfitFactor), null, "Gross profit / gross loss ($).");
        K("Expectancy", Fmt.R(st.ExpectancyR, false), null, "Average R per trade.");
        K("Sharpe ratio", Fmt.Ratio(st.Sharpe), null, SharpeTip);
        K("Sortino ratio", Fmt.Ratio(st.Sortino), null, SortinoTip);
        K("Max drawdown", st.Count > 0 ? Fmt.R(-st.MaxDrawdownR) : Fmt.Dash, st.MaxDrawdownR > 0 ? Ink.Loss : null, $"Peak to trough of the cumulative result: {Fmt.R(-st.MaxDrawdownR)} / {Fmt.Usd(-st.MaxDrawdownUsd)}.");
        K("Avg time in trade", Fmt.Dur(st.AvgDurationSec));
        K("Avg win / loss", $"{Fmt.R(st.AvgWinR, false, false)} / {Fmt.R(st.AvgLossR, false)}");
        K("Best / worst trade", $"{Fmt.R(st.BestR?.R, true, false)} / {Fmt.R(st.WorstR?.R, true)}");
        K("Max win / loss streak", $"{st.MaxWinStreak} / {st.MaxLossStreak}");
        K("Prop challenges", props.Count > 0 ? $"{props.Count(e => e.Prop!.Passed)} passed of {props.Count}" : Fmt.Dash);
        g.Children.Add(Kit.At(Kit.Card(kg, 10, new Thickness(12, 0, 0, 0)), 1));

        // equity + dni
        var eq = new StackPanel();
        eq.Children.Add(Kit.Label("Equity curve (R)"));
        eq.Children.Add(new AreaChart { Height = 120, Values = st.Equity().Select(p => p.R).ToList(), Margin = new Thickness(0, 8, 0, 8) });
        eq.Children.Add(Kit.Label("Days (green = profit)"));
        eq.Children.Add(new DayStrip { Height = 52, Days = LastDays(st, 60), Margin = new Thickness(0, 8, 0, 0), ToolTip = "Last 60 market days: green = profit, red = loss, grey = no trade." });
        g.Children.Add(Kit.At(Kit.Card(eq, 14, new Thickness(12, 0, 0, 0)), 2));
        return g;
    }

    internal const string SharpeTip = "Mean of daily R / standard deviation of daily R. Days with trades only, not annualized.";
    internal const string SortinoTip = "Mean of daily R / downside deviation (losing days only). Days with trades only, not annualized.";

    /// <summary>Ostatnie <paramref name="n"/> dni rynkowych (pon–pt) do dnia ostatniego trade'u: wynik R albo null (bez trade'u).</summary>
    internal static List<double?> LastDays(TradeStats st, int n)
    {
        var res = new List<double?>();
        if (st.Calendar.Count == 0) return Enumerable.Repeat<double?>(null, n).ToList();
        var d = st.Calendar.Keys.Max();
        while (res.Count < n)
        {
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) res.Add(st.Calendar.TryGetValue(d, out var c) ? c.R : null);
            d = d.AddDays(-1);
        }
        res.Reverse();
        return res;
    }

    // ───────────────────────── activity ─────────────────────────
    private Grid ActivityRow(ProfileStats p, TradeStats st)
    {
        var g = Kit.Cols(1, 1, 1);
        var t = new StackPanel();
        t.Children.Add(Kit.Label("Time invested per month (h)"));
        var months = p.BacktestByMonth;
        t.Children.Add(new BarChart
        {
            Height = 150, Margin = new Thickness(0, 10, 0, 0), Signed = false, Values = months.Select(m => m.Sec / 3600).ToList(),
            Labels = months.Select(m => CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(m.Month)[..1]).ToList(),
            Tip = i => $"{CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(months[i].Month)} {months[i].Year}: {Fmt.Dur(months[i].Sec)}",
        });
        g.Children.Add(Kit.At(Kit.Card(t, 14), 0));

        var w = new StackPanel();
        w.Children.Add(Kit.Label("Win rate per month (%) — market time"));
        var mo = st.ByMonth;
        w.Children.Add(new BarChart
        {
            Height = 150, Margin = new Thickness(0, 10, 0, 0), Signed = false, Values = mo.Select(b => b.WinRate * 100).ToList(), Labels = mo.Select(b => b.Name[..1]).ToList(),
            Tip = i => $"{mo[i].Name}: {Fmt.Pct(mo[i].Trades > 0 ? mo[i].WinRate : null)} of {mo[i].Trades} trades",
        });
        g.Children.Add(Kit.At(Kit.Card(w, 14, new Thickness(12, 0, 0, 0)), 1));

        var s = new StackPanel();
        s.Children.Add(Kit.Label("Trades by symbol"));
        var max = Math.Max(1, st.BySymbol.Count > 0 ? st.BySymbol.Max(b => b.Trades) : 1);
        foreach (var b in st.BySymbol.Take(5))
        {
            var row = Kit.Cols(-70, 1, -46);
            row.Margin = new Thickness(0, 7, 0, 0);
            row.Children.Add(Kit.At(Kit.Small(b.Name, Ink.Soft, 12), 0));
            row.Children.Add(Kit.At(new ShareBar { Fraction = (double)b.Trades / max, VerticalAlignment = VerticalAlignment.Center }, 1));
            row.Children.Add(Kit.At(new TextBlock { Text = b.Trades.ToString(CultureInfo.InvariantCulture), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right }, 2));
            s.Children.Add(row);
        }
        if (st.BySymbol.Count == 0) s.Children.Add(Kit.Small("No trades yet", null, 12));
        s.Children.Add(new FrameworkElement { Height = 12 });
        s.Children.Add(Kit.Label("Buy / sell"));
        var longs = st.Count > 0 ? (double)st.Longs / st.Count : 0;
        s.Children.Add(new ShareBar { Fraction = longs, Rest = st.Count > 0 ? Ink.Loss : Ink.B("ControlBrush"), Height = 8, Margin = new Thickness(0, 8, 0, 4) });
        var bs = Kit.Cols(1, 1);
        bs.Children.Add(Kit.At(Kit.Small($"{Fmt.Pct(st.Count > 0 ? longs : null)} buys", Ink.Profit, 10.5), 0));
        var sells = Kit.Small($"{Fmt.Pct(st.Count > 0 ? 1 - longs : null)} sells", Ink.Loss, 10.5);
        sells.HorizontalAlignment = HorizontalAlignment.Right;
        bs.Children.Add(Kit.At(sells, 1));
        s.Children.Add(bs);
        g.Children.Add(Kit.At(Kit.Card(s, 14, new Thickness(12, 0, 0, 0)), 2));
        return g;
    }

    // ───────────────────────── MFE w tle ─────────────────────────
    private void StartMfe(SessionLibrary lib)
    {
        if (_vm?.Replay.ArchiveRoot is not { } arch) return;
        var todo = _all.Where(e => e.Trades.Any(t => t.MfePts is null && t.Risk is > 0)).Select(e => (e.Dir, e.Id, Trades: e.Trades.Where(t => t.Risk is > 0).ToList())).ToList();
        if (todo.Count == 0) return;
        _mfeCts?.Cancel();
        var cts = _mfeCts = new CancellationTokenSource();
        _ = Task.Run(() =>
        {
            var ticks = new ArchiveTicks(arch);
            var changed = false;
            foreach (var (dir, id, trades) in todo)
            {
                if (cts.IsCancellationRequested) break;
                try { if (MfeCalc.Fill(dir, trades, ticks.Day, cts.Token) > 0) changed = true; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CrashLog.Write("MFE " + id, ex); }
            }
            return changed;
        }, cts.Token).ContinueWith(t =>
        {
            if (t.Status == TaskStatus.RanToCompletion && t.Result && !cts.IsCancellationRequested && _vm is { IsSessionScreen: true })
            {
                var off = _scroll.VerticalOffset;
                BackgroundMfe = false;
                try { Refresh(); } finally { BackgroundMfe = true; }
                _scroll.ScrollToVerticalOffset(off);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
