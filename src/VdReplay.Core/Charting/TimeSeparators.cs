using System.Globalization;

using VdReplay.Core.Replay;

namespace VdReplay.Core.Charting;

/// <summary>Rodzaj separatora czasu; kolejność = siła (YEAR najsilniejszy). SESSION = otwarcia sesji z listy w ustawieniach.</summary>
public enum SepKind { Year, Month, Week, Day, Hour, Minute, Session }

/// <summary>Separator: pionowa kreska na lewej krawędzi świecy o indeksie <see cref="Index"/> (pierwsza świeca nowego okresu), z etykietą.</summary>
public readonly record struct SeparatorMark(int Index, SepKind Kind, string Label);

/// <summary>
/// Granice okresów dla separatorów. YEAR/MONTH/WEEK/HOUR/MINUTE — kalendarz w strefie wykresu (<see cref="MarketTime.Display"/> albo podanej, tydzień od poniedziałku);
/// DAY — dzień handlowy futures (od 18:00 America/New_York); SESSION — otwarcia sesji z ustawień (godzina w wybranej strefie, z DST, dni robocze tej strefy). Oś wykresu jest po indeksie
/// świec (luki ściśnięte), więc granica leżąca w luce wypada na pierwszej świecy po niej. Separator wskazuje świecę, której okres różni się od poprzedniej.
/// </summary>
public static class TimeSeparators
{
    private readonly record struct Stamp(int Year, int Month, long Week, long Day, long Hour, long Minute, long NyDay, bool Rth, long PlDay, long SessOpen, int Sess);

    private static TimeZoneInfo Tz(string iana, string win) { try { return TimeZoneInfo.FindSystemTimeZoneById(iana); } catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById(win); } }
    private static readonly TimeZoneInfo Tokyo = Tz("Asia/Tokyo", "Tokyo Standard Time");
    private static readonly TimeZoneInfo London = Tz("Europe/London", "GMT Standard Time");

    public static TimeZoneInfo ZoneOf(SessionZone z) => z switch { SessionZone.NewYork => MarketTime.NewYork, SessionZone.London => London, SessionZone.Tokyo => Tokyo, _ => MarketTime.Warsaw };

    /// <summary>
    /// Najświeższe (≤ <paramref name="sec"/>) otwarcie włączonej sesji z listy: godzina <see cref="SessionDef.StartMin"/> w strefie sesji (z DST), tylko dzień roboczy tej strefy.
    /// Zwraca (czas UTC s, indeks sesji na liście) albo (long.MinValue, -1), gdy żadna nie jest włączona.
    /// </summary>
    public static (long Open, int Sess) LastSessionOpen(long sec, IReadOnlyList<SessionDef> sessions)
    {
        long best = long.MinValue; var bi = -1;
        for (var k = 0; k < sessions.Count; k++)
        {
            var s = sessions[k];
            if (!s.Enabled) continue;
            var tz = ZoneOf(s.Zone);
            var t = s.StartMin * 60L;
            var off = (long)tz.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(sec)).TotalSeconds;
            var day = FloorDiv(sec + off - t, 86400);
            for (var g = 0; g < 4; g++)
            {
                var dow = (int)DateOnly.FromDayNumber((int)day + 719162).DayOfWeek;
                if (dow is not (0 or 6)) break;
                day--;
            }
            var open = day * 86400 + t - off;
            if (open > sec) continue;   // przy zmianie czasu offset mógł się przesunąć — bezpiecznik
            if (open > best) { best = open; bi = k; }
        }
        return (best, bi);
    }

    private static long FloorDiv(long a, long b) { var q = a / b; return (a % b != 0 && (a < 0) != (b < 0)) ? q - 1 : q; }
    private static long FloorMod(long a, long b) => a - FloorDiv(a, b) * b;

    private static Stamp StampOf(long sec, Instrument inst, ref MarketTime.OffsetCursor pl, ref MarketTime.OffsetCursor ny, IReadOnlyList<SessionDef>? sessions)
    {
        var plLocal = sec + pl.At(sec);
        var plDay = FloorDiv(plLocal, 86400);
        var d = DateOnly.FromDayNumber((int)plDay + 719162);
        var week = plDay - ((int)d.DayOfWeek + 6) % 7;
        var nyLocal = sec + ny.At(sec);
        var nyDay = FloorDiv(nyLocal + 6 * 3600, 86400);   // od 18:00 NY należy już do następnego dnia handlowego
        var tod = FloorMod(nyLocal, 86400);
        var rth = tod >= (long)inst.RthOpen.TotalSeconds && tod < (long)inst.RthClose.TotalSeconds;
        var (so, si) = sessions is not null ? LastSessionOpen(sec, sessions) : (0L, -1);   // otwarcia sesji tylko, gdy SESSION jest włączony
        return new Stamp(d.Year, d.Year * 12 + d.Month - 1, week, nyDay, FloorDiv(plLocal, 3600), FloorDiv(sec, 60), FloorDiv(nyLocal, 86400), rth, plDay, so, si);
    }

    private static bool Crossed(SepKind k, in Stamp p, in Stamp c) => k switch
    {
        SepKind.Year => p.Year != c.Year,
        SepKind.Month => p.Month != c.Month,
        SepKind.Week => p.Week != c.Week,
        SepKind.Day => p.Day != c.Day,
        SepKind.Hour => p.Hour != c.Hour,
        SepKind.Minute => p.Minute != c.Minute,
        _ => c.SessOpen != p.SessOpen && c.Sess >= 0,
    };

    private static string LabelOf(SepKind k, in Stamp c, long sec, IReadOnlyList<SessionDef>? sessions, TimeZoneInfo zone)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (k)
        {
            case SepKind.Year: return BlindDates.DateOnlyLabel(c.Year.ToString(inv));
            case SepKind.Month: return BlindDates.DateOnlyLabel(new DateTime(c.Month / 12, c.Month % 12 + 1, 1).ToString("MMM", inv));
            case SepKind.Week: return BlindDates.DateOnlyLabel("W" + ISOWeek.GetWeekOfYear(DateOnly.FromDayNumber((int)c.Week + 719162).ToDateTime(TimeOnly.MinValue)).ToString(inv));
            case SepKind.Day: return BlindDates.Format(DateOnly.FromDayNumber((int)c.Day + 719162).ToDateTime(TimeOnly.MinValue), "ddd d");
            case SepKind.Hour: return FloorMod(c.Hour, 24).ToString("00", inv) + ":00";
            case SepKind.Minute: { var m = MarketTime.ToZone(sec, zone); return m.ToString("HH:mm", inv); }
            default: return sessions![c.Sess].Name;
        }
    }

    /// <summary>
    /// Separatory na świecach <paramref name="first"/>..<paramref name="last"/> (świeca first-1, jeśli istnieje, jest punktem odniesienia).
    /// <paramref name="enabled"/> — które rodzaje szukać; <paramref name="isDays"/> — wykres dzienny (tylko YEAR/MONTH/WEEK); <paramref name="sessions"/> — lista SESSION (null = domyślna).
    /// Na jednej świecy ląduje najsilniejszy z włączonych rodzajów.
    /// </summary>
    public static List<SeparatorMark> Find(Candle[] c, int first, int last, Instrument inst, bool isDays, Func<SepKind, bool> enabled, IReadOnlyList<SessionDef>? sessions = null, TimeZoneInfo? zone = null)
    {
        zone ??= MarketTime.Display;
        var res = new List<SeparatorMark>();
        if (c.Length == 0 || last <= 0) return res;
        first = Math.Max(first, 1); last = Math.Min(last, c.Length - 1);
        var kinds = Enum.GetValues<SepKind>().Where(k => enabled(k) && (!isDays || k <= SepKind.Week)).ToArray();
        if (kinds.Length == 0 || first > last) return res;
        var pl = new MarketTime.OffsetCursor(zone); var ny = new MarketTime.OffsetCursor(MarketTime.NewYork);
        var sess = kinds.Contains(SepKind.Session) ? sessions ?? ChartOptions.DefaultSessions() : null;
        var prev = StampOf(c[first - 1].Time, inst, ref pl, ref ny, sess);
        for (var i = first; i <= last; i++)
        {
            var cur = StampOf(c[i].Time, inst, ref pl, ref ny, sess);
            foreach (var k in kinds)
                if (Crossed(k, prev, cur)) { res.Add(new SeparatorMark(i, k, LabelOf(k, cur, c[i].Time, sess, zone))); break; }
            prev = cur;
        }
        return res;
    }

    /// <summary>Wyrzuca rodzaje, których kolejne separatory leżą bliżej niż <paramref name="minGapPx"/> (przy danym przesunięciu świec <paramref name="xOf"/>) — żeby nie zagęszczać wykresu.</summary>
    public static List<SeparatorMark> Thin(List<SeparatorMark> marks, Func<int, double> xOf, double minGapPx = 6)
    {
        var drop = new HashSet<SepKind>();
        foreach (var g in marks.GroupBy(m => m.Kind))
        {
            double? last = null;
            foreach (var m in g) { var x = xOf(m.Index); if (last is { } l && x - l < minGapPx) { drop.Add(g.Key); break; } last = x; }
        }
        return drop.Count == 0 ? marks : marks.Where(m => !drop.Contains(m.Kind)).ToList();
    }
}

/// <summary>
/// Separatory całej serii liczone raz i trzymane (zamiast <see cref="TimeSeparators.Find"/> po widocznych świecach w każdej klatce): unieważnienie przy innej tablicy świec,
/// instrumencie, interwale dziennym/minutowym, zestawie włączonych rodzajów albo liście sesji; w replayu nowe świece = dolicza się tylko ogon, cofnięcie = obcięcie listy.
/// Klatka bierze z listy wycinek widocznych świec wyszukiwaniem binarnym. Wynik jest identyczny z pełnym <see cref="TimeSeparators.Find"/>.
/// </summary>
public sealed class SeparatorCache
{
    private Candle[]? _c;
    private int _n;
    private long _firstTime, _lastTime;
    private Instrument? _inst;
    private bool _days;
    private int _mask;
    private string _sessKey = "";
    private TimeZoneInfo? _zone;
    private readonly List<SeparatorMark> _marks = [];

    /// <summary>Testy/pomiar: ile razy liczono od zera, a ile razy doliczano ogon.</summary>
    public int FullBuilds { get; private set; }
    public int TailBuilds { get; private set; }
    public IReadOnlyList<SeparatorMark> Marks => _marks;

    public void Clear() { _c = null; _n = 0; _marks.Clear(); }

    /// <summary>Doprowadza listę do świec [0, <paramref name="n"/>) tablicy <paramref name="c"/>.</summary>
    public void Update(Candle[] c, int n, Instrument inst, bool isDays, Func<SepKind, bool> enabled, IReadOnlyList<SessionDef>? sessions = null, TimeZoneInfo? zone = null)
    {
        zone ??= MarketTime.Display;
        var sessKey = sessions is null ? "" : string.Join("|", sessions);
        n = Math.Min(n, c.Length);
        var mask = 0;
        foreach (var k in Enum.GetValues<SepKind>()) if (enabled(k)) mask |= 1 << (int)k;
        var same = ReferenceEquals(c, _c) && ReferenceEquals(inst, _inst) && isDays == _days && mask == _mask && sessKey == _sessKey && ReferenceEquals(zone, _zone) && _n > 0 && n > 0 && c[0].Time == _firstTime;
        if (same && n == _n && c[n - 1].Time == _lastTime) return;
        if (same && n > _n && c[_n - 1].Time == _lastTime)
        {
            _marks.AddRange(TimeSeparators.Find(c, _n, n - 1, inst, isDays, enabled, sessions, zone));
            TailBuilds++;
        }
        else if (same && n < _n)
        {
            var cut = LowerBound(n);
            _marks.RemoveRange(cut, _marks.Count - cut);
        }
        else
        {
            _marks.Clear();
            if (n > 1) _marks.AddRange(TimeSeparators.Find(c, 1, n - 1, inst, isDays, enabled, sessions, zone));
            FullBuilds++;
        }
        _c = c; _n = n; _inst = inst; _days = isDays; _mask = mask; _sessKey = sessKey; _zone = zone;
        _firstTime = n > 0 ? c[0].Time : 0; _lastTime = n > 0 ? c[n - 1].Time : 0;
    }

    /// <summary>Pierwszy separator o indeksie świecy ≥ <paramref name="idx"/>.</summary>
    private int LowerBound(int idx)
    {
        int lo = 0, hi = _marks.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (_marks[m].Index < idx) lo = m + 1; else hi = m; }
        return lo;
    }

    /// <summary>Separatory na świecach <paramref name="first"/>..<paramref name="last"/> (wycinek trzymanej listy).</summary>
    public List<SeparatorMark> Slice(int first, int last)
    {
        var a = LowerBound(first); var b = LowerBound(last + 1);
        return b > a ? _marks.GetRange(a, b - a) : [];
    }
}
