using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Zrzuty i pomiary etapu 4 (footprint, delta, CVD): <c>--snapshots &lt;katalog&gt; --set e4</c>.</summary>
public static partial class Snapshots
{
    private static long UtcSec(int y, int mo, int d, int h, int mi, int s = 0) =>
        (long)(new DateTime(y, mo, d, h, mi, s, DateTimeKind.Utc) - MarketTime.Epoch).TotalSeconds;

    /// <summary>Liczy z góry dni UTC footprintu (zrzut nie czeka na zadania w tle).</summary>
    private static void Warm(ChartDataService svc, Instrument inst, long fromSec, long toSec)
    {
        var store = svc.Footprints(inst);
        for (var t = fromSec / 86400 * 86400; t <= toSec; t += 86400)
        {
            var day = ReplayEngine.UtcDay(t * 1_000_000L);
            if (store.HasDay(day)) Task.Run(() => store.GetDay(day)).GetAwaiter().GetResult();
        }
    }

    private static FrameworkElement FpChart(ChartDataService svc, int? maxDays, string symbol, ChartInterval iv, long endSec, int visible,
                                            FootprintSettings? fp = null, bool delta = false, bool cvd = false, (double, double)? crosshair = null, double priceSpan = 0, bool va = false)
    {
        var st = ChartLayoutState.Single(symbol, iv.Label, "ETH");
        st.Charts[0].Footprint = fp ?? new FootprintSettings { Enabled = true };
        ApplyIndicators(st.Charts[0], delta, cvd);
        st.Charts[0].VaToolbar = va;
        var ws = new ChartWorkspace(svc, new AppSettings { Workspace = st });
        var vm = ws.Active;
        vm.LoadSync(maxDays);
        Warm(svc, vm.Instrument, endSec - (visible + 300L) * iv.Minutes * 60, endSec);
        var shell = new MainShell { DataContext = new ShellViewModel(ws) };
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        shell.ChartCard.Plot.SetView(endSec, visible, priceSpan);
        if (crosshair is { } c) shell.ChartCard.SetFixedCrosshair(c.Item1, c.Item2);
        return shell;
    }

    private static ShellViewModel FpSession(ChartDataService svc, SessionStore store, ChartLayoutState state, int? maxDays, long startSec, string name)
    {
        var settings = new AppSettings { Workspace = state.Clone() };
        var ws = new ChartWorkspace(svc, settings);
        var rv = new ReplayViewModel(ws, svc, store, settings);
        var shell = new ShellViewModel(ws, rv);
        foreach (var inst in state.Charts.Select(c => Instrument.ByUiName(c.Symbol)).Distinct()) Warm(svc, inst, startSec - 86400, startSec);
        var info = store.Create(name, startSec * 1_000_000L, state);
        rv.OpenForSnapshot(info, maxDays);
        return shell;
    }

    private static void E4Snapshots(ChartDataService svc, int? maxDays, string dir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var end = UtcSec(2026, 8, 20, 13, 52, 0);        // 09:52 w Nowym Jorku, po otwarciu RTH
        FootprintSettings Fp(int step = 1) => new() { Enabled = true, CustomStep = step };
        Do("FP-NQ-1m-zoomed.png", 1600, 900, () => FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 9, Fp(), crosshair: (0.62, 0.45), priceSpan: 24));
        Do("FP-NQ-1m-zoomed-out.png", 1600, 900, () => FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 110, Fp()));
        Do("FP-NQ-1m-mid-zoom.png", 1600, 900, () => FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 20, Fp(4), priceSpan: 135));
        Do("FP-ES-5m.png", 1600, 900, () => FpChart(svc, maxDays, "ES", ChartInterval.M5, UtcSec(2026, 8, 20, 14, 30, 0), 10, Fp(2), priceSpan: 30));
        Do("FP-NQ-1m-Delta-CVD.png", 1600, 900, () => FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 40,
            new FootprintSettings { Enabled = false }, delta: true, cvd: true, crosshair: (0.55, 0.3)));
        Do("FP-NQ-1m-Delta-CVD-footprint.png", 1600, 900, () => FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 9, Fp(), delta: true, cvd: true, priceSpan: 15));
        Do("FP-settings.png", 520, 900, () =>
        {
            var ws = new ChartWorkspace(svc, new AppSettings());
            ws.Active.Footprint.Enabled = true;
            var view = new FootprintSettingsView(ws.Active);
            return new Grid
            {
                Background = (Brush)Application.Current.FindResource("BackBrush"),
                Children = { new Border { Style = (Style)Application.Current.FindResource("Card"), Margin = new Thickness(12), VerticalAlignment = VerticalAlignment.Top, Background = (Brush)Application.Current.FindResource("ControlBrush"), BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), Child = view } },
            };
        });

        // sesja 2×2 z footprintem (kursor w środku minuty — świeca w budowie rośnie z ticków do T)
        ChartSpec Spec(string sym, string iv, int slot, int step = 1) { var c = ChartSpec.Of(sym, iv, "ETH", slot); c.Footprint = new FootprintSettings { Enabled = true, CustomStep = step }; return c; }
        var four = new ChartLayoutState { Layout = "4", Active = 0, Charts = [Spec("NQ", "1m", 0, 4), Spec("ES", "5m", 1, 2), Spec("MGC", "1m", 2, 1), Spec("NQ", "5m", 3, 16)] };
        var sstore = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4-" + Guid.NewGuid().ToString("N")[..8]));
        ShellViewModel? vm4 = null; MainShell? shell4 = null;
        Do("FP-2x2-session.png", 1600, 900, () =>
        {
            vm4 = FpSession(svc, sstore, four, maxDays, UtcSec(2026, 8, 20, 13, 52, 27), "NQ ES MGC footprint");
            shell4 = new MainShell { DataContext = vm4 };
            shell4.Width = 1600; shell4.Height = 900;
            shell4.Measure(new Size(1600, 900)); shell4.Arrange(new Rect(0, 0, 1600, 900)); shell4.UpdateLayout();
            var t = UtcSec(2026, 8, 20, 13, 52, 27);
            var vis = new[] { 6, 5, 6, 5 }; var span = new[] { 40.0, 20, 4, 90 }; var k = 0;
            foreach (var card in shell4.Cards) { card.Plot.SetView(t, vis[k % 4], span[k % 4]); k++; }
            return shell4;
        });
        try
        {
            if (vm4 is not null && shell4 is not null)
            {
                foreach (var card in shell4.Cards) { card.Plot.ForceCells = true; card.Plot.SetView(UtcSec(2026, 8, 20, 13, 52, 27), 60); }
                ReplayBench(vm4, shell4, "replay300x_footprint_4charts_60visible");
            }
        }
        catch (Exception ex) { CrashLog.Write("FpBench4", ex); }
        try
        {
            var one0 = new ChartLayoutState { Layout = "1", Charts = [Spec("NQ", "5m", 0)] };
            var vm0 = FpSession(svc, sstore, one0, maxDays, UtcSec(2026, 8, 20, 13, 52, 27), "NQ 5m footprint text");
            var shell0 = new MainShell { DataContext = vm0 };
            shell0.Width = 1600; shell0.Height = 900;
            shell0.Measure(new Size(1600, 900)); shell0.Arrange(new Rect(0, 0, 1600, 900)); shell0.UpdateLayout();
            foreach (var card in shell0.Cards) card.Plot.SetView(UtcSec(2026, 8, 20, 13, 52, 27), 14, 70 * 0.25);
            Array.Clear(CandleChart.ProfTicks); CandleChart.ProfFrames = 0;
            ReplayBench(vm0, shell0, "replay300x_footprint_text_1chart_NQ5m_14visible_70rows");
            var tk = 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, CandleChart.ProfFrames);
            Bench.Add(new { profile_ms_per_frame = new { prepare = Math.Round(CandleChart.ProfTicks[0] * tk, 3), cells = Math.Round(CandleChart.ProfTicks[1] * tk, 3), candlesAndText = Math.Round(CandleChart.ProfTicks[2] * tk, 3) } });
        }
        catch (Exception ex) { CrashLog.Write("FpBenchText", ex); }
        try
        {
            var one = new ChartLayoutState { Layout = "1", Charts = [Spec("NQ", "1m", 0)] };
            var vm1 = FpSession(svc, sstore, one, maxDays, UtcSec(2026, 8, 20, 13, 52, 27), "NQ footprint");
            var shell1 = new MainShell { DataContext = vm1 };
            shell1.Width = 1600; shell1.Height = 900;
            shell1.Measure(new Size(1600, 900)); shell1.Arrange(new Rect(0, 0, 1600, 900)); shell1.UpdateLayout();
            foreach (var card in shell1.Cards) { card.Plot.ForceCells = true; card.Plot.SetView(UtcSec(2026, 8, 20, 13, 52, 27), 60); }
            ReplayBench(vm1, shell1, "replay300x_footprint_1chart_60visible");
        }
        catch (Exception ex) { CrashLog.Write("FpBench1", ex); }
    }

    private static void ApplyIndicators(ChartSpec spec, bool delta, bool cvd) { if (delta || cvd) spec.Indicators = new IndicatorSettings { Delta = delta, Cvd = cvd, CvdMa = cvd }; }
}

public static partial class Snapshots
{
    /// <summary>Zrzuty poprawki etapu 4: dolny pasek Volume Analysis (<c>--set e4va</c>).</summary>
    private static void E4VaSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var end = UtcSec(2026, 8, 20, 13, 52, 0);
        FootprintSettings Fp() => new() { Enabled = true, CustomStep = 1 };
        Do("VA-bar-cluster-on.png", 1600, 900, () => FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 9, Fp(), crosshair: (0.62, 0.45), priceSpan: 24, va: true));
        Do("VA-bar-collapsed.png", 1600, 900, () => FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 9, Fp(), priceSpan: 24, va: false));
        Do("VA-bar-cluster-off.png", 1600, 900, () => FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 40, new FootprintSettings { Enabled = false }, va: true));
        Do("VA-quick-popup.png", 1600, 900, () =>
        {
            var shell = (MainShell)FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 9, Fp(), priceSpan: 24, va: true);
            var bar = shell.ChartCard.VaToolbar;
            var card = bar.QuickCard();
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var pt = bar.ClusterButton.TranslatePoint(new Point(0, 0), shell);
            var canvas = new Canvas { IsHitTestVisible = false };
            Canvas.SetLeft(card, Math.Max(4, pt.X)); Canvas.SetTop(card, Math.Max(4, pt.Y - 6 - card.DesiredSize.Height));
            canvas.Children.Add(card);
            return new Grid { Width = 1600, Height = 900, Children = { shell, canvas } };
        });
        Do("VA-settings-view.png", 804, 486, () => SettingsCard(svc, "View"));
        Do("VA-settings-cluster.png", 804, 486, () => SettingsCard(svc, "Footprint"));
        Do("VA-delta-cvd-legend.png", 1600, 900, () => FpChart(svc, maxDays, "NQ", ChartInterval.M1, end, 40, new FootprintSettings { Enabled = false }, delta: true, cvd: true, crosshair: (0.55, 0.3), va: true));

        ChartSpec Spec(string sym, string iv, int slot, bool va) { var c = ChartSpec.Of(sym, iv, "ETH", slot); c.Footprint = new FootprintSettings { Enabled = true, CustomStep = sym == "NQ" ? 4 : 1 }; c.VaToolbar = va; return c; }
        var four = new ChartLayoutState { Layout = "4", Active = 0, Charts = [Spec("NQ", "1m", 0, true), Spec("ES", "5m", 1, false), Spec("MGC", "1m", 2, false), Spec("NQ", "5m", 3, false)] };
        var sstore = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4va-" + Guid.NewGuid().ToString("N")[..8]));
        Do("VA-2x2-one-bar.png", 1600, 900, () =>
        {
            var vm4 = FpSession(svc, sstore, four, maxDays, UtcSec(2026, 8, 20, 13, 52, 27), "VA 2x2");
            var shell4 = new MainShell { DataContext = vm4 };
            shell4.Width = 1600; shell4.Height = 900;
            shell4.Measure(new Size(1600, 900)); shell4.Arrange(new Rect(0, 0, 1600, 900)); shell4.UpdateLayout();
            var vis = new[] { 6, 5, 6, 5 }; var span = new[] { 40.0, 20, 4, 90 }; var k = 0;
            foreach (var card in shell4.Cards) { card.Plot.SetView(UtcSec(2026, 8, 20, 13, 52, 27), vis[k % 4], span[k % 4]); k++; }
            return shell4;
        });
    }

    private static FrameworkElement SettingsCard(ChartDataService svc, string group)
    {
        var ws = new ChartWorkspace(svc, new AppSettings());
        ws.Active.Footprint.Enabled = true; ws.Active.SetVaToolbar(true);
        return new Border { Background = (Brush)Application.Current.FindResource("BackBrush"), BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(1), Child = new VaSettingsView(ws.Active, group) };
    }
}
