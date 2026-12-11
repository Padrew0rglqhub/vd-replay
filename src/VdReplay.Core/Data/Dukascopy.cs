using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Data;

/// <summary>
/// Symbol darmowego feedu Dukascopy. <see cref="Feed"/> = nazwa w adresie, <see cref="Name"/> = instrument w apce, <see cref="Multiplier"/> = cena = int × mnożnik.
/// <see cref="Min"/>/<see cref="Max"/> = rozsądny zakres ceny — kontrola mnożnika (zła skala zatrzymuje pobieranie zamiast zapisać śmieci).
/// </summary>
public sealed record DukaSymbol(string Name, string Feed, string Description, double Multiplier, double TickSize, double PointValue, string Currency,
    bool AllDay, string RthOpen, string RthClose, string Zone, double Min, double Max)
{
    /// <summary>Mnożnik potwierdzony próbnym pobraniem (pozostałe z publicznych opisów feedu + kontrola zakresu ceny przy każdym pobraniu).</summary>
    public bool Verified { get; init; }

    public InstrumentDef ToDef() => new()
    {
        Name = Name, Description = Description + " (Dukascopy)", TickSize = TickSize, PointValue = PointValue, Currency = Currency,
        AllDay = AllDay, RthOpen = RthOpen, RthClose = RthClose, SessionTimeZone = Zone, DataKind = "quotes", Source = "dukascopy:" + Feed,
    };
}

public sealed record DukaProgress(string Symbol, int DaysDone, int DaysTotal, string Day, int Hours, string Phase);

/// <summary>Wynik pobierania: dni zapisane / pominięte (gotowe) / puste, ticki, błędy.</summary>
public sealed class DukaReport
{
    public List<string> Written { get; } = [];
    public List<string> Skipped { get; } = [];
    public List<string> Empty { get; } = [];
    public List<string> Errors { get; } = [];
    /// <summary>Dni, których serwer nie oddał (503 itp.) mimo ponowień — następne Download pobierze tylko je.</summary>
    public List<string> Failed { get; } = [];
    public string? LastError { get; set; }
    public long Ticks { get; set; }
    public bool Cancelled { get; set; }
    public bool Ok => Errors.Count == 0 && !Cancelled;
    public string Summary() =>
        (Cancelled ? "Stopped. " : Errors.Count > 0 ? "Stopped with errors. " : Failed.Count > 0 ? "Done, with gaps. " : "Done. ")
        + $"{Written.Count} day(s) downloaded, {Skipped.Count} already there, {Empty.Count} without ticks (weekend/holiday), {Ticks:N0} ticks."
        + (Failed.Count > 0 ? Environment.NewLine + $"{Failed.Count} day(s) not downloaded — the free server was busy ({string.Join(", ", Failed.Take(6))}{(Failed.Count > 6 ? ", …" : "")}). Press Download again later to get only those." : "")
        + (Errors.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, Errors.Take(5).Select(e => "Error: " + e)) : "");
}

/// <summary>
/// Darmowe dane Dukascopy: <c>https://datafeed.dukascopy.com/datafeed/{SYM}/{YYYY}/{MM-1}/{DD}/{HH}h_ticks.bi5</c> (miesiąc od 0),
/// plik LZMA z rekordami 20 B big-endian: ms od początku godziny, ask, bid (int × mnożnik), wolumen ask, wolumen bid (float). Pusta godzina = 0 B.
/// Pobieranie tylko na żądanie usera: najwyżej <see cref="Parallel"/> zapytań naraz, ponawianie z rosnącym odstępem, ogólny User-Agent, zero danych usera.
/// Zapis: plik na dobę UTC w folderze instrumentu (format apki, cena = bid, wolumen = 1 na tick, bez agresora, kolumny bid/ask); gotowe dni są pomijane.
/// </summary>
public sealed class Dukascopy(Func<Uri, CancellationToken, Task<byte[]?>> fetch)
{
    public const string BaseUrl = "https://datafeed.dukascopy.com/datafeed/";
    public const string UserAgent = "VdReplay/1.0";
    public const int Parallel = 3;
    /// <summary>Tyle dni z rzędu z błędem serwera = przerwanie (serwer naprawdę leży); pojedyncze dni są pomijane i do ponowienia.</summary>
    public const int MaxFailsInRow = 3;
    /// <summary>Przerwa po dniu z błędem serwera, zanim spróbujemy następnego.</summary>
    public static TimeSpan FailPause { get; set; } = TimeSpan.FromSeconds(20);
    /// <summary>Pusta-dni: lista dni bez ticków (nie pobierane drugi raz); plik z '_' — pomijany przez listę dni.</summary>
    public const string EmptyDaysFile = "_dukascopy-empty-days.txt";

    public static IReadOnlyList<DukaSymbol> Symbols { get; } =
    [
        new("NAS100", "USATECHIDXUSD", "Nasdaq 100 index CFD", 0.001, 0.01, 1, "USD", false, "09:30", "16:00", "America/New_York", 2000, 100000),
        new("US500", "USA500IDXUSD", "S&P 500 index CFD", 0.001, 0.01, 1, "USD", false, "09:30", "16:00", "America/New_York", 1000, 30000),
        new("US30", "USA30IDXUSD", "Dow Jones 30 index CFD", 0.001, 0.01, 1, "USD", false, "09:30", "16:00", "America/New_York", 10000, 200000),
        new("GER40", "DEUIDXEUR", "DAX 40 index CFD", 0.001, 0.01, 1, "EUR", false, "09:00", "17:30", "Europe/Berlin", 5000, 100000),
        new("XAUUSD", "XAUUSD", "Gold spot", 0.001, 0.01, 100, "USD", false, "08:20", "13:30", "America/New_York", 500, 20000) { Verified = true },
        new("XAGUSD", "XAGUSD", "Silver spot", 0.001, 0.001, 5000, "USD", false, "08:25", "13:25", "America/New_York", 5, 500),
        new("WTI", "LIGHTCMDUSD", "WTI crude oil CFD", 0.001, 0.001, 1000, "USD", false, "09:00", "14:30", "America/New_York", 5, 500),
        new("BRENT", "BRENTCMDUSD", "Brent crude oil CFD", 0.001, 0.001, 1000, "USD", false, "09:00", "14:30", "America/New_York", 5, 500),
        new("EURUSD", "EURUSD", "Euro / US dollar", 0.00001, 0.00001, 100000, "USD", true, "00:00", "00:00", "UTC", 0.5, 2.5),
        new("GBPUSD", "GBPUSD", "British pound / US dollar", 0.00001, 0.00001, 100000, "USD", true, "00:00", "00:00", "UTC", 0.7, 3),
        new("USDJPY", "USDJPY", "US dollar / Japanese yen", 0.001, 0.001, 100000, "JPY", true, "00:00", "00:00", "UTC", 50, 400),
        new("USDCHF", "USDCHF", "US dollar / Swiss franc", 0.00001, 0.00001, 100000, "CHF", true, "00:00", "00:00", "UTC", 0.4, 2),
        new("AUDUSD", "AUDUSD", "Australian dollar / US dollar", 0.00001, 0.00001, 100000, "USD", true, "00:00", "00:00", "UTC", 0.3, 1.5),
        new("USDCAD", "USDCAD", "US dollar / Canadian dollar", 0.00001, 0.00001, 100000, "CAD", true, "00:00", "00:00", "UTC", 0.8, 2.2),
        new("BTCUSD", "BTCUSD", "Bitcoin / US dollar", 0.1, 0.1, 1, "USD", true, "00:00", "00:00", "UTC", 1000, 2000000),
    ];

    public static DukaSymbol? Find(string? s) => Symbols.FirstOrDefault(x =>
        string.Equals(x.Name, s, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Feed, s, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adres pliku godziny (miesiąc liczony od 0).</summary>
    public static Uri HourUrl(string feed, DateTime hourUtc) =>
        new($"{BaseUrl}{feed}/{hourUtc.Year:D4}/{hourUtc.Month - 1:D2}/{hourUtc.Day:D2}/{hourUtc.Hour:D2}h_ticks.bi5");

    /// <summary>Tick z pliku godziny: czas µs UTC, bid, ask, wolumeny.</summary>
    public readonly record struct Tick(long Us, double Bid, double Ask, float BidVol, float AskVol);

    /// <summary>Dekoduje plik .bi5 godziny (LZMA → rekordy 20 B big-endian). Pusty plik = brak ticków.</summary>
    public static List<Tick> DecodeHour(byte[] bi5, DateTime hourUtc, double multiplier)
    {
        var res = new List<Tick>();
        if (bi5.Length == 0) return res;
        var raw = Lzma.Decode(bi5);
        if (raw.Length % 20 != 0) throw new InvalidDataException($"bi5: {raw.Length} bytes is not a multiple of 20");
        var baseUs = (DateTime.SpecifyKind(hourUtc, DateTimeKind.Utc) - DateTime.UnixEpoch).Ticks / 10;
        for (var o = 0; o < raw.Length; o += 20)
        {
            var s = raw.AsSpan(o, 20);
            var ms = BinaryPrimitives.ReadUInt32BigEndian(s);
            var ask = BinaryPrimitives.ReadUInt32BigEndian(s[4..]) * multiplier;
            var bid = BinaryPrimitives.ReadUInt32BigEndian(s[8..]) * multiplier;
            var av = BinaryPrimitives.ReadSingleBigEndian(s[12..]);
            var bv = BinaryPrimitives.ReadSingleBigEndian(s[16..]);
            res.Add(new Tick(baseUs + ms * 1000L, Math.Round(bid, 6), Math.Round(ask, 6), bv, av));
        }
        return res;
    }

    /// <summary>
    /// Pobiera dni [from, to] (UTC) symbolu do <c>&lt;data&gt;/tiki/&lt;NAME&gt;</c> i zakłada JSON instrumentu, jeśli go nie ma.
    /// Dzień dzisiejszy i przyszłe są pomijane (niepełne). Przerwanie zostawia gotowe dni — następne uruchomienie je pomija (wznowienie).
    /// </summary>
    public async Task<DukaReport> DownloadAsync(DukaSymbol sym, DateOnly from, DateOnly to, string dataDir, IProgress<DukaProgress>? progress = null,
        CancellationToken ct = default, DateOnly? todayUtc = null, Func<TimeSpan, CancellationToken, Task>? pause = null)
    {
        var rep = new DukaReport();
        var today = todayUtc ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (to >= today) to = today.AddDays(-1);
        if (from > to) { rep.Errors.Add("no complete days in this range (today is not finished yet)"); return rep; }

        if (Instrument.Find(sym.Name) is not { IsUser: true })
        {
            var err = InstrumentCatalog.Save(dataDir, sym.ToDef());
            if (err is not null) { rep.Errors.Add("instrument: " + err); return rep; }
        }
        var inst = Instrument.Find(sym.Name)!;
        var dir = inst.TickDir(dataDir);
        Directory.CreateDirectory(dir);
        var emptyPath = Path.Combine(dir, EmptyDaysFile);
        var empty = File.Exists(emptyPath) ? File.ReadAllLines(emptyPath).Select(l => l.Trim()).Where(l => l.Length == 10).ToHashSet() : [];

        var days = new List<DateOnly>();
        for (var d = from; d <= to; d = d.AddDays(1)) days.Add(d);
        var failsInRow = 0;
        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            var name = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (ct.IsCancellationRequested) { rep.Cancelled = true; break; }
            var path = Path.Combine(dir, name + ".parquet");
            if (File.Exists(path)) { rep.Skipped.Add(name); progress?.Report(new(sym.Name, i + 1, days.Count, name, 24, "ready")); continue; }
            if (empty.Contains(name)) { rep.Empty.Add(name); progress?.Report(new(sym.Name, i + 1, days.Count, name, 24, "empty")); continue; }

            var hours = new List<Tick>[24];
            var done = 0;
            try
            {
                using var gate = new SemaphoreSlim(Parallel);
                var tasks = Enumerable.Range(0, 24).Select(async h =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var hour = day.ToDateTime(new TimeOnly(h, 0), DateTimeKind.Utc);
                        var bytes = await fetch(HourUrl(sym.Feed, hour), ct).ConfigureAwait(false) ?? [];
                        hours[h] = DecodeHour(bytes, hour, sym.Multiplier);
                        progress?.Report(new(sym.Name, i, days.Count, name, Interlocked.Increment(ref done), "download"));
                    }
                    finally { gate.Release(); }
                }).ToArray();
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { rep.Cancelled = true; break; }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or TimeoutException)
            {
                // serwer zajęty / sieć: dzień zostaje do ponowienia, idziemy dalej po przerwie; dopiero kilka dni z rzędu = stop
                rep.Failed.Add(name);
                rep.LastError = ex.Message;
                if (++failsInRow >= MaxFailsInRow)
                {
                    rep.Errors.Add($"the server keeps refusing ({ex.Message}) — {MaxFailsInRow} days in a row failed; try again later, Download continues where it stopped");
                    break;
                }
                progress?.Report(new(sym.Name, i + 1, days.Count, name, 0, "retry later"));
                try { await (pause ?? Task.Delay)(FailPause, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { rep.Cancelled = true; break; }
                continue;
            }
            failsInRow = 0;

            var all = hours.SelectMany(x => x).ToList();
            if (all.Count == 0)
            {
                rep.Empty.Add(name);
                File.AppendAllLines(emptyPath, [name]);
                progress?.Report(new(sym.Name, i + 1, days.Count, name, 24, "empty"));
                continue;
            }
            var bad = all.FirstOrDefault(t => t.Bid < sym.Min || t.Bid > sym.Max || t.Ask < t.Bid * 0.5);
            if (bad.Us != 0)
            {
                rep.Errors.Add($"{name}: price {bad.Bid.ToString(CultureInfo.InvariantCulture)} is outside the expected range {sym.Min}–{sym.Max} for {sym.Name} — price scale check failed, nothing saved");
                break;
            }
            all.Sort((a, b) => a.Us.CompareTo(b.Us));
            var n = all.Count;
            var t = new long[n]; var p = new double[n]; var v = new long[n]; var g = new byte[n]; var bid = new double[n]; var ask = new double[n];
            for (var k = 0; k < n; k++) { t[k] = all[k].Us; p[k] = all[k].Bid; v[k] = 1; bid[k] = all[k].Bid; ask[k] = all[k].Ask; }
            TickWriter.WriteDay(path, t, p, v, g, 0, n, bid, ask);
            rep.Written.Add(name);
            rep.Ticks += n;
            progress?.Report(new(sym.Name, i + 1, days.Count, name, 24, "saved"));
        }
        return rep;
    }

    /// <summary>
    /// Pobieranie przez HTTP: ogólny User-Agent, limit czasu, ponawianie (503/429/5xx/zerwane połączenie) z odstępem 1, 2, 4, 8 s.
    /// 404 = brak pliku godziny (traktowany jak pusta godzina).
    /// </summary>
    public static Func<Uri, CancellationToken, Task<byte[]?>> HttpFetcher(HttpClient http, int retries = 7, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        delay ??= Task.Delay;
        return async (uri, ct) =>
        {
            for (var a = 0; ; a++)
            {
                try
                {
                    using var resp = await http.GetAsync(uri, ct).ConfigureAwait(false);
                    if (resp.StatusCode == HttpStatusCode.NotFound) return [];
                    if (resp.IsSuccessStatusCode) return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    var retry = resp.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway
                        or HttpStatusCode.GatewayTimeout or HttpStatusCode.InternalServerError;
                    if (!retry || a >= retries) throw new HttpRequestException($"server answered {(int)resp.StatusCode} for {uri.AbsolutePath}", null, resp.StatusCode);
                }
                catch (Exception ex) when ((ex is HttpRequestException { StatusCode: null } || ex is TaskCanceledException && !ct.IsCancellationRequested) && a < retries) { }
                await delay(TimeSpan.FromSeconds(Math.Min(30, 1 << a)), ct).ConfigureAwait(false);   // 1, 2, 4, 8, 16, 30, 30 s
            }
        };
    }

    /// <summary>Klient HTTP apki: ogólny User-Agent („VdReplay/1.0”), bez ciasteczek, limit 30 s na plik.</summary>
    public static HttpClient CreateHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { UseCookies = false, AutomaticDecompression = DecompressionMethods.None }) { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return h;
    }
}
