using System.Globalization;
using System.IO.Compression;
using System.Text;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Data;

public sealed record DemoProgress(string Symbol, int DaysDone, int DaysTotal, string Day, string Phase);

/// <summary>Wynik pobierania danych pokazowych: dni zapisane / pominięte (gotowe), transakcje, błędy.</summary>
public sealed class DemoReport
{
    public List<string> Written { get; } = [];
    public List<string> Skipped { get; } = [];
    public List<string> Empty { get; } = [];
    public List<string> Errors { get; } = [];
    public long Ticks { get; set; }
    public bool Cancelled { get; set; }
    public bool Ok => Errors.Count == 0 && !Cancelled;
    public string Summary() =>
        (Cancelled ? "Stopped. " : Errors.Count > 0 ? "Stopped with errors. " : "Done. ")
        + $"{Written.Count} day(s) downloaded, {Skipped.Count} already there, {Empty.Count} without data, {Ticks:N0} trades."
        + (Errors.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, Errors.Take(3).Select(e => "Error: " + e)) : "");
}

/// <summary>
/// Dane pokazowe z agresorem: publiczne pliki dzienne aggTrades (zip z CSV) z archiwum data.binance.vision, np.
/// <c>https://data.binance.vision/data/spot/daily/aggTrades/BTCUSDT/BTCUSDT-aggTrades-2026-12-08.zip</c>.
/// Kolumny CSV: id, price, quantity, first_id, last_id, transact_time (ms albo µs), is_buyer_maker (+ ewentualnie is_best_match).
/// <c>is_buyer_maker = true</c> → kupujący był stroną pasywną, więc AGRESOR SPRZEDAJE (S); false → agresor kupuje (K).
/// Pobieranie tylko na żądanie usera, sekwencyjnie (jeden plik naraz), z ponawianiem; wynik: plik na dobę UTC w formacie apki, rodzaj „trades”.
/// Ilość w BTC zapisujemy jako całkowity wolumen w jednostkach <see cref="LotSize"/> (min. 1), bo kolumna wolumenu to liczba całkowita.
/// </summary>
public sealed class BinanceDemo(Func<Uri, CancellationToken, Task<byte[]?>> fetch)
{
    public const string BaseUrl = "https://data.binance.vision/data/spot/daily/aggTrades/";
    public const string UserAgent = "VdReplay/1.0";
    public const string DefaultSymbol = "BTCUSDT";
    /// <summary>1 kontrakt w apce = tyle BTC.</summary>
    public const double LotSize = 0.001;

    public static Uri DayUrl(string symbol, DateOnly day) =>
        new($"{BaseUrl}{symbol}/{symbol}-aggTrades-{day:yyyy-MM-dd}.zip");

    /// <summary>Ostatni pełny tydzień (poniedziałek–niedziela) przed bieżącym tygodniem UTC.</summary>
    public static (DateOnly From, DateOnly To) LastFullWeek(DateOnly todayUtc)
    {
        var sinceMonday = ((int)todayUtc.DayOfWeek + 6) % 7;
        var monday = todayUtc.AddDays(-sinceMonday);
        return (monday.AddDays(-7), monday.AddDays(-1));
    }

    public static InstrumentDef Def(string symbol = DefaultSymbol) => new()
    {
        Name = symbol,
        Description = "Bitcoin / Tether spot, Binance trades with buy/sell side (1 lot = 0.001 BTC)",
        TickSize = 0.01, PointValue = LotSize, Currency = "USDT",
        AllDay = true, RthOpen = "00:00", RthClose = "00:00", SessionTimeZone = "UTC",
        DataKind = "trades", Source = "binance-vision:" + symbol,
    };

    /// <summary>Dzienne dane po konwersji (kolejność czasu, agresor K/S jako <see cref="TickDay.AggrBuy"/>/<see cref="TickDay.AggrSell"/>).</summary>
    public sealed class DayData(long[] t, double[] p, long[] v, byte[] g)
    {
        public long[] TimeUs { get; } = t;
        public double[] Price { get; } = p;
        public long[] Volume { get; } = v;
        public byte[] Aggressor { get; } = g;
        public int Count => TimeUs.Length;
    }

    /// <summary>Zip dnia → ticki. Błąd formatu = <see cref="InvalidDataException"/>.</summary>
    public static DayData ParseZip(byte[] zip)
    {
        using var za = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var entry = za.Entries.FirstOrDefault(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException("zip has no CSV file");
        using var s = entry.Open();
        return ParseCsv(s);
    }

    public static DayData ParseCsv(Stream csv)
    {
        var t = new List<long>(); var p = new List<double>(); var v = new List<long>(); var g = new List<byte>();
        using var rd = new StreamReader(csv, Encoding.UTF8);
        string? line; var n = 0;
        while ((line = rd.ReadLine()) is not null)
        {
            n++;
            if (line.Length == 0) continue;
            var f = line.Split(',');
            if (f.Length < 7) throw new InvalidDataException($"line {n}: expected at least 7 columns");
            // wiersz nagłówka (nowsze pliki): pierwsza kolumna nie jest liczbą
            if (!long.TryParse(f[0], NumberStyles.None, CultureInfo.InvariantCulture, out _)) { if (n == 1) continue; throw new InvalidDataException($"line {n}: bad id"); }
            if (!double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var price) || !double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var qty)
                || !long.TryParse(f[5], NumberStyles.None, CultureInfo.InvariantCulture, out var ts))
                throw new InvalidDataException($"line {n}: bad number");
            byte side;
            if (f[6].Equals("true", StringComparison.OrdinalIgnoreCase)) side = TickDay.AggrSell;
            else if (f[6].Equals("false", StringComparison.OrdinalIgnoreCase)) side = TickDay.AggrBuy;
            else throw new InvalidDataException($"line {n}: bad is_buyer_maker '{f[6]}'");
            t.Add(ToMicros(ts)); p.Add(price); v.Add(Math.Max(1, (long)Math.Round(qty / LotSize))); g.Add(side);
        }
        var tt = t.ToArray(); var pp = p.ToArray(); var vv = v.ToArray(); var gg = g.ToArray();
        // plik jest po id, czas zwykle rosnący; przy odstępstwie sortujemy stabilnie
        var sorted = true;
        for (var i = 1; i < tt.Length; i++) if (tt[i] < tt[i - 1]) { sorted = false; break; }
        if (!sorted)
        {
            var idx = Enumerable.Range(0, tt.Length).OrderBy(i => tt[i]).ToArray();
            tt = idx.Select(i => tt[i]).ToArray(); pp = idx.Select(i => pp[i]).ToArray(); vv = idx.Select(i => vv[i]).ToArray(); gg = idx.Select(i => gg[i]).ToArray();
        }
        return new DayData(tt, pp, vv, gg);
    }

    /// <summary>Czas ms (13 cyfr) albo µs (16 cyfr, pliki od 2025) → µs.</summary>
    public static long ToMicros(long ts) => ts >= 100_000_000_000_000 ? ts : ts * 1000;

    /// <summary>Pobiera dni [from, to] (UTC) do <c>&lt;data&gt;/tiki/&lt;symbol&gt;</c> i zakłada JSON instrumentu. Gotowe dni są pomijane; dziś i przyszłość — nie.</summary>
    public async Task<DemoReport> DownloadAsync(string symbol, DateOnly from, DateOnly to, string dataDir, IProgress<DemoProgress>? progress = null,
        CancellationToken ct = default, DateOnly? todayUtc = null)
    {
        var rep = new DemoReport();
        var today = todayUtc ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (to >= today) to = today.AddDays(-1);
        if (from > to) { rep.Errors.Add("no complete days in this range"); return rep; }

        if (Instrument.Find(symbol) is not { IsUser: true })
        {
            var err = InstrumentCatalog.Save(dataDir, Def(symbol));
            if (err is not null) { rep.Errors.Add("instrument: " + err); return rep; }
        }
        var dir = Instrument.Find(symbol)!.TickDir(dataDir);
        Directory.CreateDirectory(dir);

        var total = to.DayNumber - from.DayNumber + 1;
        var i = 0;
        for (var day = from; day <= to; day = day.AddDays(1), i++)
        {
            var name = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (ct.IsCancellationRequested) { rep.Cancelled = true; break; }
            var path = Path.Combine(dir, name + ".parquet");
            if (File.Exists(path)) { rep.Skipped.Add(name); progress?.Report(new(symbol, i + 1, total, name, "ready")); continue; }
            try
            {
                progress?.Report(new(symbol, i, total, name, "download"));
                var bytes = await fetch(DayUrl(symbol, day), ct).ConfigureAwait(false) ?? [];
                if (bytes.Length == 0) { rep.Empty.Add(name); progress?.Report(new(symbol, i + 1, total, name, "empty")); continue; }
                progress?.Report(new(symbol, i, total, name, "convert"));
                var d = await Task.Run(() => ParseZip(bytes), ct).ConfigureAwait(false);
                if (d.Count == 0) { rep.Empty.Add(name); continue; }
                TickWriter.WriteDay(path, d.TimeUs, d.Price, d.Volume, d.Aggressor, 0, d.Count);
                rep.Written.Add(name); rep.Ticks += d.Count;
                progress?.Report(new(symbol, i + 1, total, name, "saved"));
            }
            catch (OperationCanceledException) { rep.Cancelled = true; break; }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or TimeoutException)
            {
                rep.Errors.Add($"{name}: {ex.Message}");   // sekwencyjnie i grzecznie: po błędzie mimo ponowień zatrzymujemy się, gotowe dni zostają
                break;
            }
        }
        return rep;
    }

    /// <summary>Klient HTTP: ogólny User-Agent, bez ciasteczek, limit 3 min na plik (dzień BTC to kilkadziesiąt MB).</summary>
    public static HttpClient CreateHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { Timeout = TimeSpan.FromMinutes(3) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return h;
    }
}
