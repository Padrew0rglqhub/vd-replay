using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Tryb --snapshots: renderuje widoki do PNG bez tworzenia okna na ekranie.</summary>
public static partial class Snapshots
{
    private sealed record Entry(string Name, bool Ok, string? Error, long Bytes);

    public static int Run(string dir, string dataDir, string? archiveArg, string? only = null)
    {
        Directory.CreateDirectory(dir);
        var results = new List<Entry>();

        void Do(string file, int w, int h, Func<FrameworkElement> build)
        {
            try
            {
                var path = Path.Combine(dir, file);
                RenderPng(build(), w, h, path);
                results.Add(new Entry(file, true, null, new FileInfo(path).Length));
            }
            catch (Exception ex)
            {
                CrashLog.Write("Snapshot " + file, ex);
                results.Add(new Entry(file, false, ex.Message, 0));
            }
        }

        // Wykresy: z gotowego cache w <data>/cache; jeśli go brak — krótka budowa ostatnich dni do <snap>/_snapcache
        var archive = ArchivePaths.Resolve(archiveArg, new SettingsStore(dataDir).Load().ArchiveRoot, dataDir);
        DataHub.Init(dataDir, archive);
        var cacheDir = Path.Combine(dataDir, "cache");
        int? maxDays = null;
        if (!Instrument.All.All(i => File.Exists(M1Cache.BinPath(cacheDir, i.DataName))))
        {
            cacheDir = Path.Combine(dir, "_snapcache");
            maxDays = 25;
        }
        var svc = new ChartDataService(archive, cacheDir);
        DepthHub.Init(new SettingsStore(dataDir).Load().DepthRoot, dataDir, archive);   // księga L2 (e7d) — czytana w miejscu
        if (only is "e4" or "e4va" or "e4b" or "e4c" or "e4d" or "e4e" or "e4f" or "e4g" or "e4h" or "e4j" or "e4k" or "e4l" or "e4n" or "e4o" or "e5a" or "e5b" or "e5c" or "e5d" or "e5e" or "e5f" or "e6a" or "e6b" or "e6c" or "e6d" or "e6e" or "e6f" or "e6g" or "e6h" or "minotauro" or "e7a" or "e7b" or "e7c" or "e7d" or "e7e" or "e7f" or "e7g" or "e7g2" or "e7h" or "vt" or "bubbles" or "profiles" or "flowmap")
        {
            if (only == "e4") E4Snapshots(svc, maxDays, dir, Do); else if (only == "e4va") E4VaSnapshots(svc, maxDays, Do); else if (only == "e4c") E4cSnapshots(svc, maxDays, Do); else if (only == "e4d") E4dSnapshots(svc, maxDays, Do); else if (only == "e4e") E4eSnapshots(svc, maxDays, Do); else if (only == "e4f") E4fSnapshots(svc, maxDays, Do); else if (only == "e4g") E4gSnapshots(svc, maxDays, Do); else if (only == "e4h") E4hSnapshots(svc, maxDays, Do); else if (only == "e4j") E4jSnapshots(svc, maxDays, Do); else if (only == "e4k") E4kSnapshots(svc, maxDays, Do); else if (only == "e4l") E4lSnapshots(svc, maxDays, Do); else if (only == "e4n") E4nSnapshots(svc, maxDays, Do); else if (only == "e4o") E4oSnapshots(svc, maxDays, Do); else if (only == "e5a") E5aSnapshots(svc, maxDays, Do); else if (only == "e5b") E5bSnapshots(svc, maxDays, Do); else if (only == "e5c") E5cSnapshots(svc, maxDays, Do); else if (only == "e5d") E5dSnapshots(svc, maxDays, Do); else if (only == "e5e") E5eSnapshots(svc, maxDays, Do); else if (only == "e5f") E5fSnapshots(svc, maxDays, Do); else if (only == "e6a") E6aSnapshots(svc, maxDays, Do); else if (only == "e6b") E6bSnapshots(svc, maxDays, Do); else if (only == "e6c") E6cSnapshots(svc, maxDays, Do); else if (only == "e6d") E6dSnapshots(svc, maxDays, Do); else if (only == "e6e") E6eSnapshots(svc, maxDays, dir, Do); else if (only == "e6f") E6fSnapshots(svc, maxDays, dir, Do); else if (only == "e6g") E6gSnapshots(svc, maxDays, dir, Do); else if (only == "e6h") E6hSnapshots(svc, maxDays, dir, Do); else if (only == "minotauro") MinotauroSnapshots(svc, maxDays, Do); else if (only == "e7a") E7aSnapshots(svc, maxDays, Do); else if (only == "e7b") E7bSnapshots(svc, maxDays, Do); else if (only == "e7c") E7cSnapshots(svc, maxDays, Do); else if (only == "e7d") E7dSnapshots(svc, maxDays, Do); else if (only == "e7e") E7eSnapshots(svc, maxDays, Do); else if (only == "e7f") E7fSnapshots(dataDir, archive, Do); else if (only == "e7g") E7gSnapshots(dataDir, Do); else if (only == "e7g2") E7g2Snapshots(Do); else if (only == "e7h") E7hSnapshots(svc, maxDays, Do); else if (only == "vt") VtSnapshots(svc, maxDays, Do); else if (only == "bubbles") BubblesSnapshots(svc, maxDays, Do); else if (only == "profiles") LevelsSnapshots(svc, maxDays, Do); else if (only == "flowmap") FlowSnapshots(svc, maxDays, Do); else E4bSnapshots(svc, maxDays, Do);
            var okE4 = results.All(r => r.Ok);
            File.WriteAllText(Path.Combine(dir, "report.json"), JsonSerializer.Serialize(
                new { generated = DateTime.Now.ToString("s"), ok = okE4, bench = Bench, files = results.Select(r => new { file = r.Name, ok = r.Ok, error = r.Error, bytes = r.Bytes }) },
                new JsonSerializerOptions { WriteIndented = true }));
            return okE4 ? 0 : 1;
        }
        Do("Main-expanded.png", 1600, 900, () => Shell(svc, maxDays, false));
        Do("Main-history-open.png", 1600, 900, () => Shell(svc, maxDays, true));
        Do("SessionScreen-empty.png", 1600, 900, () => new MainShell { DataContext = new ShellViewModel { IsSessionScreen = true } });
        Do("TopBar.png", 1600, 36, () => new TopBarView { DataContext = new ShellViewModel() });
        Do("ControlGallery.png", 900, 640, () => new ControlGalleryView());

        Do("Chart-NQ-1m.png", 1600, 900, () => ChartShell(svc, "NQ", ChartInterval.M1, SessionMode.Eth, maxDays, null, bench: true));
        Do("Chart-NQ-5m-RTH.png", 1600, 900, () => ChartShell(svc, "NQ", ChartInterval.M5, SessionMode.Rth, maxDays, (0.55, 0.42)));
        Do("Chart-ES-1h.png", 1600, 900, () => ChartShell(svc, "ES", ChartInterval.H1, SessionMode.Eth, maxDays, null));
        Do("Chart-MGC-1D.png", 1600, 900, () => ChartShell(svc, "MGC", ChartInterval.D1, SessionMode.Eth, maxDays, null));

        Do("Chart-custom-90m.png", 1600, 900, () => ChartShell(svc, "NQ", ChartInterval.Parse("90m"), SessionMode.Eth, maxDays, null,
            customIntervals: ["45m", "90m", "2h", "2D"]));

        // ── Etap 3: replay ──
        var snapSessions = Path.Combine(Path.GetTempPath(), "vdr-snap-sessions-" + Guid.NewGuid().ToString("N")[..8]);
        if (Directory.Exists(snapSessions)) Directory.Delete(snapSessions, true);
        var sstore = new SessionStore(snapSessions);
        ShellViewModel? live = null;
        FrameworkElement? liveShell = null;
        Do("Replay-NQ-1m-mid.png", 1600, 900, () =>
        {
            var vm = ReplayVm(svc, sstore, "NQ", ChartInterval.M1, SessionMode.Eth, maxDays);
            live = vm; liveShell = new MainShell { DataContext = vm };
            return liveShell;
        });
        Do("Replay-floating.png", 1600, 900, () => new MainShell { DataContext = ReplayVm(svc, sstore, "NQ", ChartInterval.M1, SessionMode.Eth, maxDays, floating: true) });
        Do("Replay-bar.png", 640, 64, () => new System.Windows.Controls.Grid
        {
            Background = (Brush)Application.Current.FindResource("BackBrush"),
            Children = { new FloatingReplayBar { DataContext = live!.Replay, Margin = new Thickness(12) } },
        });
        Do("Replay-topbar.png", 1400, 36, () => new TopBarView { DataContext = live });
        Do("Sessions-list.png", 232, 700, () =>
        {
            var inst = Instrument.Es;
            var b = sstore.Create("ES London open", "ES", PickStart(svc, inst, 3, "09:05"), ChartInterval.M5, SessionMode.Eth);
            var c = sstore.Create("MGC Comex open", "MGC", PickStart(svc, Instrument.Mgc, 4, "14:20"), ChartInterval.H1, SessionMode.Rth);
            b.CursorUs += 3_600_000_000L; sstore.Save(b); c.CursorUs += 7_200_000_000L; sstore.Save(c);
            var settings = new AppSettings();
            var ws = new ChartWorkspace(svc, settings);
            var rv = new ReplayViewModel(ws, svc, sstore, settings);
            var shell = new ShellViewModel(ws, rv);
            var first = rv.Sessions.First(x => x.Info.Name.StartsWith("NQ", StringComparison.Ordinal)).Info;
            rv.OpenForSnapshot(first, maxDays);
            shell.IsSessionScreen = true;
            return new MainShell { DataContext = shell };
        });
        Do("NewSession.png", 1600, 900, () =>
        {
            var vm = ChartVm(svc, "NQ", ChartInterval.M5, SessionMode.Eth, maxDays, null);
            vm.Replay.ShowNewSession();
            return new MainShell { DataContext = vm };
        });
        Do("NewSession-months.png", 1600, 900, () =>
        {
            var vm = ChartVm(svc, "NQ", ChartInterval.M5, SessionMode.Eth, maxDays, null);
            vm.Replay.ShowNewSession();
            if (vm.Replay.Dialog is NewSessionDialog nd) nd.Calendar.TitleCommand.Execute(null);
            return new MainShell { DataContext = vm };
        });
        try { if (liveShell is MainShell ms && live is not null) ReplayBench(live, ms, "replay300x"); }
        catch (Exception ex) { CrashLog.Write("ReplayBench", ex); }

        // ── Etap 3: wiele wykresów, jeden zegar ──
        MultiChartSnapshots(svc, sstore, maxDays, dir, Do);

        Do("Chart-Building.png", 1600, 900, () =>
        {
            var ws = new ChartWorkspace(svc, new AppSettings { ChartSymbol = "ES" });
            ws.Active.ShowBuildingForSnapshot("Building ES cache… 312/664 days", 312.0 / 664);
            return new MainShell { DataContext = new ShellViewModel(ws) };
        });

        try { Directory.Delete(snapSessions, true); } catch (IOException) { }
        var ok = results.All(r => r.Ok);
        var json = JsonSerializer.Serialize(
            new { generated = DateTime.Now.ToString("s"), ok, bench = Bench, files = results.Select(r => new { file = r.Name, ok = r.Ok, error = r.Error, bytes = r.Bytes }) },
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(dir, "report.json"), json);
        return ok ? 0 : 1;
    }

    private static readonly List<object> Bench = [];

    /// <summary>Płynność odtwarzania 300× na bieżącej sesji (wszystkie wykresy): czas zegara + odświeżenia wykresów + nagrania rysunku wszystkich kart, na klatkę (16,7 ms rzeczywistych = 5 s czasu rynkowego).</summary>
    private static void ReplayBench(ShellViewModel vm, MainShell shell, string key)
    {
        var rv = vm.Replay;
        var clock = rv.Clock!;
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        var cards = shell.Cards.ToList();
        const long delta = 5_000_000;
        var engineMs = new List<double>(); var renderMs = new List<double>();
        var start = clock.TimeUs;
        for (var f = 0; f < 1200; f++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 100; i++)
            {
                var r = clock.Play(delta);
                if (r.Status != AdvanceStatus.Waiting) break;
                r.LoadPending();
            }
            vm.Charts.NotifyFrame();
            engineMs.Add(sw.Elapsed.TotalMilliseconds);
            renderMs.Add(cards.Sum(c => c.BenchRender()));
        }
        double[] tot = engineMs.Zip(renderMs, (a, b) => a + b).OrderBy(x => x).ToArray();
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        Bench.Add(new Dictionary<string, object>
        {
            [key] = new
            {
                charts = cards.Count, frames = tot.Length, marketSeconds = (clock.TimeUs - start) / 1e6,
                engineMsAvg = Math.Round(engineMs.Average(), 3), engineMsMax = Math.Round(engineMs.Max(), 3),
                renderMsAvg = Math.Round(renderMs.Average(), 3), renderMsMax = Math.Round(renderMs.Max(), 3),
                frameMsP95 = Math.Round(tot[(int)(tot.Length * 0.95)], 3), frameMsMax = Math.Round(tot[^1], 3),
                workingSetMB = proc.WorkingSet64 / 1048576, peakWorkingSetMB = proc.PeakWorkingSet64 / 1048576,
            },
        });
    }

    private static void MultiChartSnapshots(ChartDataService svc, SessionStore sstore, int? maxDays, string dir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartLayoutState Two() => new()
        {
            Layout = "2h", Active = 0,
            Charts = [ChartSpec.Of("NQ", "1m", "ETH", 0), ChartSpec.Of("NQ", "15m", "ETH", 1)],
        };
        ChartLayoutState Four() => new()
        {
            Layout = "4", Active = 1,
            Charts = [ChartSpec.Of("NQ", "5m", "ETH", 0), ChartSpec.Of("ES", "5m", "ETH", 1), ChartSpec.Of("MGC", "5m", "ETH", 2), ChartSpec.Of("NQ", "1m", "RTH", 3)],
        };

        Do("Layout-2h-NQ1m-NQ15m.png", 1600, 900, () => new MainShell { DataContext = MultiVm(svc, sstore, Two(), maxDays, "NQ 1m + 15m", out _) });

        ShellViewModel? four = null; MainShell? fourShell = null;
        Do("Layout-2x2-session.png", 1600, 900, () =>
        {
            // pomiar otwarcia sesji z 4 wykresami (3 symbole): wczytanie M1 + ustawienie silników (równolegle) na czasie T
            var fresh = new ChartDataService(svc.ArchiveRoot, svc.CacheDir);   // świeży serwis = M1 czytane z pliku cache jak przy pierwszym otwarciu
            var sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (var i in new[] { Instrument.Nq, Instrument.Es, Instrument.Mgc }) fresh.LoadM1Shared(i, null, default, maxDays);
            var m1Ms = sw.ElapsedMilliseconds;
            var heap0 = GC.GetTotalMemory(true) / 1048576;
            four = MultiVm(svc, sstore, Four(), maxDays, "NQ ES MGC", out var openMs);
            var heap1 = GC.GetTotalMemory(true) / 1048576;
            Bench.Add(new { open4Charts3Symbols = new { m1LoadMsFromCacheFile = m1Ms, openMsWithCachedM1 = openMs, totalMs = m1Ms + openMs, managedHeapMB_before = heap0, managedHeapMB_after = heap1 } });
            return fourShell = new MainShell { DataContext = four };
        });
        try { if (four is not null && fourShell is not null) ReplayBench(four, fourShell, "replay300x_4charts"); }
        catch (Exception ex) { CrashLog.Write("ReplayBench4", ex); }

        // jeden zegar: czasy wszystkich silników po 40 krokach „tick” (z dowolnego symbolu) są równe T
        try
        {
            if (four is not null)
            {
                var clock = four.Replay.Clock!;
                for (var i = 0; i < 40; i++) { var r = clock.StepTick(); while (r.Status == AdvanceStatus.Waiting) { r.LoadPending(); r = clock.StepTick(); } }
                Bench.Add(new { clockAfter40Steps = new { t = PlTime.Format(clock.TimeUs), engines = clock.Engines.Select(e => $"{e.Instrument.UiName}:{PlTime.Format(e.CursorUs)}").ToArray() } });
                four.Charts.NotifyFrame();
            }
        }
        catch (Exception ex) { CrashLog.Write("Clock steps", ex); }

        // odpięte okno: wykres ES wychodzi z układu 2×2 (w głównym oknie zostaje wolny slot „+ Add chart”)
        if (four is not null && fourShell is not null)
        {
            var es = four.Charts.Charts.First(c => c.Instrument.UiName == "ES");
            Do("Detached-window.png", 1100, 700, () =>
            {
                four.Charts.Detach(es);
                var frame = new PanelFrame(four.Charts, four.Charts.TopOf(es)!, null, inWindow: true);
                return new System.Windows.Controls.Border { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Padding = new Thickness(8), Child = frame };
            });
            Do("Layout-2x2-one-detached.png", 1600, 900, () => fourShell);
        }
    }

    private static ShellViewModel MultiVm(ChartDataService svc, SessionStore store, ChartLayoutState state, int? maxDays, string name, out long openMs)
    {
        var settings = new AppSettings { Workspace = state.Clone() };
        var ws = new ChartWorkspace(svc, settings);
        var rv = new ReplayViewModel(ws, svc, store, settings);
        var shell = new ShellViewModel(ws, rv);
        var info = store.Create(name, PickStart(svc, Instrument.Nq, 2, "16:41") + 27_000_000L, state);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        rv.OpenForSnapshot(info, maxDays);
        openMs = sw.ElapsedMilliseconds;
        return shell;
    }

    private static long PickStart(ChartDataService svc, Instrument inst, int daysBack, string plTime)
    {
        var last = svc.CacheRange(inst)!.Value.LastTime;
        var d = PlTime.ToLocal(last * 1_000_000L).Date.AddDays(-daysBack);
        while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(-1);
        PlTime.TryParse(d.ToString("yyyy-MM-dd"), plTime, out var us, out _);
        return us;
    }

    /// <summary>Powłoka z wykresem i otwartą sesją replaya w środku dnia (kursor na ułamku minuty — świeca w budowie).</summary>
    private static ShellViewModel ReplayVm(ChartDataService svc, SessionStore store, string symbol, ChartInterval iv, SessionMode mode, int? maxDays, bool floating = false)
    {
        var inst = Instrument.ByUiName(symbol);
        var settings = new AppSettings { ReplayBarFloating = floating, ChartSymbol = symbol, ChartInterval = iv.Label, ChartSession = mode == SessionMode.Rth ? "RTH" : "ETH" };
        var ws = new ChartWorkspace(svc, settings);
        var rv = new ReplayViewModel(ws, svc, store, settings);
        var shell = new ShellViewModel(ws, rv);
        var info = store.Create("NQ 2026-08 tape reading", symbol, PickStart(svc, inst, 2, "16:41") + 27_000_000L, iv, mode);
        rv.OpenForSnapshot(info, maxDays);
        return shell;
    }

    private static ShellViewModel ChartVm(ChartDataService svc, string symbol, ChartInterval iv, SessionMode mode, int? maxDays, string[]? custom)
    {
        var settings = new AppSettings { ChartSymbol = symbol, ChartInterval = iv.Label, ChartSession = mode == SessionMode.Rth ? "RTH" : "ETH", CustomIntervals = custom?.ToList() ?? [] };
        var ws = new ChartWorkspace(svc, settings);
        ws.Active.LoadSync(maxDays);
        return new ShellViewModel(ws, new ReplayViewModel(ws, svc, new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-nosessions")), settings));
    }

    private static FrameworkElement ChartShell(ChartDataService svc, string symbol, ChartInterval iv, SessionMode mode, int? maxDays, (double, double)? crosshair, bool bench = false, string[]? customIntervals = null)
    {
        var ws = new ChartWorkspace(svc, new AppSettings { ChartSymbol = symbol, ChartInterval = iv.Label, ChartSession = mode == SessionMode.Rth ? "RTH" : "ETH", CustomIntervals = customIntervals?.ToList() ?? [] });
        var vm = ws.Active;
        vm.LoadSync(maxDays);
        var shell = new MainShell { DataContext = new ShellViewModel(ws) };
        if (crosshair is { } c)
        {
            shell.Width = 1600; shell.Height = 900;
            shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
            shell.ChartCard.SetFixedCrosshair(c.Item1, c.Item2);
        }
        if (bench)
        {
            shell.Width = 1600; shell.Height = 900;
            shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
            foreach (var bw in new[] { 8.0, 1.5, 0.2 })
            {
                var (ms, vis) = shell.ChartCard.BenchPan(200, bw);
                Bench.Add(new { candles = vm.Candles.Length, barWidthPx = bw, visible = vis, msPerFrame = Math.Round(ms, 3) });
            }
        }
        return shell;
    }

    private static FrameworkElement Shell(ChartDataService svc, int? maxDays, bool collapsed)
    {
        var ws = new ChartWorkspace(svc, new AppSettings());
        ws.Active.LoadSync(maxDays);
        return new MainShell { DataContext = new ShellViewModel(ws) { IsHistoryOpen = collapsed } };
    }

    private static void RenderPng(FrameworkElement el, int w, int h, string path)
    {
        el.Width = w; el.Height = h;
        el.Measure(new Size(w, h));
        el.Arrange(new Rect(0, 0, w, h));
        el.UpdateLayout();
        // pozwól wygenerować kontenery list i zastosować style
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        el.Measure(new Size(w, h));
        el.Arrange(new Rect(0, 0, w, h));
        el.UpdateLayout();

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(el);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
