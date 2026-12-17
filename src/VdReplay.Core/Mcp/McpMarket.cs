using System.Globalization;
using VdReplay.Core.Calendar;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Mcp;

/// <summary>
/// Dane rynku dla narzędzi MCP — <b>zawsze obcięte do chwili <c>nowUs</c></b> (czas replaya, albo kursor innej sesji przy after_session).
/// Świece: wyłącznie minuty M1 zamknięte przed tą chwilą (ostatnia świeca oznaczona „forming”, gdy jej okres trwa). Ticki: czas ≤ nowUs.
/// Kalendarz: Actual ukryty przed publikacją. Czyste funkcje — testowane bez aplikacji.
/// </summary>
public static class McpMarket
{
    public const int MaxBars = 1000, MaxTicks = 5000, MaxFootprintCandles = 120, MaxFootprintRows = 4000, MaxProfileRows = 400, MaxTickDays = 2;

    public static long FloorSec(long us) => Math.DivRem(us, 1_000_000L, out var r) - (r < 0 ? 1 : 0);
    /// <summary>Początek minuty, przed którą wszystkie minuty są zamknięte (M1 o czasie &lt; tej wartości wolno pokazać).</summary>
    public static long ClosedCutoffSec(long nowUs) { var s = FloorSec(nowUs); return s - (s % 60 + 60) % 60; }

    public static string Utc(long sec) => MarketTime.Epoch.AddSeconds(sec).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    /// <summary>Czas w strefie wykresu usera (zębatka „Chart time zone”), „yyyy-MM-dd HH:mm:ss”.</summary>
    public static string Local(long sec) => SimStore.IsoLocal(sec * 1_000_000L)[..19].Replace('T', ' ');
    /// <summary>Id IANA strefy wykresu (np. Europe/Prague).</summary>
    public static string Zone => MarketTime.IanaOf(MarketTime.Display);

    /// <summary>Czas z argumentu: ISO 8601 (z „Z” lub przesunięciem; bez strefy = strefa wykresu), albo liczba sekund epoch UTC.</summary>
    public static long ParseTime(string s, string name)
    {
        s = s.Trim();
        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n > 100_000_000_000L ? n / 1_000_000L : n;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto) && (s.EndsWith('Z') || s.EndsWith("z") || HasOffset(s)))
            return dto.ToUnixTimeSeconds();
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), MarketTime.Display);
            return (long)(utc - MarketTime.Epoch).TotalSeconds;
        }
        throw new McpToolException($"'{name}': cannot read time '{s}'. Use ISO 8601, e.g. 2026-08-20T15:30:00Z (UTC) or 2026-08-20 17:30 (chart time zone " + Zone + ").");
    }

    private static bool HasOffset(string s)
    {
        var t = s.IndexOf('T') is var i and >= 0 ? s[i..] : s.Length > 10 ? s[10..] : "";
        return t.Contains('+') || t.LastIndexOf('-') > 0;
    }

    private static int LowerBound(M1Bar[] m1, long sec)
    {
        int lo = 0, hi = m1.Length;
        while (lo < hi) { var mid = (lo + hi) >>> 1; if (m1[mid].Time < sec) lo = mid + 1; else hi = mid; }
        return lo;
    }

    /// <summary>Świece V/T nie są dostępne przez MCP (etap B) — używaj interwałów czasowych.</summary>
    public const string TickIntervalMessage = "Volume (V) and tick (T) intervals are not available over MCP yet. Use a time interval such as 1m, 5m or 1h.";

    // ───────────────────────── świece ─────────────────────────
    public sealed record Bar(string T, string Local, double O, double H, double L, double C, long V, long? Delta, bool? Forming);

    /// <summary>
    /// Świece interwału z minut zamkniętych przed <paramref name="nowUs"/>. Zakres: ostatnie <paramref name="count"/> albo od–do (do jest i tak przycięte do teraz).
    /// Delta = kupno − sprzedaż z M1 (null, gdy dane nie mają agresora albo interwał dzienny).
    /// </summary>
    public static List<Bar> Bars(M1Bar[] m1, long nowUs, ChartInterval iv, SessionMode mode, Instrument inst, int count, long? fromSec = null, long? toSec = null, int decimals = 2)
    {
        if (iv.IsTickBased) throw new McpToolException(TickIntervalMessage);
        count = Math.Clamp(count, 1, MaxBars);
        var cutoff = ClosedCutoffSec(nowUs);
        var end = LowerBound(m1, toSec is { } to ? Math.Min(cutoff, to + (long)iv.Minutes * 60) : cutoff);
        var ivSec = (long)iv.Minutes * 60;
        if (m1.Length == 0) return [];
        var anchor = Math.Min(cutoff, m1[^1].Time + 60);   // after_session bez granicy: od końca danych
        var start = LowerBound(m1, fromSec is { } f ? f - ivSec - 8 * 86400L : anchor - (long)count * ivSec * 3 - 8 * 86400L);
        if (end <= start) return [];
        var slice = m1.AsSpan(start, end - start);
        var candles = Aggregator.Aggregate(slice, iv, mode, inst);
        var list = new List<Bar>();
        var firstOk = start == 0 ? 0 : 1;   // pierwsza świeca wycinka może być niepełna
        var r = (double x) => Math.Round(x, decimals);
        var hasAggr = false;
        foreach (ref readonly var b in slice) if (b.Buy != 0 || b.Sell != 0) { hasAggr = true; break; }
        for (var i = firstOk; i < candles.Length; i++)
        {
            var c = candles[i];
            if (fromSec is { } fs && c.Time < fs) continue;
            if (toSec is { } ts && c.Time > ts) continue;
            if (c.Time >= cutoff) continue;
            long? delta = null;
            if (hasAggr && !iv.IsDays)
            {
                var upTo = Math.Min(c.Time + ivSec, i + 1 < candles.Length ? candles[i + 1].Time : long.MaxValue);
                long d = 0;
                for (var k = LowerBound(m1, c.Time); k < end && m1[k].Time < upTo; k++) d += m1[k].Buy - m1[k].Sell;
                delta = d;
            }
            var forming = !iv.IsDays ? c.Time + ivSec > cutoff : i == candles.Length - 1 && cutoff - c.Time < 86400;
            list.Add(new Bar(Utc(c.Time), Local(c.Time), r(c.Open), r(c.High), r(c.Low), r(c.Close), c.Volume, delta, forming ? true : null));
        }
        return fromSec is null ? list.TakeLast(count).ToList() : list.Take(count).ToList();
    }

    // ───────────────────────── ticki ─────────────────────────
    /// <summary>Dni UTC (yyyy-MM-dd) obejmujące [from, to]; wyjątek, gdy więcej niż <see cref="MaxTickDays"/>.</summary>
    public static List<string> TickDays(long fromSec, long toSec)
    {
        var days = new List<string>();
        for (var d = fromSec - (fromSec % 86400 + 86400) % 86400; d <= toSec; d += 86400)
            days.Add(MarketTime.Epoch.AddSeconds(d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (days.Count > MaxTickDays) throw new McpToolException($"Range too long for tick data: at most {MaxTickDays} UTC days (about 24-48 h). Narrow 'from'/'to'.");
        return days;
    }

    /// <summary>Zakres ticków przycięty do teraz: [from, min(to, now)] w µs; null = pusty.</summary>
    public static (long FromUs, long ToUs)? TickRange(long fromSec, long toSec, long nowUs)
    {
        var lo = fromSec * 1_000_000L;
        var hi = Math.Min(toSec * 1_000_000L + 999_999L, nowUs);
        return hi < lo ? null : (lo, hi);
    }

    private static IEnumerable<(long Us, double P, long V, byte A)> Each(IEnumerable<TickDay> days, long loUs, long hiUs)
    {
        foreach (var td in days)
        {
            var t = td.TimeUs;
            int lo = 0, hi = td.Count;
            while (lo < hi) { var mid = (lo + hi) >>> 1; if (t[mid] < loUs) lo = mid + 1; else hi = mid; }
            for (var i = lo; i < td.Count && t[i] <= hiUs; i++) yield return (t[i], td.Price[i], td.Volume[i], td.Aggressor[i]);
        }
    }

    public sealed record Tick(string T, double P, long V, string Side);
    public sealed record TickPage(int Count, bool Truncated, string? NextFrom, List<Tick> Ticks);

    public static TickPage Ticks(IEnumerable<TickDay> days, long fromSec, long toSec, long nowUs, int limit)
    {
        limit = Math.Clamp(limit, 1, MaxTicks);
        var res = new List<Tick>();
        if (TickRange(fromSec, toSec, nowUs) is not { } r) return new(0, false, null, res);
        string? next = null;
        foreach (var x in Each(days, r.FromUs, r.ToUs))
        {
            if (res.Count == limit) { next = MarketTime.Epoch.AddTicks(x.Us * 10).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture); break; }
            res.Add(new Tick(MarketTime.Epoch.AddTicks(x.Us * 10).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture), x.P, x.V,
                x.A == TickDay.AggrBuy ? "buy" : x.A == TickDay.AggrSell ? "sell" : "?"));
        }
        return new(res.Count, next is not null, next, res);
    }

    // ───────────────────────── footprint ─────────────────────────
    public sealed record FpLevelRow(double P, long Buy, long Sell);
    public sealed record FpCandle(string T, string Local, long Volume, long Buy, long Sell, long Delta, List<FpLevelRow> Levels);
    public sealed record FootprintResult(string Interval, bool Truncated, List<FpCandle> Candles);

    /// <summary>Kupno/sprzedaż (agresor) na każdej cenie, per świeca interwału (minuty liczone od północy UTC), z ticków ≤ teraz.</summary>
    public static FootprintResult Footprint(IEnumerable<TickDay> days, long fromSec, long toSec, long nowUs, ChartInterval iv, double tickSize)
    {
        if (iv.IsTickBased) throw new McpToolException(TickIntervalMessage);
        if (iv.IsDays || iv.Minutes > 240) throw new McpToolException("Footprint interval: 1m to 4h.");
        var len = (long)iv.Minutes * 60;
        var map = new SortedDictionary<long, SortedDictionary<long, (long B, long S)>>();
        if (TickRange(fromSec, toSec, nowUs) is { } r)
            foreach (var x in Each(days, r.FromUs, r.ToUs))
            {
                var s = FloorSec(x.Us);
                var k = s - (s % len + len) % len;
                if (!map.TryGetValue(k, out var lv)) map[k] = lv = [];
                var pi = (long)Math.Round(x.P / tickSize);
                lv.TryGetValue(pi, out var v);
                lv[pi] = x.A == TickDay.AggrBuy ? (v.B + x.V, v.S) : x.A == TickDay.AggrSell ? (v.B, v.S + x.V) : v;
            }
        var res = new List<FpCandle>();
        var rows = 0; var truncated = false;
        var dec = Decimals(tickSize);
        foreach (var (t, lv) in map.Reverse())   // najnowsze najpierw do limitu, potem odwrócone
        {
            if (res.Count >= MaxFootprintCandles || rows + lv.Count > MaxFootprintRows) { truncated = true; break; }
            rows += lv.Count;
            var levels = lv.Reverse().Select(kv => new FpLevelRow(Math.Round(kv.Key * tickSize, dec), kv.Value.B, kv.Value.S)).ToList();
            long b = levels.Sum(l => l.Buy), s = levels.Sum(l => l.Sell);
            res.Add(new FpCandle(Utc(t), Local(t), b + s, b, s, b - s, levels));
        }
        res.Reverse();
        return new(iv.Label, truncated, res);
    }

    // ───────────────────────── profil ─────────────────────────
    public sealed record ProfileRow(double P, long V, long Buy, long Sell);
    public sealed record ProfileResult(long Volume, double? Poc, double? Vah, double? Val, int VaPercent, double Step, List<ProfileRow>? Rows);

    /// <summary>Wolumen na cenie z ticków ≤ teraz; POC = cena z największym wolumenem, VA = obszar wokół POC z <paramref name="vaPercent"/>% wolumenu.</summary>
    public static ProfileResult Profile(IEnumerable<TickDay> days, long fromSec, long toSec, long nowUs, double tickSize, int vaPercent = 70, bool rows = true)
    {
        var lv = new SortedDictionary<long, (long V, long B, long S)>();
        if (TickRange(fromSec, toSec, nowUs) is { } r)
            foreach (var x in Each(days, r.FromUs, r.ToUs))
            {
                var pi = (long)Math.Round(x.P / tickSize);
                lv.TryGetValue(pi, out var v);
                lv[pi] = (v.V + x.V, v.B + (x.A == TickDay.AggrBuy ? x.V : 0), v.S + (x.A == TickDay.AggrSell ? x.V : 0));
            }
        return ProfileOf(lv, tickSize, vaPercent, rows);
    }

    public static ProfileResult ProfileOf(SortedDictionary<long, (long V, long B, long S)> lv, double tickSize, int vaPercent, bool rows)
    {
        vaPercent = Math.Clamp(vaPercent, 1, 100);
        var dec = Decimals(tickSize);
        if (lv.Count == 0) return new(0, null, null, null, vaPercent, tickSize, rows ? [] : null);
        var keys = lv.Keys.ToArray();
        var vols = keys.Select(k => lv[k].V).ToArray();
        var total = vols.Sum();
        var poc = 0;
        for (var i = 1; i < vols.Length; i++) if (vols[i] > vols[poc]) poc = i;
        int lo = poc, hi = poc; long acc = vols[poc];
        var target = (long)Math.Ceiling(total * vaPercent / 100.0);
        while (acc < target && (lo > 0 || hi < vols.Length - 1))
        {
            var up = hi < vols.Length - 1 ? vols[hi + 1] : -1;
            var dn = lo > 0 ? vols[lo - 1] : -1;
            if (up >= dn) acc += vols[++hi]; else acc += vols[--lo];
        }
        double P(long k) => Math.Round(k * tickSize, dec);
        List<ProfileRow>? list = null;
        var step = 1;
        if (rows)
        {
            step = Math.Max(1, (int)Math.Ceiling((keys[^1] - keys[0] + 1) / (double)MaxProfileRows));
            var bins = new SortedDictionary<long, (long V, long B, long S)>();
            foreach (var (k, v) in lv)
            {
                var b = k - ((k - keys[0]) % step);
                bins.TryGetValue(b, out var a);
                bins[b] = (a.V + v.V, a.B + v.B, a.S + v.S);
            }
            list = bins.Reverse().Select(kv => new ProfileRow(P(kv.Key), kv.Value.V, kv.Value.B, kv.Value.S)).ToList();
        }
        return new(total, P(keys[poc]), P(keys[hi]), P(keys[lo]), vaPercent, Math.Round(step * tickSize, dec), list);
    }

    /// <summary>Liczba miejsc po przecinku kroku ceny (0.25 → 2, 0.1 → 1).</summary>
    public static int Decimals(double tick)
    {
        for (var d = 0; d < 8; d++) { var x = tick * Math.Pow(10, d); if (Math.Abs(x - Math.Round(x)) < 1e-7) return d; }
        return 8;
    }

    // ───────────────────────── poziomy ─────────────────────────
    public sealed record LevelRow(string Key, string Name, double Price, string Basis);

    /// <summary>
    /// Poziomy liczone z minut zamkniętych przed teraz: dzień/tydzień/miesiąc (bieżący i poprzedni) w podziale ETH i RTH, oraz overnight (ON) high/low
    /// bieżącego dnia handlowego (ETH od 18:00 NY do otwarcia RTH).
    /// </summary>
    public static List<LevelRow> Levels(M1Bar[] m1, long nowUs, Instrument inst)
    {
        var cutoff = ClosedCutoffSec(nowUs);
        var res = new List<LevelRow>();
        var dec = Decimals(inst.TickSize);
        LevelPeriod[] periods = [LevelPeriod.Day, LevelPeriod.Week, LevelPeriod.Month];
        foreach (var by in new[] { LevelsSession.Eth, LevelsSession.Rth })
        {
            var set = PriceLevels.Compute(m1, cutoff, by, inst, periods);
            foreach (var d in PriceLevelDefs.All)
                if (set.TryGet(d, out var p, out _))
                    res.Add(new LevelRow((by == LevelsSession.Rth ? "Rth" : "Eth") + d.Key, d.Title, Math.Round(p, dec), by == LevelsSession.Rth ? "RTH" : "ETH"));
        }
        if (Overnight(m1, cutoff, inst) is { } on)
        {
            res.Add(new LevelRow("OnHigh", "OVERNIGHT HIGH", Math.Round(on.High, dec), "ETH before RTH open"));
            res.Add(new LevelRow("OnLow", "OVERNIGHT LOW", Math.Round(on.Low, dec), "ETH before RTH open"));
        }
        return res;
    }

    /// <summary>High/low od 18:00 NY dnia poprzedniego do otwarcia RTH (albo do teraz, gdy RTH jeszcze nie otwarte) — bieżący dzień handlowy.</summary>
    public static (double High, double Low)? Overnight(M1Bar[] m1, long cutoffSec, Instrument inst)
    {
        if (cutoffSec <= 0) return null;
        var ny = MarketTime.ToNewYork(cutoffSec - 1);
        var tradeDate = ny.TimeOfDay >= TimeSpan.FromHours(18) ? ny.Date.AddDays(1) : ny.Date;
        var startNy = tradeDate.AddDays(-1).AddHours(18);
        var openNy = tradeDate.Add(inst.RthOpen);
        long ToSec(DateTime nyLocal) => (long)(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(nyLocal, DateTimeKind.Unspecified), MarketTime.NewYork) - MarketTime.Epoch).TotalSeconds;
        var a = ToSec(startNy);
        var b = Math.Min(ToSec(openNy), cutoffSec);
        double hi = double.MinValue, lo = double.MaxValue;
        for (var i = LowerBound(m1, a); i < m1.Length && m1[i].Time < b; i++) { hi = Math.Max(hi, m1[i].High); lo = Math.Min(lo, m1[i].Low); }
        return hi == double.MinValue ? null : (hi, lo);
    }

    /// <summary>Poprzednia sesja RTH (początek i koniec w s UTC) widziana z chwili teraz — do VA z ticków.</summary>
    public static (long From, long To)? PreviousRth(M1Bar[] m1, long nowUs, Instrument inst)
    {
        var set = PriceLevels.Compute(m1, ClosedCutoffSec(nowUs), LevelsSession.Rth, inst, [LevelPeriod.Day]);
        if (set.Previous(LevelPeriod.Day) is not { } p) return null;
        var ny = MarketTime.ToNewYork(p.StartSec);
        var close = ny.Date.Add(inst.RthClose);
        var to = (long)(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(close, DateTimeKind.Unspecified), MarketTime.NewYork) - MarketTime.Epoch).TotalSeconds - 1;
        return (p.StartSec, to);
    }

    // ───────────────────────── kalendarz ─────────────────────────
    public sealed record NewsRow(string T, string Local, string Title, string Period, int Importance, string Category, string? Actual, string? Forecast, string? Previous, bool Published);

    /// <summary>Wydarzenia z kalendarza w zakresie; Actual tylko dla opublikowanych przed teraz (reszta = null, Published = false).</summary>
    public static List<NewsRow> Calendar(MacroCalendar cal, long fromSec, long toSec, long nowUs, int minImportance)
    {
        var now = FloorSec(nowUs);
        return cal.Range(fromSec, toSec, minImportance).Take(300).Select(e =>
        {
            var pub = now >= e.UtcSec;
            return new NewsRow(Utc(e.UtcSec), Local(e.UtcSec), e.Title, e.Period, e.Importance, e.Category,
                pub && e.Actual is not null ? e.Format(e.ActualAt(now)) : null,
                e.Forecast is null ? null : e.Format(e.Forecast), e.Previous is null ? null : e.Format(e.Previous), pub);
        }).ToList();
    }
}
