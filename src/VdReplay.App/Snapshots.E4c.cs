using System.IO;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4c (wygląd analizy wolumenu): <c>--snapshots &lt;katalog&gt; --set e4c</c>. Wszystkie narzędzia w jednym kadrze: NQ, sesja replaya na tym samym T.</summary>
public static partial class Snapshots
{
    private static void SettingsSnapshots(ChartDataService svc, int? maxDays, SessionStore st, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var quick = new[] { "FOOTPRINT", "STEP PROFILE", "LEFT PROFILE", "RIGHT PROFILE", "TIME STATISTICS", "TIME HISTOGRAM", "VWAP", "BIG TRADES" };
        foreach (var tool in quick)
        {
            Do("S1-quick-" + tool.Replace(' ', '-') + ".png", 480, 720, () =>
            {
                var shell = VaSession(svc, st, maxDays, "NQ", "1m", c =>
                {
                    c.Footprint = new FootprintSettings { Enabled = tool == "FOOTPRINT" };
                    c.Va = new VaSettings(); c.Va.Steps[0].Enabled = true; c.Va.Vwaps[0].Enabled = true; c.Va.Power[0].Enabled = true;
                    c.Va.Left.Enabled = true; c.Va.Right.Enabled = tool == "RIGHT PROFILE"; c.Va.TimeStats.Enabled = true; c.Va.TimeHist.Enabled = true;
                }, 60, 0, "quick " + tool);
                var card = shell.ChartCard.VaToolbar.QuickCard(tool);
                card.HorizontalAlignment = HorizontalAlignment.Left; card.VerticalAlignment = VerticalAlignment.Top; card.Margin = new Thickness(12);
                return new System.Windows.Controls.Grid { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Children = { card } };
            });
        }
        foreach (var g in new[] { "View", "Footprint", "Step profile #1", "Left profile", "Time statistics", "Time histogram", "VWAP #1", "Big trades #1" })
            Do("S2-window-" + g.Replace(' ', '-').Replace("#", "") + ".png", 804, 520, () => VaSettingsCard(svc, g, vm => { vm.Va.Steps[0].Enabled = true; vm.Va.Vwaps[0].Enabled = true; vm.Va.Power[0].Enabled = true; }));
        foreach (var w in new[] { 760, 1000 })
            Do("S3-toolbar-" + w + ".png", w, 80, () =>
            {
                var ws = new ChartWorkspace(svc, new Core.Settings.AppSettings());
                ws.Active.SetVaToolbar(true); ws.Active.Va.Left.Enabled = true; ws.Active.Va.Vwaps[0].Enabled = true;
                var bar = new VaToolbarView { DataContext = ws.Active, VerticalAlignment = VerticalAlignment.Top };
                return new System.Windows.Controls.Grid { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Children = { bar } };
            });
    }

    private static FootprintSettings Fp4c(int step) => new() { Enabled = true, CustomStep = step };

    private static void E4cSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> doAll)
    {
        // VDR_ONLY=01,02 — tylko wybrane zrzuty (szybka iteracja wyglądu); pomiar tylko z „bench”
        var only = Environment.GetEnvironmentVariable("VDR_ONLY")?.Split(',', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } sel ? sel : null;
        void Do(string file, int w, int h, Func<FrameworkElement> b) { if (only is null || only.Any(o => file.StartsWith(o, StringComparison.Ordinal))) doAll(file, w, h, b); }
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4c-" + Guid.NewGuid().ToString("N")[..8]));
        MainShell S(string iv, Action<ChartSpec> cfg, int visible, double span, string name) => VaSession(svc, st, maxDays, "NQ", iv, cfg, visible, span, name);

        // footprint
        Do("01-FP-1m-zoom.png", 1600, 900, () => S("1m", c => c.Footprint = Fp4c(1), 9, 24, "fp 1m zoom"));
        Do("01b-FP-1m-zoom-text.png", 1600, 900, () => S("1m", c => c.Footprint = Fp4c(1), 7, 14, "fp 1m text"));
        Do("02-FP-1m-step4.png", 1600, 900, () => S("1m", c => c.Footprint = Fp4c(4), 20, 0, "fp 1m step4"));
        Do("03-FP-5m.png", 1600, 900, () => S("5m", c => c.Footprint = Fp4c(8), 7, 0, "fp 5m"));
        Do("04-FP-Delta-CVD.png", 1600, 900, () => S("1m", c => { c.Footprint = Fp4c(2); c.Indicators = new IndicatorSettings { Delta = true, Cvd = true, CvdMa = true }; }, 12, 50, "fp delta cvd"));
        // profile
        Do("05-Profile-left-right.png", 1600, 900, () => S("1m", c => c.Va = new VaSettings
        {
            Left = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Min30], Field = VaField.Volume },
            Right = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Today], Field = VaField.Volume },
        }, 120, 0, "profile lr"));
        Do("06-Profile-step-5m.png", 1600, 900, () => S("5m", c => { c.Va = new VaSettings(); c.Va.Steps[0].Enabled = true; }, 45, 0, "step"));
        Do("07-Profile-custom.png", 1600, 900, () =>
        {
            var shell = S("1m", c => { }, 150, 0, "custom profile");
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
            vm.Va.CustomProfiles.Add(new CustomProfile { Id = vm.Va.NextId(), FromSec = E4bT - 75 * 60, ToSec = E4bT - 20 * 60 });
            vm.Va.CustomProfiles.Add(new CustomProfile { Id = vm.Va.NextId(), FromSec = E4bT - 12 * 60, ToSec = E4bT, Field = VaField.Delta });
            vm.VaChanged();
            return shell;
        });
        // VWAP
        Do("08-VWAP.png", 1600, 900, () => S("1m", c =>
        {
            c.Va = new VaSettings();
            c.Va.Vwaps[0].Enabled = true;
            c.Va.Vwaps[1].Enabled = true; c.Va.Vwaps[1].ShowStd = false; c.Va.Vwaps[1].ForwardExtensions = true; c.Va.Vwaps[1].ForwardCount = 2;
            c.Va.Vwaps[2].Enabled = true; c.Va.Vwaps[2].ShowStd = false;
        }, 200, 0, "vwap"));
        Do("09-VWAP-custom.png", 1600, 900, () =>
        {
            var shell = S("1m", c => { }, 150, 0, "custom vwap");
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
            vm.Va.CustomVwaps.Add(new CustomVwap { Id = vm.Va.NextVwapId(), LeftSec = E4bT - 70 * 60 });
            vm.Va.CustomVwaps.Add(new CustomVwap { Id = vm.Va.NextVwapId(), LeftSec = E4bT - 40 * 60, Custom = true, RightSec = E4bT - 10 * 60 });
            vm.VaChanged();
            return shell;
        });
        // statystyki i histogram
        Do("10-Time-statistics.png", 1600, 900, () => S("1m", c =>
        {
            c.Va = new VaSettings(); c.Va.TimeStats.Enabled = true;
            c.Va.TimeStats.Columns = [StatCol.Trades, StatCol.Volume, StatCol.BuyVolume, StatCol.SellVolume, StatCol.Delta, StatCol.DeltaPercent, StatCol.MaxDelta, StatCol.MinDelta, StatCol.CumulativeDelta];
        }, 38, 0, "time stats"));
        Do("11-Time-histogram.png", 1600, 900, () => S("1m", c => { c.Va = new VaSettings(); c.Va.TimeHist.Enabled = true; c.Va.TimeHist.Field = VaField.Delta; c.Va.TimeHist.HeightPercent = 30; }, 90, 0, "time histogram"));
        // T&S
        Do("12-TS.png", 1600, 900, () =>
        {
            var shell = S("1m", c => { c.Va = new VaSettings(); c.Va.Ts.Enabled = true; }, 60, 0, "ts");
            var plot = shell.ChartCard.Plot; var panel = shell.ChartCard.Tape!;
            plot.BenchRender();
            plot.SimulateClick(plot.IndexOfTime(E4bT - 6 * 60), 300, bar: true);
            for (var i = 0; i < 400 && panel.MessageText.Length > 0; i++) { Thread.Sleep(50); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); }
            return shell;
        });
        // Big trades
        Do("13-Power-trades.png", 1600, 900, () =>
        {
            var shell = S("1m", c => { c.Va = new VaSettings(); c.Va.Power[0].Enabled = true; c.Va.Power[0].TotalVolume = 2500; c.Va.PowerTable = true; }, 45, 0, "power trades");
            var plot = shell.ChartCard.Plot;
            for (var i = 0; i < 400 && plot.BenchRender() >= 0 && plot.PowerZones.Count == 0; i++) { Thread.Sleep(50); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); }
            shell.ChartCard.PowerTable!.Refresh();
            return shell;
        });
        // okienka szybkich ustawień, okno zębatka i pasek przy wąskiej karcie (ustawienia: osobna seria „S…”)
        SettingsSnapshots(svc, maxDays, st, Do);
        if (only is null || only.Contains("bench"))
        {
            Array.Clear(CandleChart.ProfTicks); CandleChart.ProfFrames = 0;
            E4bBench(svc, st, maxDays);
            var tk = 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, CandleChart.ProfFrames);
            Bench.Add(new { profile_ms_per_frame = new { prepareFootprint = Math.Round(CandleChart.ProfTicks[0] * tk, 3), cellsAndProfiles = Math.Round(CandleChart.ProfTicks[1] * tk, 3), candlesTextVwap = Math.Round(CandleChart.ProfTicks[2] * tk, 3), vaBack = Math.Round(CandleChart.ProfTicks[3] * tk, 3), timeStats = Math.Round(CandleChart.ProfTicks[4] * tk, 3), legend = Math.Round(CandleChart.ProfTicks[5] * tk, 3) } });
        }
    }
}
