using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.Core.Stats;
using VdReplay.Core.Trading;

namespace VdReplay.App.Views.Dashboard;

/// <summary>
/// Rozwinięty wiersz sesji (wzór 01 + makieta): zakładki Report / Trades / Screenshots &amp; notes / Prop rules, „Open session”.
/// Report: P/L w czasie (All / Day / 1 Hour / 15 Min), kafelki, RR / Ideal RR / Could have been, Expectancy i Profit factor, Winners / Losers, Deep analysis.
/// </summary>
internal sealed class SessionReport : Border
{
    private static readonly Dictionary<string, (int Tab, int Step)> State = [];
    private readonly DashboardView _owner;
    private readonly SessionLibrary _lib;
    private readonly SessionEntry _e;
    private readonly TradeStats _st;
    private readonly ContentControl _body = new();
    private int _tab, _step;

    public SessionReport(DashboardView owner, SessionLibrary lib, SessionEntry e, double be)
    {
        _owner = owner; _lib = lib; _e = e;
        _st = lib.StatsOf(e, be);
        (_tab, _step) = State.GetValueOrDefault(e.Id);
        Padding = new Thickness(36, 6, 10, 18);
        Background = Ink.Alpha("HoverColor", 0.35);
        var sp = new StackPanel();
        sp.Children.Add(TabBar());
        sp.Children.Add(_body);
        Child = sp;
        ShowTab();
    }

    private Grid TabBar()
    {
        var g = Kit.Cols(1, 0);
        g.Margin = new Thickness(0, 8, 0, 10);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        var names = new List<string> { "Report", $"Trades ({_st.Count})", "Screenshots & notes" };
        if (_e.Prop is not null) names.Add("Prop rules");
        var buttons = new List<Button>();
        void Paint() { for (var i = 0; i < buttons.Count; i++) { buttons[i].Background = i == _tab ? Ink.B("ControlBrush") : Brushes.Transparent; buttons[i].Foreground = i == _tab ? Ink.Text : Ink.Soft; } }
        for (var i = 0; i < names.Count; i++)
        {
            var k = i;
            var b = new Button { Content = names[i], Height = 28, MinHeight = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 0), FontWeight = FontWeights.Normal, FontSize = 12.5 };
            b.Click += (_, _) => { _tab = k; Save(); Paint(); ShowTab(); };
            buttons.Add(b); tabs.Children.Add(b);
        }
        if (_tab >= names.Count) _tab = 0;
        Paint();
        g.Children.Add(Kit.At(tabs, 0));
        var open = Kit.Button("Open session", "IconPlay", () => _owner.OpenSession(_e.Id), "GhostButton", "Open this session in the replay");
        open.Width = double.NaN; open.Padding = new Thickness(10, 0, 10, 0);
        g.Children.Add(Kit.At(open, 1));
        return g;
    }

    private void Save() => State[_e.Id] = (_tab, _step);

    /// <summary>Czas wejścia w strefie wykresu; sesja w blind mode — tylko dzień tygodnia i godzina.</summary>
    private string When(long us)
    {
        var t = VdReplay.Core.Charting.MarketTime.ToDisplay(us / 1_000_000);
        return _e.Info.DatesHidden ? VdReplay.Core.Replay.BlindDates.Blind(t, "HH:mm") : t.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Zakładka rozwiniętego wiersza (zrzuty): 0 Report, 1 Trades, 2 Screenshots &amp; notes, 3 Prop rules.</summary>
    internal static void SetTab(string id, int tab) => State[id] = (tab, State.GetValueOrDefault(id).Step);

    private void ShowTab() => _body.Content = _tab switch
    {
        1 => TradesTab(),
        2 => NotesTab(),
        3 => PropTab(),
        _ => ReportTab(),
    };

    // ───────────────────────── Report ─────────────────────────
    private StackPanel ReportTab()
    {
        var st = _st;
        var root = new StackPanel();
        // P/L w czasie
        var pl = new StackPanel();
        var head = Kit.Cols(1, 0);
        head.Children.Add(Kit.At(Kit.Label("Profit and loss — over time"), 0));
        var chart = new AreaChart { Height = 220, Margin = new Thickness(0, 10, 0, 0) };
        void Fill() => chart.Values = st.Equity((EquityStep)_step).Select(p => p.Usd).ToList();
        head.Children.Add(Kit.At(Kit.Segments(["All", "Day", "1 Hour", "15 Min"], _step, k => { _step = k; Save(); Fill(); chart.InvalidateVisual(); }), 1));
        pl.Children.Add(head);
        var tiles = new UniformGrid { Columns = 6, Margin = new Thickness(-4, 10, -4, 0) };
        var pct = _e.StartBalance > 0 ? st.NetUsd / _e.StartBalance : 0;
        tiles.Children.Add(Kit.Tile(Kit.Kpi("Total P/L", $"{Fmt.Usd(st.NetUsd)}  {(pct >= 0 ? "+" : "−")}{Math.Abs(pct * 100).ToString("0.00", CultureInfo.InvariantCulture)}%", Ink.Of(st.NetUsd))));
        tiles.Children.Add(Kit.Tile(Kit.Kpi("Account balance", Fmt.Usd(_e.Balance, false))));
        tiles.Children.Add(Kit.Tile(Kit.Kpi("Win rate", Fmt.Pct(st.Count > 0 ? st.WinRate : null))));
        tiles.Children.Add(Kit.Tile(Kit.Kpi("Total trades", $"{st.Count}  {st.Wins}/{st.Losses}", null, null, 17, "Trades  wins/losses")));
        tiles.Children.Add(Kit.Tile(Kit.Kpi("Breakeven trades", st.Breakeven.ToString(CultureInfo.InvariantCulture))));
        tiles.Children.Add(Kit.Tile(BeBox()));
        pl.Children.Add(tiles);
        Fill();
        pl.Children.Add(chart);
        root.Children.Add(Kit.Card(pl, 14));

        // RR / Ideal RR / Could have been
        var rr = Kit.Cols(1, 1, 1);
        rr.Margin = new Thickness(0, 12, 0, 0);
        var wins = st.Trades.Where((t, i) => st.Outcomes[i] == Outcome.Win && t.R is not null).Select(t => t.R!.Value).ToList();
        var mfe = st.Trades.Where(t => t.MfeR is not null).Select(t => t.MfeR!.Value).ToList();
        rr.Children.Add(Kit.At(PairCard("Average RR", Fmt.R(st.AvgRR, false, false), "Max RR", Fmt.R(st.MaxRR, false, false), wins,
            "Realized R of winning trades: average and maximum."), 0));
        var mfeTip = "MFE: the largest move in your favor between entry and exit, in R (from ticks of the trade).";
        rr.Children.Add(Kit.At(PairCard("Ideal average RR (MFE)", Fmt.R(st.IdealAvgRR, false, false), "Max ideal RR", Fmt.R(st.IdealMaxRR, false, false), mfe,
            st.MfeKnown < st.Count ? mfeTip + $"\nComputed for {st.MfeKnown} of {st.Count} trades (the rest wait for tick data)." : mfeTip, new Thickness(12, 0, 0, 0)), 1));
        rr.Children.Add(Kit.At(PairCard("Could have been profit / BE", st.MfeKnown > 0 ? st.CouldHaveBeen.ToString(CultureInfo.InvariantCulture) : Fmt.Dash,
            "Lost after +1R", st.MfeKnown > 0 ? st.LostAfter1R.ToString(CultureInfo.InvariantCulture) : Fmt.Dash, null,
            $"Losing trades that were at least +{TradeStats.CouldHaveBeenR.ToString("0.0", CultureInfo.InvariantCulture)} R in profit on the way (a stop moved to breakeven there would have saved them); 'Lost after +1R' = losers that were at +1 R or more.",
            new Thickness(12, 0, 0, 0)), 2));
        root.Children.Add(rr);

        // Expectancy & Profit factor
        root.Children.Add(Kit.Heading("Expectancy & Profit factor"));
        var ep = Kit.Cols(1, 1);
        var ex = Kit.Cols(0, 1);
        var exv = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
        exv.Children.Add(Kit.Small("Expectancy"));
        var exl = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) };
        exl.Inlines.Add(new System.Windows.Documents.Run(Fmt.R(st.ExpectancyR)));
        exl.Inlines.Add(new System.Windows.Documents.Run(" · " + Fmt.Usd(st.ExpectancyUsd)) { FontSize = 12.5, Foreground = Ink.Soft });
        exv.Children.Add(exl);
        ex.Children.Add(Kit.At(exv, 0));
        var aw = Math.Abs(st.AvgWinR ?? 0); var al = Math.Abs(st.AvgLossR ?? 0);
        var bar = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new ShareBar { Fraction = aw + al > 0 ? aw / (aw + al) : 0, Rest = aw + al > 0 ? Ink.Loss : Ink.B("ControlBrush"), Height = 8 });
        var lab = Kit.Cols(1, 1);
        lab.Children.Add(Kit.At(Kit.Small("avg win " + Fmt.R(st.AvgWinR), Ink.Profit, 10.5), 0));
        var ll = Kit.Small("avg loss " + Fmt.R(st.AvgLossR), Ink.Loss, 10.5); ll.HorizontalAlignment = HorizontalAlignment.Right;
        lab.Children.Add(Kit.At(ll, 1));
        lab.Margin = new Thickness(0, 4, 0, 0);
        bar.Children.Add(lab);
        ex.Children.Add(Kit.At(bar, 1));
        ep.Children.Add(Kit.At(Kit.Card(ex, 14), 0));
        var pf = Kit.Cols(1, 0);
        var pfv = new StackPanel();
        pfv.Children.Add(Kit.Small("Profit factor"));
        pfv.Children.Add(new TextBlock { Text = Fmt.Ratio(st.ProfitFactor), FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        pf.Children.Add(Kit.At(pfv, 0));
        var gw = st.Trades.Where(t => t.Pnl > 0).Sum(t => t.Pnl); var gl = -st.Trades.Where(t => t.Pnl < 0).Sum(t => t.Pnl);
        var share = gw + gl > 0 ? gw / (gw + gl) : 0;
        pf.Children.Add(Kit.At(new RingChart { Width = 58, Height = 58, Value = share, Thickness = 6, Center = Fmt.Pct(gw + gl > 0 ? share : null), CenterSize = 11.5, ToolTip = "Share of gross profit in gross profit + gross loss ($)." }, 1));
        ep.Children.Add(Kit.At(Kit.Card(pf, 14, new Thickness(12, 0, 0, 0)), 1));
        root.Children.Add(ep);

        // Winners / Losers
        root.Children.Add(Kit.Heading("Winners and losers"));
        var wl = Kit.Cols(1, 1);
        wl.Children.Add(Kit.At(Side("Winners", "AccentColor", [
            ("Total winners", st.Wins.ToString(CultureInfo.InvariantCulture)),
            ("Best win", st.BestR is { } b && b.R > 0 ? $"{Fmt.R(b.R)} · {Fmt.Usd(b.Pnl)}" : Fmt.Dash),
            ("Average win", Fmt.R(st.AvgWinR)),
            ("Average duration", Fmt.Dur(st.AvgWinDurationSec)),
            ("Max consecutive wins", st.MaxWinStreak.ToString(CultureInfo.InvariantCulture)),
            ("Avg consecutive wins", st.AvgWinStreak is { } a ? a.ToString("0.0", CultureInfo.InvariantCulture) : Fmt.Dash),
        ], new Thickness(0)), 0));
        wl.Children.Add(Kit.At(Side("Losers", "LossColor", [
            ("Total losers", st.Losses.ToString(CultureInfo.InvariantCulture)),
            ("Worst loss", st.WorstR is { } w && w.R < 0 ? $"{Fmt.R(w.R)} · {Fmt.Usd(w.Pnl)}" : Fmt.Dash),
            ("Average loss", Fmt.R(st.AvgLossR)),
            ("Average duration", Fmt.Dur(st.AvgLossDurationSec)),
            ("Max consecutive losses", st.MaxLossStreak.ToString(CultureInfo.InvariantCulture)),
            ("Avg consecutive losses", st.AvgLossStreak is { } c ? c.ToString("0.0", CultureInfo.InvariantCulture) : Fmt.Dash),
        ], new Thickness(12, 0, 0, 0)), 1));
        root.Children.Add(wl);

        var deep = Kit.Button("Deep analysis", "IconDeepAnalysis", () => DeepAnalysisWindow.Open(Window.GetWindow(this), _e, [_e], _st.BeThresholdR, _owner.MarketSessions), "PrimaryButton", "Calendar, time, day, side and session breakdowns");
        deep.Height = 36; deep.Width = 170; deep.Margin = new Thickness(0, 16, 0, 0); deep.HorizontalAlignment = HorizontalAlignment.Center;
        if (_e.Info.DatesHidden) { deep.IsEnabled = false; deep.ToolTip = "Blind mode: the calendar would show the dates - available when the session ends"; ToolTipService.SetShowOnDisabled(deep, true); }
        root.Children.Add(deep);
        return root;
    }

    private StackPanel BeBox()
    {
        var sp = new StackPanel { ToolTip = "Trades with |R| at or below this threshold count as breakeven. Applies to all statistics." };
        sp.Children.Add(new TextBlock { Text = "Breakeven threshold", Foreground = Ink.Muted, FontSize = 11 });
        var row = Kit.Cols(1, 0);
        row.Margin = new Thickness(0, 3, 0, 0);
        var box = new TextBox { Text = _st.BeThresholdR.ToString("0.##", CultureInfo.InvariantCulture) + " R", Height = 26, MinHeight = 26, Padding = new Thickness(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
        row.Children.Add(Kit.At(box, 0));
        var apply = new Button { Content = "Apply", Height = 26, MinHeight = 26, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0) };
        apply.Click += (_, _) =>
        {
            var t = box.Text.Replace("R", "", StringComparison.OrdinalIgnoreCase).Replace(',', '.').Trim();
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0) _owner.ApplyBe(v);
            else box.Text = _st.BeThresholdR.ToString("0.##", CultureInfo.InvariantCulture) + " R";
        };
        row.Children.Add(Kit.At(apply, 1));
        sp.Children.Add(row);
        return sp;
    }

    private static Border PairCard(string l1, string v1, string l2, string v2, List<double>? series, string tip, Thickness? m = null)
    {
        var g = Kit.Cols(1, 0);
        Kit.Rows(g, 2);
        var a = new StackPanel(); a.Children.Add(Kit.Small(l1)); a.Children.Add(new TextBlock { Text = v1, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        var b = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var bl = Kit.Small(l2); bl.HorizontalAlignment = HorizontalAlignment.Right;
        b.Children.Add(bl); b.Children.Add(new TextBlock { Text = v2, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Right });
        g.Children.Add(Kit.At(a, 0)); g.Children.Add(Kit.At(b, 1));
        if (series is { Count: > 1 }) g.Children.Add(Kit.At(new AreaChart { Values = series, Height = 46, Grid = false, Margin = new Thickness(0, 10, 0, 0) }, 0, 1, 2));
        else g.Children.Add(Kit.At(new FrameworkElement { Height = 46 }, 0, 1, 2));
        var c = Kit.Card(g, 14, m);
        c.ToolTip = tip;
        return c;
    }

    private static Border Side(string title, string colorKey, (string, string)[] rows, Thickness m)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5, Margin = new Thickness(0, 0, 0, 4) });
        foreach (var (k, v) in rows)
        {
            var r = Kit.Cols(1, 0);
            r.Margin = new Thickness(0, 4, 0, 0);
            r.Children.Add(Kit.At(Kit.Small(k, Ink.Soft, 12), 0));
            r.Children.Add(Kit.At(new TextBlock { Text = v, FontWeight = FontWeights.SemiBold, FontSize = 12.5 }, 1));
            sp.Children.Add(r);
        }
        return new Border
        {
            Background = Ink.B("PanelBrush"), BorderBrush = Ink.Alpha(colorKey, 0.7), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12), Margin = m, Child = sp,
        };
    }

    // ───────────────────────── Trades ─────────────────────────
    private Border TradesTab()
    {
        var cols = new double[] { -36, 1.3, 0.6, 0.6, 0.5, 0.8, 0.8, 0.6, 0.8, 0.7, 0.6, 2 };
        string[] heads = ["#", "Opened", "Symbol", "Side", "Qty", "Entry", "Exit", "R", "P/L", "Duration", "MFE", "Note"];
        var sp = new StackPanel();
        var h = Kit.Cols(cols);
        for (var i = 0; i < heads.Length; i++) h.Children.Add(Kit.At(Kit.Label(heads[i]), i));
        sp.Children.Add(h);
        var rows = _e.Export?.Trades ?? [];
        var mfe = _st.Trades.ToDictionary(t => t.Id, t => t.MfeR);
        var n = 0;
        foreach (var t in rows.OrderBy(r => r.EntryUs))
        {
            var g = Kit.Cols(cols);
            g.Margin = new Thickness(0, 6, 0, 0);
            void C(int c, string s, Brush? b = null) => g.Children.Add(Kit.At(new TextBlock { Text = s, FontSize = 12, Foreground = b ?? Ink.Text, TextTrimming = TextTrimming.CharacterEllipsis }, c));
            C(0, (++n).ToString(CultureInfo.InvariantCulture), Ink.Muted);
            C(1, When(t.EntryUs));
            C(2, t.Symbol);
            C(3, t.Side == "short" ? "Sell" : "Buy", t.Side == "short" ? Ink.Loss : Ink.Profit);
            C(4, t.Qty.ToString(CultureInfo.InvariantCulture));
            C(5, t.Entry.ToString("0.00", CultureInfo.InvariantCulture));
            C(6, t.Exit.ToString("0.00", CultureInfo.InvariantCulture));
            C(7, Fmt.R(t.R, true, false), t.R is { } r ? Ink.Of(r) : Ink.Muted);
            C(8, Fmt.Usd(t.Pnl), Ink.Of(t.Pnl));
            C(9, Fmt.Dur(t.DurationSec));
            C(10, mfe.GetValueOrDefault(string.IsNullOrEmpty(t.TradeId) ? t.Id : t.TradeId) is { } m ? Fmt.R(m, false, false) : Fmt.Dash, Ink.Soft);
            C(11, t.Note.Replace('\n', ' '), Ink.Soft);
            sp.Children.Add(g);
        }
        if (n == 0) sp.Children.Add(Kit.Small("No closed trades in this session.", null, 12.5));
        sp.Children.Add(Kit.Small($"Times in the chart time zone ({VdReplay.Core.Charting.MarketTime.DisplayLabel}). One row per close; partial closes of one position are separate rows.", null, 10.5));
        ((FrameworkElement)sp.Children[^1]).Margin = new Thickness(0, 10, 0, 0);
        return Kit.Card(sp, 14);
    }

    // ───────────────────────── Screenshots & notes ─────────────────────────
    private Border NotesTab()
    {
        var sp = new StackPanel();
        var ex = _e.Export;
        sp.Children.Add(Kit.Label("Session note"));
        sp.Children.Add(new TextBlock { Text = ex?.Session.Note is { Length: > 0 } sn ? sn : "No session note.", TextWrapping = TextWrapping.Wrap, Foreground = ex?.Session.Note is { Length: > 0 } ? Ink.Text : Ink.Muted, Margin = new Thickness(0, 4, 0, 10) });
        if (ex is not null) AddShots(sp, ex.Session.Shots, "Session");
        var any = false;
        foreach (var g in (ex?.Trades ?? []).GroupBy(t => string.IsNullOrEmpty(t.TradeId) ? t.Id : t.TradeId))
        {
            var note = g.Select(t => t.Note).FirstOrDefault(s => s.Length > 0) ?? "";
            var shots = g.SelectMany(t => t.Shots).GroupBy(s => s.File).Select(x => x.First()).ToList();
            if (note.Length == 0 && shots.Count == 0) continue;
            any = true;
            var f = g.First();
            sp.Children.Add(new TextBlock
            {
                Text = $"{(f.Side == "short" ? "Sell" : "Buy")} {f.Symbol} · {When(f.EntryUs)} · {Fmt.R(g.Where(t => t.R is not null).Sum(t => t.R))}",
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 2),
            });
            if (note.Length > 0) sp.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Foreground = Ink.Soft });
            AddShots(sp, shots, "Trade");
        }
        if (!any) sp.Children.Add(Kit.Small("No trade notes or screenshots yet.", null, 12.5));
        return Kit.Card(sp, 14);
    }

    private void AddShots(StackPanel sp, List<ShotRef> shots, string what)
    {
        if (shots.Count == 0) return;
        var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var paths = shots.Select(s => Path.Combine(_e.Dir, s.File)).ToList();
        var caps = shots.Select(s => $"{what} · {s.Kind} · {s.Pl}").ToList();
        for (var i = 0; i < paths.Count; i++)
        {
            var k = i;
            if (!File.Exists(paths[i])) continue;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit(); bmp.UriSource = new Uri(paths[i]); bmp.DecodePixelWidth = 220; bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.EndInit(); bmp.Freeze();
                var img = new Image { Source = bmp, Width = 200, Stretch = Stretch.Uniform, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = caps[i] };
                var b = new Border { Child = img, Margin = new Thickness(0, 0, 8, 8), BorderBrush = Ink.LineStrong, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
                img.MouseLeftButtonUp += (_, _) => ShotPreview.Show(b, paths, caps, k);
                wrap.Children.Add(b);
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException) { CrashLog.Write("Dashboard shot", ex); }
        }
        sp.Children.Add(wrap);
    }

    // ───────────────────────── Prop rules ─────────────────────────
    private Border PropTab()
    {
        var sp = new StackPanel();
        if (_e.Prop is not { } p) { sp.Children.Add(Kit.Small("Prop mode is off in this session.", null, 12.5)); return Kit.Card(sp, 14); }
        var r = p.Rules;
        var head = Kit.Cols(0, 1);
        head.Children.Add(Kit.At(Kit.Badge(_e.PropLabel ?? "", p.Passed ? "AccentColor" : p.Failed ? "LossColor" : "WarnColor"), 0));
        head.Children.Add(Kit.At(Kit.Small($"  Profit {Fmt.Usd(p.Profit)} · {p.TradingDays} trading days" + (p.ToMaxLoss is { } m ? $" · {Fmt.Usd(m, false)} to max loss" : ""), Ink.Soft, 12), 1));
        sp.Children.Add(head);
        string M(double? v) => v is { } x ? Fmt.Usd(x, false) : "no limit";
        (string, string)[] rows =
        [
            ("Account size", M(r.AccountSize)), ("Profit target", M(r.ProfitTarget)), ("Max loss", M(r.MaxLoss)), ("Drawdown", System.Text.RegularExpressions.Regex.Replace(r.Drawdown.ToString(), "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant()),
            ("Daily loss limit", M(r.DailyLossLimit)), ("Consistency", r.ConsistencyPercent is { } c ? c.ToString("0", CultureInfo.InvariantCulture) + "% best day" : "no limit"),
            ("Min trading days", r.MinTradingDays?.ToString(CultureInfo.InvariantCulture) ?? "no limit"),
            ("Max contracts", $"{r.MaxMini?.ToString(CultureInfo.InvariantCulture) ?? "—"} mini / {r.MaxMicro?.ToString(CultureInfo.InvariantCulture) ?? "—"} micro"),
            ("Trading hours", r.HasHours ? $"{r.HoursFrom:HH\\:mm}–{r.HoursTo:HH\\:mm} NY" : "any"), ("No overnight", r.NoOvernight ? "yes" : "no"),
        ];
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (k, v) in rows)
        {
            var g = Kit.Cols(1, 1);
            g.Margin = new Thickness(0, 3, 24, 3);
            g.Children.Add(Kit.At(Kit.Small(k, Ink.Soft, 12), 0));
            g.Children.Add(Kit.At(new TextBlock { Text = v, FontWeight = FontWeights.SemiBold, FontSize = 12.5 }, 1));
            grid.Children.Add(g);
        }
        sp.Children.Add(grid);
        return Kit.Card(sp, 14);
    }
}
