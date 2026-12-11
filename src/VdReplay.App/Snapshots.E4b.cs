using System.IO;
using System.Windows;
using System.Windows.Controls;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Zrzuty i pomiary etapu 4b (narzędzia paska Volume Analysis): <c>--snapshots &lt;katalog&gt; --set e4b</c>.</summary>
public static partial class Snapshots
{
    private static readonly long E4bT = UtcSec(2026, 8, 20, 13, 52, 27);   // 09:52 w Nowym Jorku, kursor w środku minuty

    /// <summary>Sesja replaya z jednym wykresem i paskiem VA; <paramref name="cfg"/> ustawia narzędzia, widok ustawiany na T.</summary>
    private static MainShell VaSession(ChartDataService svc, SessionStore store, int? maxDays, string symbol, string iv, Action<ChartSpec> cfg, int visible, double priceSpan, string name)
    {
        var spec = ChartSpec.Of(symbol, iv, "ETH", 0); spec.VaToolbar = true; cfg(spec);
        var st = new ChartLayoutState { Layout = "1", Charts = [spec] };
        var vm = FpSession(svc, store, st, maxDays, E4bT, name);
        var shell = new MainShell { DataContext = vm };
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        foreach (var card in shell.Cards) card.Plot.SetView(E4bT, visible, priceSpan);
        return shell;
    }

    private static FrameworkElement VaSettingsCard(ChartDataService svc, string group, Action<ChartViewModel> cfg)
    {
        var ws = new ChartWorkspace(svc, new AppSettings());
        ws.Active.SetVaToolbar(true); cfg(ws.Active);
        return new System.Windows.Controls.Border { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(1), Child = new VaSettingsView(ws.Active, group) };
    }

    private static void E4bSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var sstore = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4b-" + Guid.NewGuid().ToString("N")[..8]));
        Do("VA-left-right-profile.png", 1600, 900, () => VaSession(svc, sstore, maxDays, "NQ", "1m", c =>
        {
            c.Va = new VaSettings
            {
                Left = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Min30], Field = VaField.Volume },
                Right = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Today], Field = VaField.Volume },
            };
        }, 120, 0, "profile"));
        Do("VA-step-profile.png", 1600, 900, () => VaSession(svc, sstore, maxDays, "NQ", "5m", c =>
        {
            c.Va = new VaSettings();
            c.Va.Steps[0].Enabled = true;                       // #1 Volume 1 Hour
        }, 45, 0, "step"));
        Do("VA-settings-step-profile.png", 804, 486, () => VaSettingsCard(svc, "Step profile #2", vm => vm.Va.Steps[1].Enabled = true));
        Do("VA-quick-step-profile.png", 1600, 900, () => QuickOver(svc, maxDays, sstore, "STEP PROFILE", c => { c.Va = new VaSettings(); c.Va.Steps[0].Enabled = true; }));
        Do("VA-custom-profile.png", 1600, 900, () =>
        {
            var shell = VaSession(svc, sstore, maxDays, "NQ", "1m", c => { }, 150, 0, "custom profile");
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active; var plot = shell.ChartCard.Plot;
            plot.BenchRender();
            if (plot.SimulateClick(5, 300)) throw new InvalidOperationException("klik bez uzbrojenia nie powinien niczego robić");
            vm.ArmDraw("profile");
            if (!plot.SimulateClick(plot.IndexOfTime(E4bT - 75 * 60), 300) || !plot.SimulateClick(plot.IndexOfTime(E4bT - 35 * 60), 300)) throw new InvalidOperationException("dwa kliki nie dodały obiektu");
            if (vm.Va.CustomProfiles.Count != 1 || vm.DrawMode is not null) throw new InvalidOperationException("obiekt: " + vm.Va.CustomProfiles.Count + ", tryb " + vm.DrawMode);
            plot.BenchRender();
            if (!plot.SimulateTrashClick() || vm.Va.CustomProfiles.Count != 0) throw new InvalidOperationException("kosz nie usunął obiektu");   // kosz usuwa
            vm.ArmDraw("profile");
            plot.SimulateClick(plot.IndexOfTime(E4bT - 75 * 60), 300); plot.SimulateClick(plot.IndexOfTime(E4bT - 35 * 60), 300);
            plot.BenchRender();
            var cp = vm.Va.CustomProfiles[0]; var oldTo = cp.ToSec;
            if (!plot.SimulateEdgeDrag(1, plot.IndexOfTime(E4bT - 20 * 60)) || cp.ToSec <= oldTo) throw new InvalidOperationException("przeciągnięcie krawędzi nie zmieniło zakresu");
            vm.Va.CustomProfiles.Add(new CustomProfile { Id = vm.Va.NextId(), FromSec = E4bT - 12 * 60, ToSec = E4bT, Field = VaField.Delta });   // 2. obiekt: delta, do T (kończy się za kursorem — nie widzi przyszłości)
            vm.VaChanged();
            return shell;
        });
        Do("VA-settings-custom-profile.png", 520, 560, () =>
        {
            var ws = new ChartWorkspace(svc, new AppSettings());
            ws.Active.Va.CustomProfiles.Add(new CustomProfile { Id = 1, FromSec = E4bT - 3600, ToSec = E4bT });
            return new Grid { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Children = { new System.Windows.Controls.Border { Style = (Style)Application.Current.FindResource("Card"), Margin = new Thickness(12), VerticalAlignment = VerticalAlignment.Top, Background = (System.Windows.Media.Brush)Application.Current.FindResource("ControlBrush"), BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("LineStrongBrush"), Child = new VaToolSettingsView(ws.Active, "Custom profile #1", quick: true) } } };
        });
        Do("VA-vwap.png", 1600, 900, () => VaSession(svc, sstore, maxDays, "NQ", "1m", c =>
        {
            c.Va = new VaSettings();
            c.Va.Vwaps[0].Enabled = true;                                           // #1: 1 Hour, odchylenia 1x i 2x
            c.Va.Vwaps[1].Enabled = true; c.Va.Vwaps[1].ShowStd = false; c.Va.Vwaps[1].ForwardExtensions = true; c.Va.Vwaps[1].ForwardCount = 2;   // #2: 4 Hours
            c.Va.Vwaps[2].Enabled = true; c.Va.Vwaps[2].ShowStd = false;            // #3: 1 Day
        }, 200, 0, "vwap"));
        Do("VA-settings-vwap.png", 804, 560, () => VaSettingsCard(svc, "VWAP #1", vm => vm.Va.Vwaps[0].Enabled = true));
        Do("VA-quick-vwap.png", 1600, 900, () => QuickOver(svc, maxDays, sstore, "VWAP", c => { c.Va = new VaSettings(); c.Va.Vwaps[0].Enabled = true; }));
        Do("VA-custom-vwap.png", 1600, 900, () =>
        {
            var shell = VaSession(svc, sstore, maxDays, "NQ", "1m", c => { }, 150, 0, "custom vwap");
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active; var plot = shell.ChartCard.Plot;
            plot.BenchRender();
            vm.ArmDraw("vwap");
            if (!plot.SimulateClick(plot.IndexOfTime(E4bT - 70 * 60), 300) || vm.Va.CustomVwaps.Count != 1 || vm.DrawMode is not null) throw new InvalidOperationException("klik nie postawił kotwicy");
            plot.BenchRender();
            if (!plot.SimulateVwapBar("trash") || vm.Va.CustomVwaps.Count != 0) throw new InvalidOperationException("kosz nie usunął VWAP");
            vm.ArmDraw("vwap");
            plot.SimulateClick(plot.IndexOfTime(E4bT - 70 * 60), 300); plot.BenchRender();
            var cv = vm.Va.CustomVwaps[0];
            if (!plot.SimulateVwapBar("custom") || !cv.Custom) throw new InvalidOperationException("tryb Custom nie zadziałał");
            plot.BenchRender();
            var oldR = cv.RightSec;
            if (!plot.SimulateVwapDrag(1, plot.IndexOfTime(E4bT - 25 * 60)) || cv.RightSec == oldR) throw new InvalidOperationException("prawa linia nie przesunęła się");
            plot.BenchRender();
            if (!plot.SimulateVwapBar("anchored") || cv.Custom) throw new InvalidOperationException("tryb Anchored nie zadziałał");
            vm.Va.CustomVwaps.Add(new CustomVwap { Id = vm.Va.NextVwapId(), LeftSec = E4bT - 40 * 60, Custom = true, RightSec = E4bT - 10 * 60 });   // 2. kotwica, tryb Custom
            vm.VaChanged();
            return shell;
        });
        Do("VA-settings-custom-vwap.png", 520, 560, () =>
        {
            var ws = new ChartWorkspace(svc, new AppSettings());
            ws.Active.Va.CustomVwaps.Add(new CustomVwap { Id = 1, LeftSec = E4bT - 3600, Custom = true, RightSec = E4bT - 900 });
            return new Grid { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Children = { new System.Windows.Controls.Border { Style = (Style)Application.Current.FindResource("Card"), Margin = new Thickness(12), VerticalAlignment = VerticalAlignment.Top, Background = (System.Windows.Media.Brush)Application.Current.FindResource("ControlBrush"), BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("LineStrongBrush"), Child = new VaToolSettingsView(ws.Active, "Custom VWAP #1", quick: true) } } };
        });
        Do("VA-ts-empty.png", 1600, 900, () => VaSession(svc, sstore, maxDays, "NQ", "1m", c => { c.Va = new VaSettings(); c.Va.Ts.Enabled = true; }, 60, 0, "ts empty"));
        Do("VA-ts.png", 1600, 900, () =>
        {
            var shell = VaSession(svc, sstore, maxDays, "NQ", "1m", c => { c.Va = new VaSettings(); c.Va.Ts.Enabled = true; }, 60, 0, "ts");
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active; var plot = shell.ChartCard.Plot; var panel = shell.ChartCard.Tape!;
            plot.BenchRender();
            var idx = plot.IndexOfTime(E4bT - 6 * 60);
            if (!plot.SimulateClick(idx, 300, bar: true)) throw new InvalidOperationException("klik w świecę nie wybrał taśmy");
            for (var i = 0; i < 400 && (panel.MessageText.Length > 0); i++) { Thread.Sleep(50); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); }
            var candle = vm.Candles[idx];
            var tape = vm.Tape!.Get(candle.Time, candle.Time + 60, vm.Engine, out _)!;
            if (tape.TotalSize != candle.Volume) throw new InvalidOperationException($"suma Size {tape.TotalSize} != wolumen świecy {candle.Volume}");
            if (!panel.FooterText.Contains("Count: " + tape.Count.ToString("N0").Replace(',', ' ')) || panel.ShownRows != tape.Count) throw new InvalidOperationException("stopka/wiersze: " + panel.FooterText);
            Bench.Add(new { tapeCheck = new { candle = PlTime.Format(candle.Time * 1_000_000L), volume = candle.Volume, sumSize = tape.TotalSize, rows = tape.Count, ticks = tape.TotalTicks } });
            return shell;
        });
        Do("VA-time-statistics.png", 1600, 900, () => VaSession(svc, sstore, maxDays, "NQ", "1m", c =>
        {
            c.Va = new VaSettings(); c.Va.TimeStats.Enabled = true;
            c.Va.TimeStats.Columns = [StatCol.Trades, StatCol.Volume, StatCol.BuyVolume, StatCol.SellVolume, StatCol.Delta, StatCol.DeltaPercent, StatCol.MaxDelta, StatCol.MinDelta, StatCol.CumulativeDelta];
        }, 38, 0, "time stats"));
        Do("VA-time-statistics-wiersz-28.png", 1600, 900, () => VaSession(svc, sstore, maxDays, "NQ", "1m", c =>
        {
            c.Va = new VaSettings(); c.Va.TimeStats.Enabled = true; c.Va.TimeStats.RowHeight = 28;
            c.Va.TimeStats.Columns = [StatCol.Trades, StatCol.BuyTrades, StatCol.Volume, StatCol.BuyVolumePercent, StatCol.Delta, StatCol.DeltaPercent, StatCol.AverageSize, StatCol.MaxOneTradeVolume];
        }, 38, 0, "time stats 28"));
        Do("VA-settings-time-statistics.png", 804, 486, () => VaSettingsCard(svc, "Time statistics", vm => vm.Va.TimeStats.Enabled = true));
        Do("VA-time-histogram.png", 1600, 900, () => VaSession(svc, sstore, maxDays, "NQ", "1m", c => { c.Va = new VaSettings(); c.Va.TimeHist.Enabled = true; c.Va.TimeHist.Field = VaField.Delta; c.Va.TimeHist.HeightPercent = 30; }, 90, 0, "time histogram"));
        Do("VA-settings-time-histogram.png", 804, 486, () => VaSettingsCard(svc, "Time histogram", vm => vm.Va.TimeHist.Enabled = true));
        Do("VA-power-trades.png", 1600, 900, () =>
        {
            var shell = VaSession(svc, sstore, maxDays, "NQ", "1m", c => { c.Va = new VaSettings(); c.Va.Power[0].Enabled = true; c.Va.Power[0].TotalVolume = 2500; c.Va.PowerTable = true; }, 45, 0, "power trades");
            var plot = shell.ChartCard.Plot;
            for (var i = 0; i < 400 && (plot.BenchRender() >= 0) && plot.PowerZones.Count == 0; i++) { Thread.Sleep(50); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); }
            shell.ChartCard.PowerTable!.Refresh();
            if (plot.PowerZones.Count == 0 || shell.ChartCard.PowerTable.ShownRows != Math.Min(300, plot.PowerZones.Count)) throw new InvalidOperationException("brak stref albo tabela nie zgadza się z wykresem: " + plot.PowerZones.Count + "/" + shell.ChartCard.PowerTable.ShownRows);
            Bench.Add(new { powerTrades = new { zones = plot.PowerZones.Count, maxEnd = PlTime.Format(plot.PowerZones.Max(z => z.Z.EndUs)), cursor = PlTime.Format(E4bT * 1_000_000L) } });
            return shell;
        });
        Do("VA-quick-power-trades.png", 1600, 900, () => QuickOver(svc, maxDays, sstore, "BIG TRADES", c => { c.Va = new VaSettings(); c.Va.Power[0].Enabled = true; c.Va.PowerTable = true; }));
        Do("VA-settings-power-trades.png", 804, 560, () => VaSettingsCard(svc, "Big trades #1", vm => vm.Va.Power[0].Enabled = true));
        Do("VA-settings-left-profile.png", 804, 486, () => VaSettingsCard(svc, "Left profile", vm => vm.Va.Left.Enabled = true));
        Do("VA-quick-left-profile.png", 1600, 900, () => QuickOver(svc, maxDays, sstore, "LEFT PROFILE", c => c.Va = new VaSettings { Left = new SideProfileSettings { Enabled = true } }));
        E4bBench(svc, sstore, maxDays);
    }

    /// <summary>Pomiar: 1 wykres z footprintem + Left/Right profile + VWAP + Time statistics przy odtwarzaniu 300×.</summary>
    private static void E4bBench(ChartDataService svc, SessionStore store, int? maxDays)
    {
        try
        {
            var spec = ChartSpec.Of("NQ", "1m", "ETH", 0); spec.VaToolbar = true;
            spec.Footprint = new FootprintSettings { Enabled = true };
            spec.Va = new VaSettings
            {
                Left = new SideProfileSettings { Enabled = true },
                Right = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Min15, VaPeriod.Today] },
            };
            spec.Va.Vwaps[0].Enabled = true; spec.Va.TimeStats.Enabled = true;
            var st = new ChartLayoutState { Layout = "1", Charts = [spec] };
            var vm = FpSession(svc, store, st, maxDays, E4bT, "bench va");
            var shell = new MainShell { DataContext = vm };
            shell.Width = 1600; shell.Height = 900;
            shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
            foreach (var card in shell.Cards) { card.Plot.ForceCells = true; card.Plot.SetView(E4bT, 60); }
            ReplayBench(vm, shell, "replay300x_footprint_LeftRight_VWAP_TimeStats_1chart_60visible");
        }
        catch (Exception ex) { CrashLog.Write("VaBench", ex); }
    }

    /// <summary>Wykres z paskiem i otwartym (narysowanym nad przyciskiem) okienkiem szybkich ustawień narzędzia.</summary>
    private static FrameworkElement QuickOver(ChartDataService svc, int? maxDays, SessionStore store, string tool, Action<ChartSpec> cfg)
    {
        var shell = VaSession(svc, store, maxDays, "NQ", "1m", cfg, 120, 0, "quick " + tool);
        var bar = shell.ChartCard.VaToolbar;
        var card = bar.QuickCard(tool);
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var pt = bar.ButtonOf(tool).TranslatePoint(new Point(0, 0), shell);
        var canvas = new Canvas { IsHitTestVisible = false };
        Canvas.SetLeft(card, Math.Max(4, pt.X)); Canvas.SetTop(card, Math.Max(4, pt.Y - 6 - card.DesiredSize.Height));
        canvas.Children.Add(card);
        return new Grid { Width = 1600, Height = 900, Children = { shell, canvas } };
    }
}
