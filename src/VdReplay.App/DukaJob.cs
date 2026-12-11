using System.IO;
using System.Net.Http;
using System.Windows;
using VdReplay.Core.Data;

namespace VdReplay.App;

/// <summary>
/// Pobieranie Dukascopy w tle (jedno naraz): start tylko z przycisku „Download” albo z MCP — nigdy przy starcie apki.
/// Zamknięcie okna Get data nie przerywa pobierania; „Stop” przerywa, gotowe dni zostają (następny start je pomija).
/// </summary>
internal static class DukaJob
{
    private static CancellationTokenSource? _cts;
    private static HttpClient? _http;

    /// <summary>Źródło plików godzin; null = HTTP (zrzuty i testy podstawiają pliki z dysku).</summary>
    public static Func<Uri, CancellationToken, Task<byte[]?>>? Fetch { get; set; }
    public static bool Running { get; private set; }
    public static string Status { get; private set; } = "";
    public static double Progress { get; private set; }
    public static DukaReport? Last { get; private set; }
    public static string? Symbol { get; private set; }
    /// <summary>Zmiana stanu (wątek UI).</summary>
    public static event Action? Changed;

    /// <summary>Najdłuższy zakres jednego pobrania (dni).</summary>
    public const int MaxDays = 366;

    public static string? Validate(DukaSymbol? sym, DateOnly from, DateOnly to)
    {
        if (sym is null) return "pick a symbol";
        if (to < from) return "'To' is before 'From'";
        if (to.DayNumber - from.DayNumber + 1 > MaxDays) return $"at most {MaxDays} days at once";
        if (from < new DateOnly(2003, 5, 5)) return "Dukascopy tick data starts in 2003";
        return null;
    }

    /// <summary>Start pobierania; zwraca błąd albo null. <paramref name="sync"/> = czeka na koniec (zrzuty).</summary>
    public static async Task<string?> StartAsync(DukaSymbol sym, DateOnly from, DateOnly to, bool sync = false)
    {
        if (Running) return "a download is already running";
        var err = Validate(sym, from, to);
        if (err is not null) return err;
        Running = true; Symbol = sym.Name; Last = null; Progress = 0; Status = $"{sym.Name}: starting…";
        Raise();
        var cts = _cts = new CancellationTokenSource();
        var fetch = Fetch ?? Dukascopy.HttpFetcher(_http ??= Dukascopy.CreateHttp());
        var d = new Dukascopy(fetch);
        var total = Math.Max(1, to.DayNumber - from.DayNumber + 1);
        var prog = new Progress<DukaProgress>(p =>
        {
            Progress = Math.Clamp((p.DaysDone + (p.Phase == "download" ? p.Hours / 24.0 : 0)) / Math.Max(1, p.DaysTotal), 0, 1);
            Status = p.Phase switch
            {
                "download" => $"{p.Symbol} · {p.Day} · {p.Hours}/24 hours · day {p.DaysDone + 1} of {p.DaysTotal}",
                "ready" => $"{p.Symbol} · {p.Day} already downloaded",
                "empty" => $"{p.Symbol} · {p.Day} has no ticks (weekend / holiday)",
                _ => $"{p.Symbol} · {p.Day} saved · {p.DaysDone} of {p.DaysTotal} days",
            };
            Raise();
        });
        CrashLog.Info($"dukascopy: {sym.Feed} {from:yyyy-MM-dd}..{to:yyyy-MM-dd} (user action)");
        var dataDir = DataHub.DataDir;
        async Task Body()
        {
            DukaReport r;
            try { r = await Task.Run(() => d.DownloadAsync(sym, from, to, dataDir, prog, cts.Token)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                r = new DukaReport(); r.Errors.Add(ex.Message);
                CrashLog.Write("Dukascopy", ex);
            }
            Last = r; Running = false; Progress = r.Ok ? 1 : Progress; Status = r.Summary();
            CrashLog.Info("dukascopy: " + r.Summary().Replace(Environment.NewLine, " | "));
            if (r.Written.Count > 0 || r.Skipped.Count > 0) DataHub.DataAdded(sym.Name);
            Raise();
        }
        if (sync) await Body(); else _ = Body();
        return null;
    }

    /// <summary>Zrzuty: stan bez pobierania (w trakcie / po).</summary>
    internal static void ShowState(string status, double progress, bool running, DukaReport? last, string? symbol)
    {
        Status = status; Progress = progress; Running = running; Last = last; Symbol = symbol;
        Raise();
    }

    public static void Cancel() { _cts?.Cancel(); Status = "Stopping…"; Raise(); }

    private static void Raise()
    {
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(() => Changed?.Invoke());
        else Changed?.Invoke();
    }
}
