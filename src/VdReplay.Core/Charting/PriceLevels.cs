using VdReplay.Core.Data;

namespace VdReplay.Core.Charting;

public enum LevelPeriod { Day, Week, Month }
public enum LevelField { Open, High, Middle, Low, Close }

/// <summary>Definicja poziomu ceny: klucz w ustawieniach, nazwa w UI, okres, „previous” i pole (open/high/middle/low/close).</summary>
public sealed record PriceLevelDef(string Key, string Title, LevelPeriod Period, bool Previous, LevelField Field)
{
    /// <summary>Klucz koloru z Palette.xaml użyty, gdy użytkownik nie wybrał własnego (bieżący okres: ciepłe, poprzedni: chłodne).</summary>
    public string DefaultColorKey => (Period, Previous) switch
    {
        (LevelPeriod.Day, false) => "PocBrush", (LevelPeriod.Day, true) => "VaBrush",
        (LevelPeriod.Week, false) => "VaPick10Brush", (LevelPeriod.Week, true) => "VaPick11Brush",
        (_, false) => "VaPick06Brush", _ => "VaPick12Brush",
    };
    /// <summary>Etykieta pod linią (LOW), reszta nad linią.</summary>
    public bool LabelBelow => Field == LevelField.Low;
}

/// <summary>
/// Poziomy z listy wzorzec, które da się policzyć z M1: DAY/WEEK/MONTH OPEN, HIGH, MIDDLE, LOW; PREVIOUS DAY (z CLOSE), PREVIOUS WEEK, PREVIOUS MONTH.
/// Pominięte (brak danych): PREVIOUS SETTLEMENT, PRICE LIMIT HIGH/LOW.
/// </summary>
public static class PriceLevelDefs
{
    public static readonly IReadOnlyList<PriceLevelDef> All = Build();

    private static List<PriceLevelDef> Build()
    {
        var l = new List<PriceLevelDef>();
        void Add(LevelPeriod p, bool prev, params LevelField[] fields)
        {
            var name = (prev ? "PREVIOUS " : "") + p.ToString().ToUpperInvariant();
            foreach (var f in fields) l.Add(new PriceLevelDef((prev ? "Prev" : "") + p + f, name + " " + f.ToString().ToUpperInvariant(), p, prev, f));
        }
        LevelField[] ohlm = [LevelField.Open, LevelField.High, LevelField.Middle, LevelField.Low];
        Add(LevelPeriod.Day, false, ohlm); Add(LevelPeriod.Week, false, ohlm); Add(LevelPeriod.Month, false, ohlm);
        Add(LevelPeriod.Day, true, [.. ohlm, LevelField.Close]); Add(LevelPeriod.Week, true, ohlm); Add(LevelPeriod.Month, true, ohlm);
        return l;
    }
}

/// <summary>Jeden okres (dzień/tydzień/miesiąc): pierwsza minuta, OHLC z M1.</summary>
public sealed class PeriodAgg
{
    public long Id;
    public long StartSec;
    public double Open, High, Low, Close;
    public double Middle => (High + Low) / 2;
}

/// <summary>Wynik liczenia: dla każdego okresu bieżący (indeks 0) i poprzedni (1; null, gdy brak danych).</summary>
public sealed class LevelSet
{
    internal readonly Dictionary<LevelPeriod, List<PeriodAgg>> Periods = [];
    /// <summary>Okresy, które już trwają, ale nie mają jeszcze ani jednej minuty danych (np. RTH przed otwarciem): ich bieżących poziomów nie ma, a „previous” to najnowszy okres z danymi. Wartość = czas (s), od którego trwa.</summary>
    internal readonly Dictionary<LevelPeriod, long> Fresh = [];

    public PeriodAgg? Current(LevelPeriod p) => Fresh.ContainsKey(p) ? null : Periods.TryGetValue(p, out var l) && l.Count > 0 ? l[0] : null;
    public PeriodAgg? Previous(LevelPeriod p) => Periods.TryGetValue(p, out var l) && l.Count > (Fresh.ContainsKey(p) ? 0 : 1) ? l[Fresh.ContainsKey(p) ? 0 : 1] : null;

    /// <summary>Cena poziomu i początek okresu, do którego należy (dla „previous” — początek okresu bieżącego, bo to on jest teraz na wykresie).</summary>
    public bool TryGet(PriceLevelDef d, out double price, out long startSec)
    {
        price = 0; startSec = 0;
        var a = d.Previous ? Previous(d.Period) : Current(d.Period);
        var cur = Current(d.Period);
        if (a is null || (cur is null && !Fresh.ContainsKey(d.Period))) return false;
        price = d.Field switch { LevelField.Open => a.Open, LevelField.High => a.High, LevelField.Low => a.Low, LevelField.Close => a.Close, _ => a.Middle };
        startSec = cur?.StartSec ?? Fresh[d.Period];
        return true;
    }

    internal LevelSet Clone()
    {
        var r = new LevelSet();
        foreach (var (p, t) in Fresh) r.Fresh[p] = t;
        foreach (var (p, l) in Periods) r.Periods[p] = l.Select(a => new PeriodAgg { Id = a.Id, StartSec = a.StartSec, Open = a.Open, High = a.High, Low = a.Low, Close = a.Close }).ToList();
        return r;
    }
}

/// <summary>
/// Liczenie poziomów z minutówek. W replayu wolno użyć tylko minut zamkniętych przed kursorem (<c>cutoffSec</c>) i otwartej minuty z ticków
/// (<see cref="WithPartial"/>) — bieżący dzień/tydzień/miesiąc rośnie razem z replayem, nic nie przecieka z przyszłości.
/// Dzień ETH = dzień handlowy od 18:00 NY (niedziela 18:00 należy do poniedziałku); tydzień = pon–pt tego dnia handlowego; miesiąc = miesiąc dnia handlowego.
/// Dzień RTH = data NY, liczą się tylko minuty sesji regularnej instrumentu; tydzień i miesiąc analogicznie z daty NY.
/// „Poprzedni” okres = ostatni wcześniejszy okres, w którym były dane (święta i weekendy się pomijają).
/// </summary>
public static class PriceLevels
{
    private static long FloorDiv(long a, long b) { var q = a / b; return (a % b != 0 && (a < 0) != (b < 0)) ? q - 1 : q; }

    internal static bool Ids(long sec, LevelsSession by, Instrument inst, ref MarketTime.OffsetCursor ny, out long day, out long week, out long month, bool ignoreRth = false)
    {
        var local = sec + ny.At(sec);
        day = 0; week = 0; month = 0;
        if (by == LevelsSession.Rth)
        {
            var tod = local - FloorDiv(local, 86400) * 86400;
            if (!ignoreRth && (tod < (long)inst.RthOpen.TotalSeconds || tod >= (long)inst.RthClose.TotalSeconds)) return false;
            day = FloorDiv(local, 86400);
        }
        else day = FloorDiv(local + 6 * 3600, 86400);
        var d = DateOnly.FromDayNumber((int)day + 719162);
        week = day - ((int)d.DayOfWeek + 6) % 7;
        month = d.Year * 12 + d.Month - 1;
        return true;
    }

    private static long IdOf(LevelPeriod p, long day, long week, long month) => p switch { LevelPeriod.Day => day, LevelPeriod.Week => week, _ => month };

    /// <summary>Poziomy z minut o czasie &lt; <paramref name="cutoffSec"/> (M1 posortowane rosnąco). <paramref name="needed"/> — które okresy liczyć (tańsze, gdy miesiąc niepotrzebny).</summary>
    public static LevelSet Compute(M1Bar[] m1, long cutoffSec, LevelsSession by, Instrument inst, IReadOnlyCollection<LevelPeriod> needed)
    {
        var set = new LevelSet();
        foreach (var p in needed) set.Periods[p] = [];
        if (needed.Count == 0) return set;
        int lo = 0, hi = m1.Length;
        while (lo < hi) { var mid = (lo + hi) >>> 1; if (m1[mid].Time < cutoffSec) lo = mid + 1; else hi = mid; }
        var done = new HashSet<LevelPeriod>();
        var ny = new MarketTime.OffsetCursor(MarketTime.NewYork);
        for (var i = lo - 1; i >= 0 && done.Count < needed.Count; i--)
        {
            ref readonly var b = ref m1[i];
            if (!Ids(b.Time, by, inst, ref ny, out var day, out var week, out var month)) continue;
            foreach (var p in needed)
            {
                if (done.Contains(p)) continue;
                var l = set.Periods[p]; var id = IdOf(p, day, week, month);
                if (l.Count > 0 && l[^1].Id == id)
                {
                    var a = l[^1];
                    a.Open = b.Open; a.StartSec = b.Time;
                    if (b.High > a.High) a.High = b.High;
                    if (b.Low < a.Low) a.Low = b.Low;
                }
                else if (l.Count >= 2) done.Add(p);   // trzeci okres od końca: poprzedni jest już kompletny
                else l.Add(new PeriodAgg { Id = id, StartSec = b.Time, Open = b.Open, High = b.High, Low = b.Low, Close = b.Close });
            }
        }
        // okres „teraz” bez żadnej minuty danych (RTH przed otwarciem, nowy dzień handlowy bez pierwszej minuty): jego poziomów jeszcze nie ma
        if (cutoffSec < long.MaxValue / 2 && Ids(cutoffSec, by, inst, ref ny, out var nd, out var nw, out var nm, ignoreRth: true))
            foreach (var p in needed)
                if (set.Periods[p] is { Count: > 0 } l && l[0].Id != IdOf(p, nd, nw, nm)) set.Fresh[p] = cutoffSec;
        return set;
    }

    /// <summary>Dokłada otwartą minutę (z ticków do kursora) jako najnowszy bar: przedłuża bieżący okres albo otwiera nowy (wtedy dotychczasowy staje się poprzednim).</summary>
    public static LevelSet WithPartial(LevelSet closed, M1Bar? partial, LevelsSession by, Instrument inst)
    {
        if (partial is not { } b) return closed;
        var ny = new MarketTime.OffsetCursor(MarketTime.NewYork);
        if (!Ids(b.Time, by, inst, ref ny, out var day, out var week, out var month)) return closed;
        var set = closed.Clone();
        foreach (var (p, l) in set.Periods)
        {
            var id = IdOf(p, day, week, month);
            set.Fresh.Remove(p);   // minuta należy do nowego okresu: poniżej otwiera go jako bieżący
            if (l.Count > 0 && l[0].Id == id)
            {
                var a = l[0];
                if (b.High > a.High) a.High = b.High;
                if (b.Low < a.Low) a.Low = b.Low;
                a.Close = b.Close;
            }
            else
            {
                l.Insert(0, new PeriodAgg { Id = id, StartSec = b.Time, Open = b.Open, High = b.High, Low = b.Low, Close = b.Close });
                if (l.Count > 2) l.RemoveAt(2);
            }
        }
        return set;
    }
}
