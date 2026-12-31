using System.Globalization;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;

namespace VdReplay.Core.OrderFlow;

/// <summary>
/// Liczenie profili dla Profile levels z istniejącego magazynu ticków (<see cref="FootprintFeed.Range"/>: minuty zbudowane z ticków, w replayu odcięte na T,
/// minuta kursora liczona z ticków do T — nic z przyszłości). Zakończone okna (dzień, sesja) są liczone raz i pamiętane; okno trwające jest rozszerzane
/// o nowe zamknięte minuty (kolejna klatka dokłada tylko przyrost), a minuta w budowie dochodzi osobno. Tydzień, kompozyt i niezakryte POC składają się z profili dni.
/// Dni z archiwum są wczytywane po jednym (kolejny dopiero, gdy poprzedni jest gotowy), więc wczytywanie nie zamraża interfejsu ani nie wypycha dni z pamięci magazynu.
/// </summary>
public sealed class ProfileLevelsModel(Instrument inst, FootprintFeed feed)
{
    private sealed class Live { public long Upto; public LevelProfile.Builder B = new(); }

    private readonly Dictionary<(long, long), LevelProfile?> _done = [];
    private readonly Dictionary<(long, long), Live> _live = [];
    private readonly Dictionary<LevelProfile, (int Sig, LevelStats? S)> _stats = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(long, long, int), LevelProfile> _sums = [];
    private (int Sig, long Ref, long Cursor, LevelResult R)? _cache;
    private bool _stop, _pending;

    /// <summary>Ile razy liczono profile od początku (testy: ta sama klatka / przewijanie nie liczą ponownie).</summary>
    public int Computations { get; private set; }

    private double Tick => inst.TickSize;

    private static bool IsTradingDay(long dayStart) => MarketTime.ToNewYork(dayStart + 7 * 3600).DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
    private static string DayLabel(long dayStart) => MarketTime.ToNewYork(dayStart + 7 * 3600).ToString("M/d", CultureInfo.InvariantCulture);

    /// <summary>
    /// Profile na chwilę odniesienia <paramref name="refSec"/> (koniec ostatnich danych; replay: najwyżej koniec minuty kursora) — wszystko tylko do niej.
    /// Wynik jest pamiętany, dopóki ustawienia liczące, odniesienie i kursor replaya się nie zmienią (przewijanie i wygląd nie liczą niczego).
    /// </summary>
    public LevelResult Compute(ProfileLevelsSettings s, long refSec, ReplayEngine? engine)
    {
        var sig = s.ComputeSignature();
        var cur = engine?.CursorUs ?? 0;
        if (_cache is { } c && c.Sig == sig && c.Ref == refSec && c.Cursor == cur) return c.R;
        Computations++;
        _stop = false; _pending = false;
        var r = new LevelResult();
        Build(s, refSec, engine, r);
        r.Pending = _pending;
        if (!_pending) _cache = (sig, refSec, cur, r);
        if (_stats.Count > 300) _stats.Clear();
        if (_live.Count > 60) foreach (var k in _live.Keys.Where(k => k.Item2 <= (engine?.OpenMinuteSec ?? refSec)).ToList()) _live.Remove(k);
        if (_done.Count > 400) _done.Clear();
        if (_sums.Count > 100) _sums.Clear();
        return r;
    }

    /// <summary>Profil okna [from, winEnd) do <paramref name="refSec"/>; null = pusty albo (przy pending) jeszcze nie wczytany.</summary>
    private LevelProfile? Window(long from, long winEnd, long refSec, ReplayEngine? engine)
    {
        if (_stop) return null;
        var limit = engine?.OpenMinuteSec ?? long.MaxValue;
        var key = (from, winEnd);
        if (winEnd <= limit && winEnd <= refSec)
        {
            if (_done.TryGetValue(key, out var d)) return d;
            var bar = feed.Range(from, winEnd, engine, out var pend);
            if (pend) { _stop = _pending = true; return null; }
            return _done[key] = bar is null ? null : LevelProfile.FromBar(bar);
        }
        var closedTo = Math.Min(Math.Min(winEnd, limit), refSec);
        var liveTo = Math.Min(winEnd, refSec);
        if (!_live.TryGetValue(key, out var acc) || acc.Upto > closedTo) _live[key] = acc = new Live { Upto = from };
        if (closedTo > acc.Upto)
        {
            var bar = feed.Range(acc.Upto, closedTo, engine, out var pend);
            if (pend) { _stop = _pending = true; return null; }
            if (bar is not null) acc.B.Add(bar);
            acc.Upto = closedTo;
        }
        FootprintBar? liveBar = null;
        if (engine is not null && liveTo > limit && limit >= from)
        {
            liveBar = feed.Range(limit, liveTo, engine, out var pend);
            if (pend) { _stop = _pending = true; return null; }
        }
        var p = acc.B.ToProfile(liveBar);
        return p.IsEmpty ? null : p;
    }

    private LevelStats? StatsOf(LevelProfile? p, ProfileLevelsSettings s)
    {
        if (p is null || p.IsEmpty) return null;
        var sig = HashCode.Combine(s.RowTicks, s.ValueAreaPct, s.SmoothRows, s.NodeLook, Tick);
        if (_stats.TryGetValue(p, out var e) && e.Sig == sig) return e.S;
        var st = LevelAnalysis.Analyze(p, Tick, s);
        _stats[p] = (sig, st);
        return st;
    }

    private LevelProfile? SumOf(List<LevelProfile?> parts, long a, long b, bool live)
    {
        var ps = parts.Where(x => x is not null).Select(x => x!).ToList();
        if (ps.Count == 0) return null;
        if (!live && _sums.TryGetValue((a, b, ps.Count), out var hit)) return hit;
        var sum = LevelProfile.Sum(ps);
        if (!live) _sums[(a, b, ps.Count)] = sum;
        return sum.IsEmpty ? null : sum;
    }

    private void Build(ProfileLevelsSettings s, long refSec, ReplayEngine? engine, LevelResult r)
    {
        var d0 = VaPeriods.Start(refSec - 1, VaUnit.Days, 1);
        long DayEnd(long d) => VaPeriods.Next(d, VaUnit.Days, 1);

        // dni wstecz od bieżącego (pomijają sobotę i niedzielę); [0] = bieżący
        var need = 0;
        if (s.PrevDay) need = Math.Max(need, 1);
        if (s.Composite) need = Math.Max(need, s.CompositeDays);
        if (s.ShowNaked) need = Math.Max(need, s.NakedDays);
        var days = new List<long> { d0 };
        for (var i = 0; i < need; i++) days.Add(VaPeriods.PreviousTradingDay(days[^1]));

        // sesje (okna do T); najpierw bieżące — to one muszą być widoczne od razu
        var sessions = new List<(LevelKind K, string Tag, string Name, LevelColor C, long From, long End, int Pri)>();
        CollectSessions(s, refSec, sessions);

        var views = new List<LevelView>();
        void Add(LevelKind kind, string tag, string name, LevelColor col, long from, long end, LevelProfile? p, int pri)
        {
            var st = StatsOf(p, s);
            if (st is null) return;
            views.Add(new LevelView { Kind = kind, Tag = tag, Name = name, Color = col, FromSec = from, ToSec = Math.Min(end, refSec), Stats = st, Live = end > refSec, Pri = pri });
        }

        // bieżący dzień najpierw (potrzebny też tygodniowi, kompozytowi i niezakrytym POC)
        LevelProfile? cur = null;
        if (s.CurDay || s.CurWeek || (s.Composite && s.CompositeToday) || s.ShowNaked) cur = Window(d0, DayEnd(d0), refSec, engine);
        var dayProf = new Dictionary<long, LevelProfile?> { [d0] = cur };
        LevelProfile? Day(long d)
        {
            if (dayProf.TryGetValue(d, out var p)) return p;
            return dayProf[d] = Window(d, DayEnd(d), refSec, engine);
        }

        foreach (var x in sessions.Where(q => q.K is LevelKind.Rth or LevelKind.Overnight or LevelKind.Custom))
            Add(x.K, x.Tag, x.Name, x.C, x.From, x.End, Window(x.From, x.End, refSec, engine), x.Pri);
        if (s.PrevDay && days.Count > 1) { var p1 = Day(days[1]); Add(LevelKind.PrevDay, "pd", "Previous day", LevelColor.PrevDay, days[1], DayEnd(days[1]), p1, 0); }
        if (s.CurDay) Add(LevelKind.CurDay, "d", "Today", LevelColor.CurDay, d0, DayEnd(d0), cur, 40);
        foreach (var x in sessions.Where(q => q.K is LevelKind.PrevRth or LevelKind.PrevOvernight or LevelKind.PrevCustom))
            Add(x.K, x.Tag, x.Name, x.C, x.From, x.End, Window(x.From, x.End, refSec, engine), x.Pri);

        // tygodnie: suma profili dni handlowych tygodnia
        if (s.CurWeek || s.PrevWeek)
        {
            var w0 = VaPeriods.Start(refSec - 1, VaUnit.Weeks, 1);
            if (s.CurWeek) { var p = WeekProfile(w0, refSec, refSec, d0, Day); Add(LevelKind.CurWeek, "w", "This week", LevelColor.CurWeek, w0, VaPeriods.Next(w0, VaUnit.Weeks, 1), p, 30); }
            if (s.PrevWeek)
            {
                var pw = VaPeriods.Start(w0 - 1, VaUnit.Weeks, 1);
                var p = WeekProfile(pw, w0, refSec, d0, Day);
                Add(LevelKind.PrevWeek, "pw", "Previous week", LevelColor.PrevWeek, pw, w0, p, 10);
            }
        }

        // kompozyt z ostatnich N dni (opcjonalnie z bieżącym)
        if (s.Composite && days.Count > 1)
        {
            var parts = new List<LevelProfile?>();
            for (var i = 1; i <= Math.Min(s.CompositeDays, days.Count - 1); i++) { parts.Add(Day(days[i])); }
            if (s.CompositeToday) parts.Add(cur);
            if (!_pending)
            {
                var last = Math.Min(s.CompositeDays, days.Count - 1);
                var from = days[last];
                var end = s.CompositeToday ? DayEnd(d0) : d0;
                Add(LevelKind.Composite, s.CompositeDays + "D", $"{s.CompositeDays}-day composite", LevelColor.Composite, from, end, SumOf(parts, from, end, s.CompositeToday), 20);
            }
        }

        // niezakryte POC: dzień wstecz k, jeśli cena od jego końca do T nie dotknęła POC
        if (s.ShowNaked && days.Count > 1)
        {
            var loIdx = cur?.Lo ?? int.MaxValue; var hiIdx = cur?.Hi ?? int.MinValue;
            var found = new List<NakedPoc>(); var complete = true;
            for (var k = 1; k < days.Count && k <= s.NakedDays; k++)
            {
                var p = Day(days[k]);
                if (p is null && _pending) { complete = false; break; }
                var st = StatsOf(p, s);
                if (st is not null)
                {
                    var pocIdx = (int)Math.Round(st.Poc / Tick);
                    if (pocIdx < loIdx || pocIdx > hiIdx) found.Add(new NakedPoc(st.Poc, DayLabel(days[k]), DayEnd(days[k]), k));
                }
                if (p is not null) { loIdx = Math.Min(loIdx, p.Lo); hiIdx = Math.Max(hiIdx, p.Hi); }
            }
            if (complete) r.Naked = found;
        }

        views.Sort((a, b) => a.Kind.CompareTo(b.Kind));
        r.Views = views;
    }

    private LevelProfile? WeekProfile(long from, long to, long refSec, long d0, Func<long, LevelProfile?> day)
    {
        var parts = new List<LevelProfile?>(); var live = false;
        var lastDay = from;
        for (var d = from; d < to && d < refSec; d = VaPeriods.Next(d, VaUnit.Days, 1))
        {
            if (!IsTradingDay(d)) continue;
            if (d == d0) live = true;
            parts.Add(day(d)); lastDay = d;
        }
        return _pending ? null : SumOf(parts, from, lastDay, live);
    }

    /// <summary>Okna sesji do T: ostatnie rozpoczęte (bieżące, do T) i poprzednie.</summary>
    private void CollectSessions(ProfileLevelsSettings s, long refSec, List<(LevelKind, string, string, LevelColor, long, long, int)> res)
    {
        var from = refSec - 9 * 86400; var to = refSec + 2 * 86400;
        var rthAll = VaSessions.Windows(StepSession.Rth, inst, 0, 0, from, to);
        var rth = rthAll.Where(w => w.From < refSec).ToList();
        if (s.CurRth && rth.Count > 0) res.Add((LevelKind.Rth, "RTH", "Cash session", LevelColor.CurRth, rth[^1].From, rth[^1].To, 2));
        if (s.PrevRth && rth.Count > 1) res.Add((LevelKind.PrevRth, "pRTH", "Previous RTH", LevelColor.PrevRth, rth[^2].From, rth[^2].To, 1));
        if (s.Overnight || s.PrevOvernight)
        {
            var on = new List<(long From, long To)>();
            foreach (var e in VaSessions.Windows(StepSession.Eth, inst, 0, 0, from, to))
            {
                var open = rthAll.Where(w => w.From >= e.From && w.From < e.To).Select(w => (long?)w.From).FirstOrDefault();
                if (open is { } o && o > e.From && e.From < refSec) on.Add((e.From, o));
            }
            if (s.Overnight && on.Count > 0) res.Add((LevelKind.Overnight, "ON", "Overnight", LevelColor.Overnight, on[^1].From, on[^1].To, 3));
            if (s.PrevOvernight && on.Count > 1) res.Add((LevelKind.PrevOvernight, "pON", "Previous overnight", LevelColor.PrevOvernight, on[^2].From, on[^2].To, 15));
        }
        if (s.Custom)
        {
            var cw = VaSessions.Windows(StepSession.Custom, inst, s.CustomFromMin, s.CustomToMin, from, to)
                .Where(w => w.From < refSec && MarketTime.ToDisplay(w.From).DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).ToList();
            var name = s.CustomName;
            if (cw.Count > 0) res.Add((LevelKind.Custom, name, name + " session", LevelColor.Custom, cw[^1].From, cw[^1].To, 26));
            if (s.PrevCustom && cw.Count > 1) res.Add((LevelKind.PrevCustom, "p" + name, "Previous " + name, LevelColor.Custom, cw[^2].From, cw[^2].To, 25));
        }
    }
}
