using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>
/// Zrzuty przy trade'ach: prośby (fill wejścia / wyjścia, ręczny aparat) zbierają się do najbliższej klatki — po narysowaniu wykresu
/// (priorytet Background, czyli po Render) robi się JEDEN obraz na okno (główne + każde odpięte), zapisywany w tle (kolejka) do
/// &lt;sesja&gt;/shots/ pod nazwą każdej prośby. Tylko obraz okien apki — nigdy pulpitu.
/// </summary>
internal sealed class TradeShots
{
    private sealed record Req(string? TradeId, string RefId, string Kind, long Us);
    private readonly List<Req> _pending = [];
    private bool _scheduled;
    private Task _writer = Task.CompletedTask;
    private readonly object _lock = new();

    /// <summary>Co fotografować: [0] = główne okno, dalej odpięte. Domyślnie okna apki; zrzuty offscreen podmieniają.</summary>
    public Func<IReadOnlyList<FrameworkElement>> Targets { get; set; } = AppWindows;

    /// <summary>Katalog sesji, notatnik i broker do sprawdzenia, czy trade jeszcze istnieje (null = brak sesji).</summary>
    public Func<(string Dir, TradeNotebook Book, SimBroker Broker)?>? Context { get; set; }
    /// <summary>Po dopisaniu wpisów (zapis sim.json / trades.json, odświeżenie widoków).</summary>
    public event Action? Added;
    /// <summary>Pliki zapisane na dysk (miniatury mogą się już wczytać).</summary>
    public event Action? Written;

    public void Request(string? tradeId, string refId, string kind, long us)
    {
        _pending.Add(new Req(tradeId, refId, kind, us));
        if (_scheduled) return;
        _scheduled = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, Flush);
    }

    /// <summary>Zrzuty offscreen: wykonaj zaległe prośby teraz i poczekaj na zapis plików.</summary>
    public void FlushNow() { Flush(); WaitWrites(); }
    public void WaitWrites() { Task t; lock (_lock) t = _writer; t.Wait(); }

    private void Flush()
    {
        _scheduled = false;
        if (_pending.Count == 0) return;
        var reqs = _pending.ToList(); _pending.Clear();
        if (Context?.Invoke() is not { } ctx) return;
        reqs = reqs.Where(r => TradeNotebook.IsAlive(new ShotRecord { TradeId = r.TradeId, RefId = r.RefId, Kind = r.Kind }, ctx.Broker)).ToList();
        if (reqs.Count == 0) return;
        IReadOnlyList<FrameworkElement> targets;
        try { targets = Targets(); } catch (Exception ex) { CrashLog.Write("Shot targets", ex); return; }
        var jobs = new List<(BitmapSource Image, List<string> Paths)>();
        for (var w = 0; w < targets.Count; w++)
        {
            BitmapSource? img;
            try { img = Render(targets[w]); } catch (Exception ex) { CrashLog.Write("Shot render", ex); img = null; }
            if (img is null) continue;
            var paths = new List<string>();
            foreach (var r in reqs) paths.Add(TradeNotebook.FullPath(ctx.Dir, ctx.Book.AddShot(r.TradeId, r.RefId, r.Kind, w, r.Us)));
            jobs.Add((img, paths));
        }
        if (jobs.Count == 0) return;
        Added?.Invoke();
        var ui = Dispatcher.CurrentDispatcher;
        lock (_lock) _writer = _writer.ContinueWith(_ => { Write(jobs); ui.BeginInvoke(DispatcherPriority.Background, () => Written?.Invoke()); }, TaskScheduler.Default);
    }

    /// <summary>Kodowanie PNG raz na okno, ten sam obraz pod każdą nazwą (plik tymczasowy + przeniesienie).</summary>
    private static void Write(List<(BitmapSource Image, List<string> Paths)> jobs)
    {
        foreach (var (img, paths) in jobs)
        {
            try
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(img));
                using var ms = new MemoryStream();
                enc.Save(ms);
                var bytes = ms.ToArray();
                foreach (var p in paths)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    var tmp = p + ".tmp";
                    File.WriteAllBytes(tmp, bytes);
                    File.Move(tmp, p, overwrite: true);
                }
            }
            catch (Exception ex) { CrashLog.Write("Shot write", ex); }
        }
    }

    /// <summary>Obraz treści okna / elementu w rozdzielczości ekranu (zamrożony — można kodować w tle).</summary>
    internal static BitmapSource? Render(FrameworkElement el)
    {
        var w = el.ActualWidth; var h = el.ActualHeight;
        if (w < 1 || h < 1) return null;
        var dpi = VisualTreeHelper.GetDpi(el);
        var rtb = new RenderTargetBitmap((int)Math.Round(w * dpi.DpiScaleX), (int)Math.Round(h * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        // tło okna (treść bywa przezroczysta w rogach)
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle((Brush)Application.Current.FindResource("BackBrush"), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
        }
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Główne okno i widoczne odpięte okna (zminimalizowane pomijane).</summary>
    private static IReadOnlyList<FrameworkElement> AppWindows()
    {
        var list = new List<FrameworkElement>();
        if (Application.Current is not { } app) return list;
        if (app.MainWindow is { IsVisible: true } m && m.WindowState != WindowState.Minimized && m.Content is FrameworkElement mc) list.Add(mc);
        foreach (var pw in app.Windows.OfType<PanelWindow>())
            if (pw.IsVisible && pw.WindowState != WindowState.Minimized && pw.Content is FrameworkElement pc) list.Add(pc);
        return list;
    }
}
