using System.Globalization;
using Parquet;
using Parquet.Schema;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Data;

/// <summary>Opcje importu pliku ticków.</summary>
public sealed class ImportOptions
{
    /// <summary>Strefa czasu w pliku, gdy czas nie ma przesunięcia (IANA/Windows); null = UTC.</summary>
    public string? TimeZone { get; set; }
    /// <summary>Kwotowania bez kolumny ceny: cena = "bid" (domyślnie) albo "mid".</summary>
    public string PriceFrom { get; set; } = "bid";
    /// <summary>Nadpisywanie istniejących plików dni (false = dzień z plikiem pomijany z ostrzeżeniem).</summary>
    public bool Overwrite { get; set; } = true;
}

/// <summary>Raport importu (także samej walidacji): dni, zakres, liczba ticków, błędy i ostrzeżenia.</summary>
public sealed class ImportReport
{
    public bool Ok => Errors.Count == 0;
    public List<string> Errors { get; } = [];
    public List<string> Warnings { get; } = [];
    public SortedDictionary<string, long> Days { get; } = new(StringComparer.Ordinal);
    public long Ticks { get; set; }
    public long FirstUs { get; set; } = long.MaxValue;
    public long LastUs { get; set; } = long.MinValue;
    public bool HasAggressor { get; set; }
    public bool HasBidAsk { get; set; }
    public double? SuggestedTick { get; set; }
    public List<string> Written { get; } = [];
    public string? Instrument { get; set; }
    public string? TargetDir { get; set; }

    public string First => FirstUs == long.MaxValue ? "" : DateTime.UnixEpoch.AddTicks(FirstUs * 10).ToString("yyyy-MM-dd HH:mm:ss.fff' UTC'", CultureInfo.InvariantCulture);
    public string Last => LastUs == long.MinValue ? "" : DateTime.UnixEpoch.AddTicks(LastUs * 10).ToString("yyyy-MM-dd HH:mm:ss.fff' UTC'", CultureInfo.InvariantCulture);

    /// <summary>Raport po ludzku (kilka linii).</summary>
    public string Summary()
    {
        var l = new List<string>();
        if (Ok) l.Add($"{(Written.Count > 0 ? "Imported" : "Checked")}: {Ticks:N0} ticks, {Days.Count} day(s), {First} → {Last}" + (Instrument is null ? "" : $" · {Instrument}"));
        else l.Add("Not imported — fix the file and try again:");
        l.AddRange(Errors.Select(e => "Error: " + e));
        l.AddRange(Warnings.Select(w => "! " + w));
        return string.Join(Environment.NewLine, l);
    }
}

/// <summary>
/// Import pliku ticków (CSV albo parquet) do formatu apki: walidacja (czas, kolejność, ceny), potem plik na dobę UTC w folderze instrumentu.
/// Dwa przejścia po pliku (sprawdzenie, zapis) — w pamięci jest najwyżej jeden dzień. Źródło nigdy nie jest zmieniane ani kasowane.
/// Kolumny rozpoznawane po nazwie (wielkość liter bez znaczenia) — lista w <c>docs/DATA-FORMAT.md</c>.
/// </summary>
public static class TickImport
{
    public static readonly string[] TimeNames = ["czas", "time", "timestamp", "ts", "datetime", "date_time", "ts_event", "gmt time", "utc"];
    public static readonly string[] PriceNames = ["cena", "price", "last", "last_price", "trade_price"];
    public static readonly string[] BidNames = ["bid", "bid_price", "bidprice"];
    public static readonly string[] AskNames = ["ask", "ask_price", "askprice", "offer"];
    public static readonly string[] VolNames = ["wolumen", "volume", "size", "qty", "quantity", "vol"];
    public static readonly string[] AggrNames = ["agresor", "aggressor", "side", "aggressor_side"];
    private const int MaxErrors = 8;
    private static readonly long MinUs = (new DateTime(1990, 1, 1) - DateTime.UnixEpoch).Ticks / 10;

    /// <summary>Wiersz źródła po rozpoznaniu kolumn (Line = numer linii CSV albo wiersza parquet, od 1 dla danych).</summary>
    private struct Row
    {
        public long Us; public double Price, Bid, Ask; public long Vol; public byte Aggr; public long Line;
        public string? Error;
    }

    /// <summary>Tylko sprawdza plik (nic nie zapisuje).</summary>
    public static ImportReport Check(string source, ImportOptions? o = null, CancellationToken ct = default)
    {
        o ??= new();
        var r = new ImportReport();
        Scan(source, o, r, null, ct);
        return r;
    }

    /// <summary>
    /// Import do instrumentu usera <paramref name="name"/> (musi istnieć albo <paramref name="def"/> go założy).
    /// Wbudowane (NQ/MNQ, ES, MGC): tylko gdy apka NIE ma osobnego archiwum CME (<paramref name="archiveRoot"/> = <paramref name="dataDir"/>, np. nowy user) —
    /// wtedy pliki idą do &lt;data&gt;/tiki/&lt;DataName&gt; ze specyfikacją wbudowaną; przy osobnym archiwum (tylko do odczytu) błąd.
    /// Najpierw pełna walidacja — przy błędzie nic nie jest zapisane.
    /// </summary>
    public static ImportReport Run(string source, string dataDir, string name, InstrumentDef? def = null, ImportOptions? o = null, CancellationToken ct = default, string? archiveRoot = null)
    {
        o ??= new();
        var r = new ImportReport { Instrument = name };
        // wbudowany tylko, gdy jest na liście (ma dane w archiwum); inaczej nazwa MNQ/ES/MES/MGC… = zwykły instrument usera z gotowymi ustawieniami
        var builtin = Charting.Instrument.Builtin.FirstOrDefault(b => Charting.Instrument.IsVisibleBuiltin(b)
            && (string.Equals(b.UiName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(b.DataName, name, StringComparison.OrdinalIgnoreCase)));
        if (builtin is not null && !BuiltinWritable(dataDir, archiveRoot))
        { r.Errors.Add($"'{name}' is a built-in instrument and reads your CME archive ({archiveRoot ?? "read only"}) — import into your own instrument name"); return r; }
        if (!File.Exists(source)) { r.Errors.Add($"file not found: {source}"); return r; }

        // szybka ścieżka: plik dnia już w formacie apki (parquet czas/cena/wolumen, nazwa = data) → sprawdzenie szybkim czytnikiem + kopia pliku
        var native = o.TimeZone is null or "UTC" ? TryNative(source, r) : null;
        if (native is null) Scan(source, o, r, null, ct);
        if (!r.Ok) return r;
        if (r.Ticks == 0) { r.Errors.Add("no data rows"); return r; }

        var inst = builtin ?? Charting.Instrument.Find(name);
        if (builtin is not null)
        {
            r.Instrument = builtin.UiName;
            if (!r.HasAggressor) r.Warnings.Add($"{builtin.UiName} expects trades with an aggressor side — this file has none, so footprint and delta will be empty for these days");
        }
        else if (inst is null || !inst.IsUser)
        {
            def ??= InstrumentCatalog.Preset(name);
            if (def is null) { r.Errors.Add($"unknown instrument '{name}' — give its tick size and point value (instrument definition)"); return r; }
            def.Name = name;
            if (string.IsNullOrWhiteSpace(def.DataKind)) def.DataKind = r.HasAggressor ? "trades" : "quotes";
            if (!(def.TickSize > 0) && r.SuggestedTick is { } st) def.TickSize = st;
            var err = InstrumentCatalog.Save(dataDir, def);
            if (err is not null) { r.Errors.Add("instrument: " + err); return r; }
            inst = Charting.Instrument.Find(name)!;
        }
        else if (inst.HasTradeData && !r.HasAggressor)
            r.Warnings.Add($"{name} is a 'trades' instrument but the file has no aggressor column — footprint and delta will be empty for these days");

        var dir = inst!.TickDir(dataDir);   // wbudowany albo założony/istniejący instrument usera — oba ustawione wyżej
        r.TargetDir = dir;
        var full = Path.GetFullPath(source);
        if (full.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        { r.Errors.Add("the source file is inside the instrument's data folder — copy it somewhere else first"); return r; }

        if (native is { } nd)
        {
            var path = Path.Combine(dir, nd + ".parquet");
            if (File.Exists(path) && !o.Overwrite) { r.Warnings.Add($"{nd}: file exists, skipped"); return r; }
            if (File.Exists(path)) r.Warnings.Add($"{nd}: replaced the existing file");
            Directory.CreateDirectory(dir);
            File.Copy(source, path, overwrite: true);
            r.Written.Add(path);
            return r;
        }

        var check = new ImportReport();
        Scan(source, o, check, (day, d) =>
        {
            var path = Path.Combine(dir, day + ".parquet");
            if (File.Exists(path) && !o.Overwrite) { r.Warnings.Add($"{day}: file exists, skipped"); return; }
            if (File.Exists(path)) r.Warnings.Add($"{day}: replaced the existing file");
            TickWriter.WriteDay(path, d.T.ToArray(), d.P.ToArray(), d.V.ToArray(), d.A.ToArray(), 0, d.T.Count,
                r.HasBidAsk ? d.B.ToArray() : null, r.HasBidAsk ? d.K.ToArray() : null);
            r.Written.Add(path);
        }, ct);
        return r;
    }

    /// <summary>
    /// Plik w natywnym formacie apki (parquet z kolumnami czas/cena/wolumen, nazwa YYYY-MM-DD)? Jeśli tak — wypełnia raport i zwraca dzień; null = zwykły import.
    /// Sprawdza tylko nagłówek (kolumny, liczba wierszy) — jak stara platforma; plik jest kopiowany 1:1.
    /// </summary>
    private static string? TryNative(string source, ImportReport r)
    {
        if (!string.Equals(Path.GetExtension(source), ".parquet", StringComparison.OrdinalIgnoreCase)) return null;
        var stem = Path.GetFileNameWithoutExtension(source);
        if (!DateOnly.TryParseExact(stem, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return null;
        // tylko nagłówek parquet (schemat + liczba wierszy) — bez czytania danych; replay i tak sortuje i czyści przy odczycie (TickFiles.Read)
        long rows;
        bool aggr;
        try
        {
            using var fs = File.OpenRead(source);
            var reader = ParquetReader.CreateAsync(fs).GetAwaiter().GetResult();   // zamyka się razem ze strumieniem
            var names = reader.Schema.GetDataFields().Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            if (!names.Contains("czas") || !names.Contains("cena") || !names.Contains("wolumen")) return null;   // nie nasz format → zwykły import
            aggr = names.Contains("agresor");
            rows = 0;
            for (var g = 0; g < reader.RowGroupCount; g++) rows += reader.RowGroups[g].RowCount;
        }
        catch (Exception) { return null; }
        if (rows == 0) { r.Errors.Add("no data rows"); return stem; }
        r.Ticks = rows; r.Days[stem] = rows;
        r.FirstUs = (day.ToDateTime(TimeOnly.MinValue) - DateTime.UnixEpoch).Ticks / 10;
        r.LastUs = (day.ToDateTime(new TimeOnly(23, 59, 59)) - DateTime.UnixEpoch).Ticks / 10;
        r.HasAggressor = aggr;
        return stem;
    }

    /// <summary>Czy wbudowane instrumenty piszą do &lt;data&gt; (brak osobnego archiwum CME).</summary>
    public static bool BuiltinWritable(string dataDir, string? archiveRoot) =>
        archiveRoot is not null && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(archiveRoot)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir)), StringComparison.OrdinalIgnoreCase);

    private sealed class DayBuf
    {
        public readonly List<long> T = []; public readonly List<double> P = [], B = [], K = []; public readonly List<long> V = []; public readonly List<byte> A = [];
        public void Clear() { T.Clear(); P.Clear(); B.Clear(); K.Clear(); V.Clear(); A.Clear(); }
    }

    /// <summary>Przejście po pliku: walidacja + statystyki do <paramref name="r"/>; z <paramref name="flush"/> = zapis dzień po dniu.</summary>
    private static void Scan(string source, ImportOptions o, ImportReport r, Action<string, DayBuf>? flush, CancellationToken ct)
    {
        IEnumerable<Row> rows;
        try { rows = source.EndsWith(".parquet", StringComparison.OrdinalIgnoreCase) ? ParquetRows(source, o, r) : CsvRows(source, o, r); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { r.Errors.Add(ex.Message); return; }

        var buf = new DayBuf(); string? day = null;
        long prev = long.MinValue, prevLine = 0, bidAboveAsk = 0, sameTimeRun = 0;
        var sample = new List<double>(4096);
        try
        {
            foreach (var x in rows)
            {
                if ((r.Ticks & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                if (x.Error is not null) { if (r.Errors.Count < MaxErrors) r.Errors.Add($"row {x.Line}: {x.Error}"); if (r.Errors.Count >= MaxErrors) break; continue; }
                string? e = null;
                if (x.Us < MinUs || x.Us > (DateTime.UtcNow.AddDays(2) - DateTime.UnixEpoch).Ticks / 10) e = $"time {Iso(x.Us)} is out of range (wrong unit or time zone?)";
                else if (x.Us < prev) e = $"rows are not sorted by time ({Iso(x.Us)} after {Iso(prev)} in row {prevLine}) — sort the file by time first";
                else if (!(x.Price > 0) || double.IsInfinity(x.Price)) e = $"price must be > 0 (got {x.Price.ToString(CultureInfo.InvariantCulture)})";
                else if (x.Vol < 0) e = $"volume must be >= 0 (got {x.Vol})";
                if (e is not null) { if (r.Errors.Count < MaxErrors) r.Errors.Add($"row {x.Line}: {e}"); if (r.Errors.Count >= MaxErrors) break; continue; }
                if (x.Us == prev) sameTimeRun++;
                prev = x.Us; prevLine = x.Line;
                if (r.HasBidAsk && x.Bid > x.Ask) bidAboveAsk++;
                r.Ticks++;
                if (x.Us < r.FirstUs) r.FirstUs = x.Us;
                if (x.Us > r.LastUs) r.LastUs = x.Us;
                if (sample.Count < 4096) sample.Add(x.Price);
                var dn = TickWriter.DayName(x.Us);
                if (dn != day)
                {
                    if (day is not null && flush is not null && r.Errors.Count == 0) { flush(day, buf); buf.Clear(); }
                    day = dn;
                }
                r.Days[dn] = r.Days.GetValueOrDefault(dn) + 1;
                if (flush is not null) { buf.T.Add(x.Us); buf.P.Add(x.Price); buf.V.Add(x.Vol); buf.A.Add(x.Aggr); if (r.HasBidAsk) { buf.B.Add(x.Bid); buf.K.Add(x.Ask); } }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException) { r.Errors.Add(ex.Message); }
        if (day is not null && flush is not null && r.Errors.Count == 0) flush(day, buf);
        if (r.Errors.Count >= MaxErrors) r.Errors.Add($"stopped after {MaxErrors} errors");
        if (bidAboveAsk > 0) r.Warnings.Add($"{bidAboveAsk:N0} rows with bid above ask");
        if (r.Ticks > 0 && r.Days.Count > 0 && r.Days.Keys.Any(d => DateOnly.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayOfWeek == DayOfWeek.Saturday))
            r.Warnings.Add("some ticks fall on a Saturday (UTC) — check the time zone of the file");
        r.SuggestedTick = GuessTick(sample);
    }

    /// <summary>Najmniejszy krok między różnymi cenami próbki (zaokrąglony do 1, 2 albo 5 × 10^k) — podpowiedź tick size.</summary>
    public static double? GuessTick(List<double> prices)
    {
        var d = prices.Distinct().Order().ToArray();
        var min = double.MaxValue;
        for (var i = 1; i < d.Length; i++) { var x = d[i] - d[i - 1]; if (x > 1e-12 && x < min) min = x; }
        if (min == double.MaxValue) return null;
        var e = Math.Pow(10, Math.Floor(Math.Log10(min) + 1e-9));
        foreach (var m in new[] { 1.0, 2.0, 2.5, 5.0, 10.0 }) if (min <= m * e * 1.0001) return Math.Round(m * e, 10);
        return Math.Round(min, 10);
    }

    private static string Iso(long us) => DateTime.UnixEpoch.AddTicks(us * 10).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    // ───────────────────────── CSV ─────────────────────────

    private static IEnumerable<Row> CsvRows(string path, ImportOptions o, ImportReport r)
    {
        var tz = Zone(o);
        using var sr = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
        var header = sr.ReadLine() ?? throw new InvalidDataException("the file is empty");
        var sep = header.Count(c => c == ';') > header.Count(c => c == ',') ? ';' : header.Contains('\t') && !header.Contains(',') ? '\t' : ',';
        var cols = header.Split(sep).Select(h => h.Trim().Trim('"').ToLowerInvariant()).ToArray();
        var map = Map(cols, r);
        long line = 1;
        string? s;
        while ((s = sr.ReadLine()) is not null)
        {
            line++;
            if (s.Length == 0) continue;
            var f = s.Split(sep);
            yield return Parse(i => i < f.Length ? f[i].Trim().Trim('"') : "", map, o, tz, line);
        }
    }

    private sealed record ColMap(int Time, int Date, int Price, int Bid, int Ask, int Vol, int Aggr);

    private static ColMap Map(string[] cols, ImportReport r)
    {
        int Find(string[] names) => Array.FindIndex(cols, c => names.Contains(c));
        var time = Find(TimeNames); var date = Array.IndexOf(cols, "date");
        if (time < 0 && date >= 0) { time = date; date = -1; }               // jedna kolumna „date” z pełnym czasem
        else if (date >= 0 && cols[time] != "time") date = -1;               // osobne „date” + „time” są sklejane
        var price = Find(PriceNames); var bid = Find(BidNames); var ask = Find(AskNames);
        var vol = Find(VolNames); var aggr = Find(AggrNames);
        var found = string.Join(", ", cols);
        if (time < 0) throw new InvalidDataException($"no time column (expected one of: {string.Join(", ", TimeNames)}); found: {found}");
        if (price < 0 && (bid < 0 || ask < 0)) throw new InvalidDataException($"no price column (expected price, or bid and ask); found: {found}");
        r.HasBidAsk = bid >= 0 && ask >= 0;
        r.HasAggressor = aggr >= 0;
        if (vol < 0) r.Warnings.Add("no volume column — each tick counts as volume 1 (tick volume)");
        if (aggr < 0) r.Warnings.Add("no aggressor/side column — quotes or trades without side: footprint, delta and CVD are not available");
        return new ColMap(time, date, price, bid, ask, vol, aggr);
    }

    private static Row Parse(Func<int, string> f, ColMap m, ImportOptions o, TimeZoneInfo? tz, long line)
    {
        var x = new Row { Line = line, Vol = 1 };
        var ts = m.Date >= 0 ? f(m.Date) + " " + f(m.Time) : f(m.Time);
        if (ParseTime(ts, tz) is not { } us) { x.Error = $"bad time '{ts}'"; return x; }
        x.Us = us;
        if (m.Bid >= 0 && m.Ask >= 0)
        {
            if (!Num(f(m.Bid), out x.Bid) || !Num(f(m.Ask), out x.Ask)) { x.Error = $"bad bid/ask '{f(m.Bid)}' / '{f(m.Ask)}'"; return x; }
        }
        if (m.Price >= 0) { if (!Num(f(m.Price), out x.Price)) { x.Error = $"bad price '{f(m.Price)}'"; return x; } }
        else x.Price = o.PriceFrom == "mid" ? (x.Bid + x.Ask) / 2 : x.Bid;
        if (m.Vol >= 0)
        {
            var v = f(m.Vol);
            if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lv)) x.Vol = lv;
            else if (Num(v, out var dv)) x.Vol = (long)Math.Round(dv);
            else { x.Error = $"bad volume '{v}'"; return x; }
        }
        if (m.Aggr >= 0) x.Aggr = Side(f(m.Aggr));
        return x;
    }

    /// <summary>Agresor: K / B / buy / 1 = kupno, S / A / sell / -1 = sprzedaż, reszta = nieznany.</summary>
    public static byte Side(string? s) => s?.Trim().ToUpperInvariant() switch
    {
        "K" or "B" or "BUY" or "1" or "BID" => TickDay.AggrBuy,
        "S" or "A" or "SELL" or "-1" or "ASK" => TickDay.AggrSell,
        _ => 0,
    };

    private static bool Num(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v);

    private static readonly string[] Formats =
    [
        "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyy.MM.dd HH:mm:ss.FFFFFFF", "yyyyMMdd HH:mm:ss.FFFFFFF",
        "yyyyMMdd HHmmssfff", "yyyyMMdd HHmmss", "dd.MM.yyyy HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm", "yyyy-MM-dd",
    ];

    /// <summary>Czas: liczba = epoka (s/ms/µs/ns po wielkości), tekst ISO z przesunięciem albo bez (wtedy strefa z opcji, domyślnie UTC). Wynik w µs UTC.</summary>
    public static long? ParseTime(string s, TimeZoneInfo? tz)
    {
        s = s.Trim();
        if (s.Length == 0) return null;
        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && s.Length >= 9) return EpochUs(n);
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var dn) && s.Length >= 9 && !s.Contains('-')) return (long)(dn * 1_000_000);
        var hasOffset = s.EndsWith('Z') || System.Text.RegularExpressions.Regex.IsMatch(s, @"[+-]\d\d:?\d\d$");
        if (hasOffset && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)) return (dto.UtcTicks - DateTime.UnixEpoch.Ticks) / 10;
        if (!DateTime.TryParseExact(s, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            && !DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return null;
        return Local(dt, tz);
    }

    private static long Local(DateTime dt, TimeZoneInfo? tz)
    {
        dt = DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);
        var utc = tz is null ? dt : TimeZoneInfo.ConvertTimeToUtc(tz.IsInvalidTime(dt) ? dt.AddHours(1) : dt, tz);
        return (utc.Ticks - DateTime.UnixEpoch.Ticks) / 10;
    }

    /// <summary>Epoka w s / ms / µs / ns rozpoznana po wielkości liczby → µs.</summary>
    public static long EpochUs(long n) => Math.Abs(n) switch
    {
        >= 100_000_000_000_000_000 => n / 1000,       // ns
        >= 100_000_000_000_000 => n,                  // µs
        >= 100_000_000_000 => n * 1000,               // ms
        _ => n * 1_000_000,                           // s
    };

    private static TimeZoneInfo? Zone(ImportOptions o)
    {
        if (string.IsNullOrWhiteSpace(o.TimeZone) || o.TimeZone.Trim().Equals("UTC", StringComparison.OrdinalIgnoreCase)) return null;
        return InstrumentCatalog.FindZone(o.TimeZone) ?? throw new InvalidDataException($"unknown time zone '{o.TimeZone}'");
    }

    // ───────────────────────── parquet ─────────────────────────

    private static IEnumerable<Row> ParquetRows(string path, ImportOptions o, ImportReport r)
    {
        var tz = Zone(o);
        using var fs = File.OpenRead(path);
        ParquetReader reader;
        try { reader = ParquetReader.CreateAsync(fs).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { throw new InvalidDataException("not a parquet file: " + ex.Message); }
        try
        {
            var fields = reader.Schema.GetDataFields();
            var cols = fields.Select(f => f.Name.ToLowerInvariant()).ToArray();
            var m = Map(cols, r);
            long line = 0;
            for (var g = 0; g < reader.RowGroupCount; g++)
            {
                using var rg = reader.OpenRowGroupReader(g);
                var n = checked((int)rg.RowCount);
                Array? Col(int i) => i < 0 ? null : ReadAny(rg, fields[i], n);
                var ct = Col(m.Time)!; var cd = Col(m.Date); var cp = Col(m.Price); var cb = Col(m.Bid); var ca = Col(m.Ask); var cv = Col(m.Vol); var cg = Col(m.Aggr);
                for (var i = 0; i < ct.Length; i++)
                {
                    line++;
                    var x = new Row { Line = line, Vol = 1 };
                    var tv = ct.GetValue(i);
                    long? us = tv switch
                    {
                        DateTime dt => dt.Kind == DateTimeKind.Utc || tz is null ? (DateTime.SpecifyKind(dt, DateTimeKind.Utc).Ticks - DateTime.UnixEpoch.Ticks) / 10 : Local(dt, tz),
                        DateTimeOffset d => (d.UtcTicks - DateTime.UnixEpoch.Ticks) / 10,
                        long l => EpochUs(l),
                        int l32 => EpochUs(l32),
                        string str => ParseTime(cd is null ? str : cd.GetValue(i) + " " + str, tz),
                        _ => null,
                    };
                    if (us is null) { x.Error = $"bad time '{tv}'"; yield return x; continue; }
                    x.Us = us.Value;
                    if (cb is not null && ca is not null)
                    {
                        if (D(cb.GetValue(i)) is not { } b || D(ca.GetValue(i)) is not { } a) { x.Error = "bad bid/ask"; yield return x; continue; }
                        x.Bid = b; x.Ask = a;
                    }
                    if (cp is not null) { if (D(cp.GetValue(i)) is not { } p) { x.Error = $"bad price '{cp.GetValue(i)}'"; yield return x; continue; } x.Price = p; }
                    else x.Price = o.PriceFrom == "mid" ? (x.Bid + x.Ask) / 2 : x.Bid;
                    if (cv is not null) { if (D(cv.GetValue(i)) is not { } v) { x.Error = "bad volume"; yield return x; continue; } x.Vol = (long)Math.Round(v); }
                    if (cg is not null) x.Aggr = Side(cg.GetValue(i)?.ToString());
                    yield return x;
                }
            }
        }
        finally { reader.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    /// <summary>Kolumna grupy wierszy jako tablica typu z pliku (wartości nullable).</summary>
    private static Array ReadAny(ParquetRowGroupReader rg, DataField f, int n)
    {
        T?[] V<T>() where T : struct { var b = new T?[n]; rg.ReadAsync<T>(f, b.AsMemory()).GetAwaiter().GetResult(); return b; }
        var t = f.ClrType;
        if (t == typeof(string) || t == typeof(ReadOnlyMemory<char>)) { var s = new string?[n]; rg.ReadAsync(f, s.AsMemory()).GetAwaiter().GetResult(); return s; }
        if (t == typeof(DateTime)) return V<DateTime>();
        if (t == typeof(DateTimeOffset)) return V<DateTimeOffset>();
        if (t == typeof(long)) return V<long>();
        if (t == typeof(int)) return V<int>();
        if (t == typeof(short)) return V<short>();
        if (t == typeof(double)) return V<double>();
        if (t == typeof(float)) return V<float>();
        if (t == typeof(decimal)) return V<decimal>();
        throw new InvalidDataException($"column '{f.Name}' has an unsupported type {t.Name}");
    }

    private static double? D(object? v) => v switch
    {
        double d => double.IsNaN(d) ? null : d,
        float f => float.IsNaN(f) ? null : f,
        decimal m => (double)m,
        long l => l, int i => i, short s => s,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) => x,
        _ => null,
    };
}
