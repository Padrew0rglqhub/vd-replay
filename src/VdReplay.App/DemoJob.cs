using System.IO;
using System.Net.Http;
using System.Windows;
using VdReplay.Core.Data;

namespace VdReplay.App;

/// <summary>
/// Dane pokazowe z agresorem (BTCUSDT, ostatni pełny tydzień, publiczne pliki Binance) — pobierane w tle, jedno naraz,
/// tylko po kliknięciu „Load demo data” (Get data albo przewodnik). „Stop” przerywa; gotowe dni zostają i są pomijane przy kolejnym starcie.
/// </summary>
internal static class DemoJob
{
    private static CancellationTokenSource? _cts;
    private static HttpClient? _http;

    /// <summary>Źródło plików dni; null = HTTP (testy / zrzuty podstawiają własne).</summary>
    public static Func<Uri, CancellationToken, Task<byte[]?>>? Fetch { get; set; }
    public static bool Running { get; private set; }
    public static string Status { get; private set; } = "";
    public static double Progress { get; private set; }
    public static DemoReport? Last { get; private set; }
    public static event Action? Changed;

    public static async Task<string?> StartAsync(bool sync = false)
    {
        if (Running) return "demo data is already loading";
        var (from, to) = BinanceDemo.LastFullWeek(DateOnly.FromDateTime(DateTime.UtcNow));
        Running = true; Last = null; Progress = 0; Status = $"{BinanceDemo.DefaultSymbol}: starting…";
        Raise();
        var cts = _cts = new CancellationTokenSource();
        var fetch = Fetch ?? Dukascopy.HttpFetcher(_http ??= BinanceDemo.CreateHttp());
        var d = new BinanceDemo(fetch);
        var prog = new Progress<DemoProgress>(p =>
        {
            Progress = Math.Clamp((double)p.DaysDone / Math.Max(1, p.DaysTotal), 0, 1);
            Status = p.Phase switch
            {
                "download" => $"{p.Symbol} · {p.Day} · downloading · day {p.DaysDone + 1} of {p.DaysTotal}",
                "convert" => $"{p.Symbol} · {p.Day} · converting · day {p.DaysDone + 1} of {p.DaysTotal}",
                "ready" => $"{p.Symbol} · {p.Day} already there",
                _ => $"{p.Symbol} · {p.Day} saved · {p.DaysDone} of {p.DaysTotal} days",
            };
            Raise();
        });
        CrashLog.Info($"binance demo: {from:yyyy-MM-dd}..{to:yyyy-MM-dd} (user action)");
        var dataDir = DataHub.DataDir;
        async Task Body()
        {
            DemoReport r;
            try { r = await Task.Run(() => d.DownloadAsync(BinanceDemo.DefaultSymbol, from, to, dataDir, prog, cts.Token)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                r = new DemoReport(); r.Errors.Add(ex.Message);
                CrashLog.Write("Binance demo", ex);
            }
            Last = r; Running = false; Progress = r.Ok ? 1 : Progress; Status = r.Summary();
            CrashLog.Info("binance demo: " + r.Summary().Replace(Environment.NewLine, " | "));
            if (r.Written.Count > 0 || r.Skipped.Count > 0) DataHub.DataAdded(BinanceDemo.DefaultSymbol);
            Raise();
        }
        if (sync) await Body(); else _ = Body();
        return null;
    }

    public static void Cancel() { _cts?.Cancel(); Status = "Stopping…"; Raise(); }

    private static void Raise()
    {
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(() => Changed?.Invoke());
        else Changed?.Invoke();
    }
}
