using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>
/// Etap 5c: pomiar przewijania oddalonego wykresu 1m (offscreen: nagranie rysunku + rastrowanie do bitmapy) przy 200 / 2 000 / 20 000 widocznych świec,
/// „czysty” wykres (bez separatorów, poziomów i wolumenu) i domyślne ustawienia; zrzuty oddalonego 1m. <c>--snapshots &lt;katalog&gt; --set e5c</c>.
/// </summary>
public static partial class Snapshots
{
    private static void E5cSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        E5cBench(svc, maxDays, Do);
        E5cZoomShots(svc, maxDays, Do, "01-po");
        E5cDrawShots(svc, maxDays, Do);
        // okno Chart settings → Time separators → SESSION: lista sesji (domyślne Asia 00:00, London 08:00, New York 15:30 PL)
        Do("04-okno-session-lista.png", 804, 640, () => ChartSettingsCard(svc, "Time separators", "SESSION", 640));
    }

    private static void E5cBench(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var ws = new ChartWorkspace(svc, new AppSettings { ChartSymbol = "NQ", ChartInterval = "1m", ChartSession = "ETH" });
        var vm = ws.Active;
        vm.LoadSync(maxDays);
        var shell = new MainShell { DataContext = new ShellViewModel(ws) };
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        var plot = shell.ChartCard.Plot;
        var plotW = plot.ActualWidth - 76;
        var tk = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        var defaults = new ChartOptions();
        foreach (var (name, clean, volume) in new[] { ("czysty", true, false), ("domyslne", false, false), ("domyslne+volume", false, true) })
        {
            var o = vm.Options;
            foreach (var (k, s) in defaults.Separators) o.Separators[k].Enabled = !clean && s.Enabled;
            foreach (var (k, l) in defaults.Levels) o.Levels[k].Enabled = !clean && l.Enabled;
            vm.Indicators.Volume = volume;
            vm.ChartOptionsChanged(); vm.IndicatorsChanged();
            foreach (var visible in new[] { 200, 2000, 20000 })
            {
                plot.BenchZoomPan(3, plotW / visible);   // rozgrzewka (JIT, pamięci podręczne)
                Array.Clear(CandleChart.ToolTicks); CandleChart.ToolFrames = 0;
                var (rec, ras, vis) = plot.BenchZoomPan(30, plotW / visible);
                var f = Math.Max(1, CandleChart.ToolFrames);
                Bench.Add(new
                {
                    zoomPan = name, candles = vm.Candles.Length, visible = vis, recordMs = Math.Round(rec, 2), rasterMs = Math.Round(ras, 2),
                    parts = CandleChart.TP.Names.Select((n, i) => (n, ms: CandleChart.ToolTicks[i] * tk / f)).Where(x => x.ms >= 0.05).ToDictionary(x => x.n, x => Math.Round(x.ms, 2)),
                });
            }
        }
    }
}
