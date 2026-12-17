using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Narzędzie diagnostyczne (--autoplay SYM SPEED SECONDS): w prawdziwym oknie tworzy sesję, odtwarza ją z zadaną prędkością,
/// mierzy czas klatki i pamięć, zapisuje wynik do Logs/perf.log i zamyka okno. Używane do odbioru etapu, nie przez użytkownika.
/// </summary>
internal static partial class Autoplay
{
    private delegate void CheckFn(string what, bool ok, string extra = "");

    /// <summary>Przejście przez cały obieg sesji na prawdziwym oknie (komendy jak z przycisków): wynik jako linie OK/FAIL w perf.log.</summary>
    public static async Task VerifyAsync(Window window, ShellViewModel vm, string symbol)
    {
        var rv = vm.Replay;   // wykres aktywny czytamy za każdym razem: otwarcie sesji tworzy wykresy od nowa
        var inst = Instrument.ByUiName(symbol);
        var waited = Stopwatch.StartNew();
        while (vm.Chart.M1.Length == 0 && waited.Elapsed < TimeSpan.FromMinutes(20)) await Task.Delay(200);
        var lastSec = vm.Chart.M1[^1].Time;
        var day = PlTime.ToLocal(lastSec * 1_000_000L).Date.AddDays(-10);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) day = day.AddDays(1);
        PlTime.TryParse(day.ToString("yyyy-MM-dd"), "15:25", out var startUs, out _);
        var fails = 0;
        void Check(string what, bool ok, string extra = "")
        {
            if (!ok) fails++;
            CrashLog.Info($"VERIFY {(ok ? "OK  " : "FAIL")} {what} {extra}");
        }
        async Task Until(Func<bool> cond, int ms = 20000) { var sw = Stopwatch.StartNew(); while (!cond() && sw.ElapsedMilliseconds < ms) await Task.Delay(20); }
        var store = new SessionStore(((MainWindow)window).DataDir);

        await rv.CreateAndOpenAsync("verify", inst.UiName, startUs);
        Check("session opens", rv.HasSession && rv.Engine is not null, rv.SessionTitle);
        Check("cursor starts at chosen start", rv.Engine!.CursorUs == startUs, $"{PlTime.Format(rv.Engine.CursorUs)}");
        Check("title shows session name", rv.SessionTitle == "verify");

        var c0 = rv.Engine.CursorUs;
        rv.StepTickCommand.Execute(null); await Until(() => rv.Engine.CursorUs > c0 && !rv.IsBusy, 3000);
        Check("step tick moves forward", rv.Engine.CursorUs > c0, $"+{(rv.Engine.CursorUs - c0) / 1000.0:F1} ms");
        var n0 = rv.Engine.Count; c0 = rv.Engine.CursorUs;
        rv.StepCandleCommand.Execute(null); await Until(() => rv.Engine.CursorUs > c0 && !rv.IsBusy, 3000);
        Check("step candle starts a new candle", rv.Engine.Count == n0 + 1, $"{n0} -> {rv.Engine.Count}");

        Check("space plays", rv.HandleKey(System.Windows.Input.Key.Space, System.Windows.Input.ModifierKeys.None) && rv.IsPlaying);
        await Task.Delay(1500);
        Check("space pauses", rv.HandleKey(System.Windows.Input.Key.Space, System.Windows.Input.ModifierKeys.None) && !rv.IsPlaying);
        Check("playing advanced time (10x)", rv.Engine.CursorUs - c0 > 5_000_000, $"{(rv.Engine.CursorUs - c0) / 1e6:F1} s market in 1.5 s");

        Check("add custom interval 90m", vm.Chart.AddCustomInterval("90m") is null);
        await Until(() => vm.Chart.Interval.Label == "90m" && !vm.Chart.IsRebuilding, 20000);
        Check("chart shows 90m candles to cursor", vm.Chart.Interval.Label == "90m" && vm.Chart.CandleCount > 0 && vm.Chart.Engine!.Interval.Label == "90m", $"{vm.Chart.CandleCount} candles");
        Check("custom chip exists", vm.Chart.Intervals.Any(c => c.IsCustom && c.Label == "90m"));
        Check("bad interval rejected", vm.Chart.AddCustomInterval("7x") is not null);
        Check("interval saved in session file", store.Load(rv.Active!.Id)?.Interval == "90m");

        c0 = rv.Engine.CursorUs;
        rv.JumpCommand.Execute("15m"); await Until(() => rv.Engine.CursorUs > c0 && !rv.IsBusy, 5000);
        Check("jump +15 min", rv.Engine.CursorUs == c0 + 900_000_000L, PlTime.Format(rv.Engine.CursorUs));
        c0 = rv.Engine.CursorUs;
        rv.JumpCommand.Execute("rth"); await Until(() => rv.Engine.CursorUs > c0 && !rv.IsBusy, 15000);
        Check("jump to next RTH open", rv.Engine.CursorUs > c0 && !rv.IsPlaying, PlTime.Format(rv.Engine.CursorUs));
        c0 = rv.Engine.CursorUs;
        rv.JumpCommand.Execute("day"); await Until(() => rv.Engine.CursorUs > c0 && !rv.IsBusy, 15000);
        Check("jump to next day 18:00 NY", rv.Engine.CursorUs > c0, PlTime.Format(rv.Engine.CursorUs));
        c0 = rv.Engine.CursorUs;
        await rv.JumpToAsync(c0 - 3_600_000_000L);
        await Until(() => !rv.IsBusy, 3000);
        Check("jump back refused", rv.Engine.CursorUs == c0 && rv.Notice.Contains("back"), rv.Notice);
        rv.JumpCommand.Execute("date");
        var jd = rv.Dialog as JumpDateDialog;
        Check("jump-to-date dialog opens", jd is not null);
        if (jd is not null)
        {
            jd.DateText = "2020-01-01"; jd.TimeText = "10:00"; jd.GoCommand.Execute(null); await Task.Delay(100);
            Check("dialog refuses a past moment", rv.Dialog == jd && jd.HasError, jd.Error);
            var (d, t) = PlTime.Split(c0 + 3 * 3_600_000_000L);
            jd.DateText = d; jd.TimeText = t; jd.GoCommand.Execute(null);
            await Until(() => rv.Dialog is null && rv.Engine.CursorUs >= c0 + 3 * 3_600_000_000L - 60_000_000L && !rv.IsBusy, 10000);
            Check("dialog jump works", rv.Dialog is null && rv.Engine.CursorUs > c0, PlTime.Format(rv.Engine.CursorUs));
        }

        // zamknięcie i ponowne otwarcie = dokładnie to samo miejsce, interwał i świece
        rv.Pause();
        var savedCursor = rv.Engine.CursorUs; var savedCount = rv.Engine.Count; var savedLast = rv.Engine.Items[rv.Engine.Count - 1];
        var item = rv.SelectedSession!;
        rv.CloseSessionCommand.Execute(null);
        await Until(() => !rv.HasSession && !vm.Chart.IsRebuilding && vm.Chart.CandleCount > savedCount, 30000);
        Check("close session -> no session, chart full history", !rv.HasSession && rv.SessionTitle == "No session" && vm.Chart.CandleCount > savedCount);
        Check("saved cursor equals last", store.Load(item.Info.Id)!.CursorUs == savedCursor);
        rv.SelectedSession = item;
        await Until(() => rv.HasSession, 30000);
        Check("reopen: same cursor", rv.Engine?.CursorUs == savedCursor);
        Check("reopen: same interval and candles", rv.Engine is not null && vm.Chart.Interval.Label == "90m" && rv.Engine.Count == savedCount && rv.Engine.Items[savedCount - 1].Equals(savedLast));

        // wiele wykresów w jednym oknie i odpięte okna, jeden zegar
        await MultiChartChecksAsync((MainWindow)window, vm, Check, Until);

        // zmiana nazwy i usunięcie (dialogi jak z menu)
        rv.RenameCommand.Execute(item);
        Check("rename dialog opens", rv.Dialog is PromptDialog);
        if (rv.Dialog is PromptDialog pd) { pd.Text = "renamed OK"; pd.OkCommand.Execute(null); }
        Check("renamed", rv.SessionTitle == "renamed OK" && store.Load(item.Info.Id)!.Name == "renamed OK");
        rv.DeleteCommand.Execute(item);
        Check("delete asks for confirmation", rv.Dialog is ConfirmDialog && rv.HasSession);
        if (rv.Dialog is ConfirmDialog cd) { cd.OkCommand.Execute(null); }
        await Until(() => !rv.HasSession && rv.Sessions.Count == 0, 20000);
        Check("deleted", !rv.HasSession && store.Load(item.Info.Id) is null && !Directory.Exists(Path.Combine(store.Root, item.Info.Id)));
        Check("chart works without session (full history)", vm.Chart.CandleCount > 1000);
        CrashLog.Info($"VERIFY done, failures: {fails}");
        window.Close();
    }

    private static async Task MultiChartChecksAsync(MainWindow window, ShellViewModel vm, CheckFn Check, Func<Func<bool>, int, Task> Until)
    {
        var rv = vm.Replay; var ws = vm.Charts;
        var store = new SessionStore(window.DataDir);
        bool SameTime() => rv.Clock is { } c && c.Engines.All(e => e.CursorUs == c.TimeUs);
        async Task Settled() { await Until(() => !rv.IsBusy && !ws.AnyRebuilding && ws.Charts.All(c => c.Engine is not null), 30000); }

        var second = ws.AddChart();
        Check("new chart gets its own window in the work area", second is not null && ws.TopOf(second) is { Detached: false } && ws.Charts.Count == 2);
        await Settled();
        Check("new chart gets its own engine at session time T", second!.Engine is not null && second.Engine.CursorUs == rv.TimeUs && rv.Clock!.Engines.Count == 2, PlTime.Format(rv.TimeUs));

        var es = vm.Symbols.First(s => s.Name == "ES");
        vm.SelectedSymbol = es;
        await Until(() => second.Instrument.UiName == "ES" && !rv.IsBusy && second.Engine?.Instrument.UiName == "ES", 30000);
        Check("rail click changes the active chart symbol, session continues", second.IsActive && second.Instrument.UiName == "ES" && rv.HasSession && SameTime(), $"{second.Instrument.UiName}");
        Check("other chart keeps its symbol", ws.Charts[0].Instrument.UiName == "MNQ" && ws.Charts[0].Engine?.Instrument.UiName == "MNQ");

        var t0 = rv.TimeUs;
        rv.StepTickCommand.Execute(null); await Until(() => rv.TimeUs > t0 && !rv.IsBusy, 5000);
        Check("one step moves one shared clock, all charts at T", rv.TimeUs > t0 && SameTime(), $"+{(rv.TimeUs - t0) / 1000.0:F1} ms");
        t0 = rv.TimeUs;
        rv.JumpCommand.Execute("15m"); await Until(() => rv.TimeUs > t0 && !rv.IsBusy, 15000);
        Check("jump moves every chart", rv.TimeUs == t0 + 900_000_000L && SameTime());

        // odpięcie: osobne okno, ten sam zegar, klawisze z okna odpiętego
        Check("detach", ws.Detach(second) && second.Detached && ws.Attached.Count == 1);
        await Task.Delay(400);
        var win = window.Windows?.Windows.FirstOrDefault(w => w.Node.PanelIds().Contains(second.Id));
        Check("detached chart opens its own window", win is { IsVisible: true });
        if (win is not null)
        {
            t0 = rv.TimeUs;
            var src = PresentationSource.FromVisual(win);
            var down = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, src, 0, System.Windows.Input.Key.Right) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            win.RaiseEvent(down);
            await Until(() => rv.TimeUs > t0 && !rv.IsBusy, 5000);
            Check("arrow key pressed in the detached window steps the shared clock", rv.TimeUs > t0 && SameTime());
            win.Left += 37; win.Top += 23; win.Width = 1011;
            await Task.Delay(1200);
            var saved = store.Load(rv.Active!.Id)!.Workspace!.Windows!.FirstOrDefault(n => n.Detached);
            Check("detached window geometry is saved in the session", saved is { WinLeft: not null, WinWidth: > 1000 and < 1020 }, $"{saved?.WinLeft},{saved?.WinTop},{saved?.WinWidth}");
            win.Close();
            await Task.Delay(500);
            Check("closing the window returns the chart to the main window", !second.Detached && ws.Attached.Count == 2 && !(window.Windows?.Windows.Any() ?? false));
        }
        Check("session file stores windows and both charts", store.Load(rv.Active!.Id)!.Workspace is { Charts.Count: 2, Windows.Count: 2 });
        Check("second chart back in the work area, clock still shared", ws.Attached.Count == 2 && SameTime());

        // nowy wykres od razu w osobnym oknie, Bind i Unbind
        var pop = ws.AddChart();
        if (pop is not null) ws.Detach(pop);
        await Settled(); await Task.Delay(300);
        Check("new chart window", pop is { Detached: true } && window.Windows!.Windows.Any(w => w.Node.PanelIds().Contains(pop.Id)) && pop.Engine?.CursorUs == rv.TimeUs);
        var tops = ws.Windows.Where(w => !w.Detached).ToList();
        var bind = ws.CreateBind(tops);
        Check("bind of the two attached windows", bind is { IsBind: true } && ws.Windows.Count(w => !w.Detached) == 1);
        if (bind is not null) ws.Unbind(bind);
        Check("unbind restores two windows", ws.Windows.Count(w => !w.Detached) == 2);
        ws.Remove(pop!);
        await Task.Delay(300);
        Check("closing a chart removes its engine and window", ws.Charts.Count == 2 && rv.Clock!.Engines.Count == 2 && !window.Windows!.Windows.Any());
        ws.Remove(ws.Charts.First(c => c != ws.Active));
        await Task.Delay(200);
        Check("back to one chart", ws.Charts.Count == 1 && rv.Clock!.Engines.Count == 1 && SameTime());
    }

    /// <summary>Włącza wszystkie narzędzia analizy wolumenu na wykresie (pomiary): CLUSTER, profile, Step 1-5, VWAP 1-5, statystyki, histogram, Big trades 1-3, Delta i CVD.</summary>
    internal static void EnableAllTools(ChartViewModel c)
    {
        // VDR_SKIP=power,step,... wyłącza wybrane grupy (pomiar: ile klatki kosztuje które narzędzie): cluster, side, step, vwap, stats, hist, power, panes
        var skip = (Environment.GetEnvironmentVariable("VDR_SKIP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        bool On(string n) => !skip.Contains(n);
        c.Footprint.Enabled = On("cluster"); c.FootprintChanged();
        var va = c.Va;
        va.Left.Enabled = va.Right.Enabled = On("side");
        va.Left.Periods = [VaPeriod.Hour1, VaPeriod.Today]; va.Right.Periods = [VaPeriod.Min30, VaPeriod.CurrentWeek];
        foreach (var s in va.Steps) s.Enabled = On("step");
        foreach (var v in va.Vwaps) v.Enabled = On("vwap");
        va.TimeStats.Enabled = On("stats"); va.TimeHist.Enabled = On("hist");
        for (var i = 0; i < 3; i++) { va.Power[i].Enabled = On("power"); va.Power[i].TotalVolume = new[] { 500, 1500, 4000 }[i]; }
        ApplyHistoryOverride(c);
        c.VaChanged();
        c.Indicators.Delta = c.Indicators.Cvd = On("panes"); c.IndicatorsChanged();
    }

    static partial void ApplyHistoryOverride(ChartViewModel c);

    private static string ToolBreakdown()
    {
        var tk = 1000.0 / Stopwatch.Frequency / Math.Max(1, CandleChart.ToolFrames);
        return string.Join(", ", CandleChart.TP.Names.Select((n, i) => $"{n} {CandleChart.ToolTicks[i] * tk:F2}")) + $" (frames {CandleChart.ToolFrames})";
    }

    private static async Task<double[]> RunFramesAsync(int count, Action<int> step)
    {
        var gaps = new List<double>(); var last = TimeSpan.Zero; var f = 0;
        var tcs = new TaskCompletionSource();
        var prevTicks = (long[])CandleChart.ToolTicks.Clone();
        var tk = 1000.0 / Stopwatch.Frequency;
        var gc0 = GC.CollectionCount(0); var gc2 = GC.CollectionCount(2);
        void OnRender(object? s, EventArgs e)
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            if (t == last) return;
            if (last != TimeSpan.Zero)
            {
                var gap = (t - last).TotalMilliseconds;
                gaps.Add(gap);
                // przycięcie: co zjadło czas w tej klatce (różnica liczników narzędzi + odśmiecanie)
                if (gap > 50)
                {
                    var parts = CandleChart.TP.Names.Select((nm, i) => (nm, ms: (CandleChart.ToolTicks[i] - prevTicks[i]) * tk)).Where(x => x.ms >= 1).Select(x => $"{x.nm} {x.ms:F0}");
                    CrashLog.Info($"  SPIKE {gap:F0} ms at frame {f}: {string.Join(", ", parts)}; gc0 +{GC.CollectionCount(0) - gc0}, gc2 +{GC.CollectionCount(2) - gc2}");
                }
            }
            Array.Copy(CandleChart.ToolTicks, prevTicks, prevTicks.Length);
            gc0 = GC.CollectionCount(0); gc2 = GC.CollectionCount(2);
            last = t;
            if (f >= count) { CompositionTarget.Rendering -= OnRender; tcs.TrySetResult(); return; }
            step(f++);
        }
        CompositionTarget.Rendering += OnRender;
        await tcs.Task;
        return gaps.ToArray();
    }

    private static string Stat(double[] gaps)
    {
        var g = gaps.OrderBy(x => x).ToArray();
        if (g.Length == 0) return "no frames";
        return $"frames {g.Length}, avg {g.Average():F1} ms, p95 {g[Math.Min(g.Length - 1, (int)(g.Length * 0.95))]:F1}, max {g[^1]:F1}, >33ms: {g.Count(x => x > 33.4)}";
    }

    /// <summary>Przewijanie i zoom w prawdziwym oknie przy wszystkich narzędziach: pierwszy przebieg „zimny”, drugi po wczytaniu dni.</summary>
    private static async Task ScrollBenchAsync(ShellViewModel vm, ReplayViewModel rv)
    {
        var plot = vm.Charts.Active.Card.Plot;
        var quick = Environment.GetEnvironmentVariable("VDR_SCROLL") == "quick";
        async Task Phase(string name, int frames, Action<int> step)
        {
            Array.Clear(CandleChart.ToolTicks); CandleChart.ToolFrames = 0;
            var g = await RunFramesAsync(frames, step);
            CrashLog.Info($"SCROLL {name}: {Stat(g)}; render recording per tool (ms/frame): {ToolBreakdown()}");
        }
        plot.SetView(rv.Engine!.CursorUs / 1_000_000L, 150);
        await Task.Delay(2500);
        if (quick)
        {
            await Phase("pan-left cold (4 candles/frame, 400 frames)", 400, _ => plot.BenchPanBy(4));
            await Phase("pan-right (data loaded)", 400, _ => plot.BenchPanBy(-4));
            plot.SetView(rv.Engine!.CursorUs / 1_000_000L, 150);
            await Task.Delay(1500);
            await Phase("mouse move over the chart (200 frames, view still)", 200, f => plot.BenchMouseAt(0.1 + 0.8 * (f % 100) / 100.0, 0.2 + 0.5 * ((f / 100) % 3) / 3.0));
            return;
        }
        await Phase("pan-left cold (4 candles/frame, 600 frames)", 600, _ => plot.BenchPanBy(4));
        await Phase("pan-right (same range, data loaded)", 600, _ => plot.BenchPanBy(-4));
        await Phase("pan-left warm", 600, _ => plot.BenchPanBy(4));
        await Phase("zoom out x1.05 (60 frames)", 60, _ => plot.BenchZoomBy(1 / 1.05));
        await Phase("zoom in x1.05 (60 frames)", 60, _ => plot.BenchZoomBy(1.05));
        // sam ruch myszy nad wykresem (crosshair): widok stoi, zmienia się tylko kursor
        plot.SetView(rv.Engine!.CursorUs / 1_000_000L, 150);
        await Task.Delay(1500);
        await Phase("mouse move over the chart (300 frames, view still)", 300, f => plot.BenchMouseAt(0.1 + 0.8 * (f % 100) / 100.0, 0.2 + 0.5 * ((f / 100) % 3) / 3.0));
        plot.BenchMouseAt(-1, -1);
        // CLUSTER z liczbami w komórkach: 25 świec w widoku, 36 wierszy ceny, przesuw o 1 świecę na klatkę (300 świec = 5 godzin wstecz)
        plot.SetView(rv.Engine!.CursorUs / 1_000_000L, 25, 36 * vm.Charts.Active.Instrument.TickSize);
        await Task.Delay(3000);
        await Phase("cluster view pan-left cold (25 candles, 1 candle/frame, 300 frames)", 300, _ => plot.BenchPanBy(1));
        await Phase("cluster view pan-right", 300, _ => plot.BenchPanBy(-1));
        // odtwarzanie 300x w prawdziwym oknie: stała liczba klatek (każda = 5 s czasu rynkowego od startu sesji), więc przed i po przechodzą przez te same dane
        plot.SetView(rv.Engine!.CursorUs / 1_000_000L, 150);
        await Task.Delay(1500);
        var clock = rv.Clock!;
        var t0 = clock.TimeUs;
        await Phase("replay 300x (1200 frames x 5 s of market time)", 1200, _ =>
        {
            for (var i = 0; i < 100; i++)
            {
                var r = clock.Play(5_000_000);
                if (r.Status != AdvanceStatus.Waiting) break;
                r.LoadPending();
            }
            vm.Charts.NotifyFrame();
        });
        CrashLog.Info($"SCROLL replay moved market time by {(clock.TimeUs - t0) / 1e6:F0} s, ended at {PlTime.Format(clock.TimeUs)}");
        plot.SetView(rv.Engine!.CursorUs / 1_000_000L, 150);
        await Task.Delay(1500);
    }

    /// <summary>Oddalony wykres (bez narzędzi VA i wskaźników, ustawienia wykresu domyślne) w prawdziwym oknie: przewijanie i replay przy 2 000 i 20 000 widocznych świec.</summary>
    private static async Task ZoomOutBenchAsync(ShellViewModel vm, ReplayViewModel rv)
    {
        var plot = vm.Charts.Active.Card.Plot;
        async Task Phase(string name, int frames, Action<int> step)
        {
            Array.Clear(CandleChart.ToolTicks); CandleChart.ToolFrames = 0;
            var g = await RunFramesAsync(frames, step);
            CrashLog.Info($"ZOOMOUT {name}: {Stat(g)}; big trades markers at end {plot.PowerMarkerCount}; render recording per tool (ms/frame): {ToolBreakdown()}");
        }
        CrashLog.Info($"ZOOMOUT chart {vm.Charts.Active.Interval.Label}, candles {vm.Charts.Active.CandleCount}, render tier {RenderCapability.Tier >> 16}");
        // oddalanie kółkiem jak u usera: od 150 świec, 90 klatek po x1.05 (~12 000 świec), potem z powrotem
        plot.SetView(rv.Engine!.CursorUs / 1_000_000L, 150);
        await Task.Delay(2500);
        await Phase("wheel zoom-out A 150->650 (30 frames x1.05)", 30, _ => plot.BenchZoomBy(1 / 1.05));
        await Phase("wheel zoom-out B 650->2800 (30 frames x1.05)", 30, _ => plot.BenchZoomBy(1 / 1.05));
        await Phase("wheel zoom-out C 2800->12000 (30 frames x1.05)", 30, _ => plot.BenchZoomBy(1 / 1.05));
        await Phase("wheel zoom-in back (90 frames x1.05)", 90, _ => plot.BenchZoomBy(1.05));
        foreach (var visible in new[] { 200, 2000, 20000 })
        {
            plot.SetView(rv.Engine!.CursorUs / 1_000_000L, visible);
            await Task.Delay(1500);
            await Phase($"{visible} visible: pan-left ({visible / 100} candles/frame, 200 frames)", 200, _ => plot.BenchPanBy(visible / 100.0));
            plot.SetView(rv.Engine!.CursorUs / 1_000_000L, visible);
            await Task.Delay(1000);
            var clock = rv.Clock!;
            await Phase($"{visible} visible: replay 300x (200 frames x 5 s)", 200, _ =>
            {
                for (var i = 0; i < 100; i++) { var r = clock.Play(5_000_000); if (r.Status != AdvanceStatus.Waiting) break; r.LoadPending(); }
                vm.Charts.NotifyFrame();
            });
        }
    }

    public static async Task RunAsync(Window window, ShellViewModel vm, string symbol, double speed, double seconds)
    {
        var rv = vm.Replay;
        // "NQ+ES+MGC+NQ" = układ z kilkoma wykresami (4. = 1m); pojedynczy symbol = jak dotąd
        var syms = symbol.Split('+', StringSplitOptions.RemoveEmptyEntries);
        symbol = syms[0];
        var inst = Instrument.ByUiName(symbol);
        // czekamy aż cache będzie gotowy (wykres wczytany)
        var waited = Stopwatch.StartNew();
        while (vm.Chart.M1.Length == 0 && waited.Elapsed < TimeSpan.FromMinutes(20)) await Task.Delay(200);
        var lastSec = vm.Chart.M1.Length > 0 ? vm.Chart.M1[^1].Time : 0;
        var day = PlTime.ToLocal(lastSec * 1_000_000L).Date.AddDays(-14);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) day = day.AddDays(1);
        PlTime.TryParse(day.ToString("yyyy-MM-dd"), "15:25", out var startUs, out _);

        if (syms.Length > 1)
            vm.Charts.ApplyState(new ChartLayoutState
            {
                Layout = syms.Length == 2 ? "2h" : syms.Length == 3 ? "3" : "4",
                Charts = syms.Select((x, i) => ChartSpec.Of(x, i == 3 ? "1m" : "5m", "ETH", i)).ToList(),
            });
        var open = Stopwatch.StartNew();
        await rv.CreateAndOpenAsync($"{inst.UiName} autoplay", inst.UiName, startUs);
        var openMs = open.ElapsedMilliseconds;
        if (!rv.HasSession) { CrashLog.Info("autoplay: session did not open"); window.Close(); return; }
        var proc = Process.GetCurrentProcess();

        // pomiar footprintu (VDR_FOOTPRINT="widocznych świec,wierszy ceny"): CLUSTER włączony na wszystkich wykresach, widok przybliżony do komórek z tekstem
        var fpNote = "";
        if (Environment.GetEnvironmentVariable("VDR_FOOTPRINT") is { Length: > 0 } fpEnv)
        {
            var parts = fpEnv.Split(',');
            var vis = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture); var rows = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            foreach (var c in vm.Charts.Charts)
            {
                c.Footprint.Enabled = true; c.FootprintChanged();
                c.Card.Plot.SetView(rv.Engine!.CursorUs / 1_000_000L, vis, rows * c.Instrument.TickSize);
            }
            fpNote = $" [footprint ON, {vis} candles, {rows} rows, {vm.Charts.Charts.Count} charts]";
            await Task.Delay(1500);
        }

        // pomiar z wszystkimi narzędziami VA (VDR_TOOLS=all) i przewijania/zoomu w prawdziwym oknie (VDR_SCROLL=1)
        if (Environment.GetEnvironmentVariable("VDR_TOOLS") == "all")
        {
            foreach (var c in vm.Charts.Charts) EnableAllTools(c);
            fpNote += " [ALL TOOLS ON" + (Environment.GetEnvironmentVariable("VDR_HISTORY") == "all" ? ", history=All" : "") + "]";
            foreach (var c in vm.Charts.Charts) c.Card.Plot.SetView(rv.Engine!.CursorUs / 1_000_000L, 150);
            await Task.Delay(4000);
        }
        // wskaźniki jak w workspace (VDR_IND=1): Volume, Delta i Cumulative delta na każdym wykresie
        if (Environment.GetEnvironmentVariable("VDR_IND") == "1")
            foreach (var c in vm.Charts.Charts) { c.Indicators.Volume = c.Indicators.Delta = c.Indicators.Cvd = true; c.IndicatorsChanged(); }
        if (Environment.GetEnvironmentVariable("VDR_SCROLL") == "zoomout")
        {
            await ZoomOutBenchAsync(vm, rv);
            window.Close();
            return;
        }
        if (Environment.GetEnvironmentVariable("VDR_SCROLL") is "1" or "quick")
        {
            await ScrollBenchAsync(vm, rv);
            // sam pomiar przewijania/zoomu/myszy/replaya o stałej liczbie klatek — bez 30-sekundowego odtwarzania na końcu
            CrashLog.Info($"SCROLL RAM working set {Process.GetCurrentProcess().WorkingSet64 / 1048576} MB (peak {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB), GC heap {GC.GetTotalMemory(false) / 1048576} MB");
            window.Close();
            return;
        }

        // rzeczywisty odstęp między klatkami renderowania
        var gaps = new List<double>();
        Array.Clear(CandleChart.ToolTicks); CandleChart.ToolFrames = 0;
        var lastRender = TimeSpan.Zero;
        void OnRendering(object? s, EventArgs e)
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            if (lastRender != TimeSpan.Zero) gaps.Add((t - lastRender).TotalMilliseconds);
            lastRender = t;
        }
        rv.FrameStats = [];
        rv.SetSpeed(speed);
        CompositionTarget.Rendering += OnRendering;
        rv.TogglePlay();
        var startCursor = rv.Engine!.CursorUs;
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        rv.Pause();
        CompositionTarget.Rendering -= OnRendering;
        var played = (rv.Engine!.CursorUs - startCursor) / 1e6;
        proc.Refresh();
        var work = proc.WorkingSet64 / 1048576.0; var peak = proc.PeakWorkingSet64 / 1048576.0; var priv = proc.PrivateMemorySize64 / 1048576.0;
        var play = rv.FrameStats!.OrderBy(x => x).ToArray();
        var g = gaps.OrderBy(x => x).ToArray();
        double P(double[] a, double q) => a.Length == 0 ? 0 : a[Math.Min(a.Length - 1, (int)(q * a.Length))];
        double Pf(float[] a, double q) => a.Length == 0 ? 0 : a[Math.Min(a.Length - 1, (int)(q * a.Length))];
        CrashLog.Info($"AUTOPLAY {inst.UiName} {speed}x for {seconds:F0}s: session open {openMs} ms; played {played:F0}s of market time ({played / seconds:F0}x); " +
                      $"timer frames {play.Length}, Play+refresh ms avg {(play.Length == 0 ? 0 : play.Average()):F2} p95 {Pf(play, .95):F2} max {(play.Length == 0 ? 0 : play.Max()):F2}; " +
                      $"render gaps n={g.Length} avg {(g.Length == 0 ? 0 : g.Average()):F1} ms p95 {P(g, .95):F1} p99 {P(g, .99):F1} max {(g.Length == 0 ? 0 : g.Max()):F1}, >33ms: {g.Count(x => x > 33.4)}; " +
                      $"{fpNote}render recording per tool (ms/frame): {ToolBreakdown()}; RAM working set {work:F0} MB (peak {peak:F0} MB), private {priv:F0} MB; ticks loaded {rv.TicksLoadedDays} days; end cursor {PlTime.Format(rv.Engine.CursorUs)}");
        window.Close();
    }
}
