using VdReplay.Core.Charting;

namespace VdReplay.Core.Tpo;

/// <summary>
/// Profile TPO jednego panelu (§7.1.6–7.1.7): przydział świec do profili (zegar okresów + zapamiętany układ Merge/Divide), automatyczna korekta kroku,
/// budowa liter i statystyk. Zero przecieku: liczy wyłącznie ze świec [0, n) podanych przez wykres (w replayu = odsłonięte do T).
/// Przyrostowo: gdy wcześniejsze świece się nie zmieniły (kolejna klatka replaya), przebudowywany jest tylko ostatni profil — zakończone zostają tymi samymi obiektami.
/// </summary>
public sealed class TpoBuilder
{
    private readonly List<TpoProfile> _profiles = [];
    private string _sig = "";
    private int _n, _firstIdx = -1;
    private Candle _prevBeforeLast, _prevLast;
    private int _version;
    private Candle[] _c = [];

    public IReadOnlyList<TpoProfile> Profiles => _profiles;
    /// <summary>Krok (ticki na wiersz) użyty w ostatniej budowie.</summary>
    public int Step { get; private set; } = 1;
    /// <summary>Ile razy przebudowano całość / ostatni profil (testy, pomiary).</summary>
    public int FullBuilds { get; private set; }
    public int TailBuilds { get; private set; }
    /// <summary>Świece ostatniej budowy (do konwersji indeks ↔ czas).</summary>
    public Candle[] Candles => _c;
    public int Count => _n;

    /// <summary>Wymusza pełne przeliczenie przy najbliższym <see cref="Update"/> (zmiana układu, ustawień).</summary>
    public void Invalidate() => _sig = "";

    /// <summary>
    /// Przelicza profile dla świec [0, <paramref name="n"/>). <paramref name="allowStepCorrection"/> = pełne przeliczenie z automatyczną korektą kroku
    /// (nowe dane wykresu, zmiana ustawień); wynik korekty trafia do <see cref="TpoSettings.CustomStep"/>. Zwraca true, gdy coś się zmieniło.
    /// </summary>
    public bool Update(Candle[] c, int n, TpoSettings s, SessionMode mode, Instrument inst, TpoLayout layout, bool allowStepCorrection = false)
    {
        n = Math.Min(n, c.Length);
        var sig = s.CalcSignature(mode) + "/" + inst.UiName + "/" + LayoutKey(layout, s, mode);
        if (n == 0) { var had = _profiles.Count > 0; _profiles.Clear(); _n = 0; _c = c; _sig = sig; return had; }
        var clock = new TpoClock(s, mode, inst);
        var firstIdx = FirstIndex(c, n, clock.HistoryStart(c[n - 1].Time, s.HistoryDays));
        var tail = sig == _sig && !allowStepCorrection && firstIdx == _firstIdx && _n > 0 && n >= _n && _profiles.Count > 0
                   && (_n < 2 || Same(c[_n - 2], _prevBeforeLast)) && c[_n - 1].Time == _prevLast.Time;
        if (tail && n == _n && Same(c[n - 1], _prevLast)) { _c = c; return false; }
        _c = c;
        var saved = layout.Signature == s.LayoutSignature(mode) ? layout.Profiles : [];
        int start;
        if (tail)
        {
            // ostatni profil (zawiera dawną ostatnią świecę) budowany od nowa, razem z nowymi świecami
            var last = _profiles[^1];
            start = last.First;
            _profiles.RemoveAt(_profiles.Count - 1);
            TailBuilds++;
        }
        else
        {
            _profiles.Clear();
            start = firstIdx;
            FullBuilds++;
        }
        var groups = Groups(c, start, n, clock, saved);
        if (!tail)
        {
            if (s.UseCustomStep) Step = Math.Max(1, s.CustomStep);
            else
            {
                Step = allowStepCorrection || _sig.Length == 0 || Step < 1 ? CorrectStep(c, groups, inst.TickSize, s.CustomStep) : Math.Max(1, s.CustomStep);
                s.CustomStep = Step;
            }
        }
        var ib = s.IbValue * TpoSettings.Minutes(s.IbPeriod) * 60;
        foreach (var g in groups)
        {
            var p = TpoProfile.Build(c, g.First, g.Last, inst.TickSize, Step, s.ValueAreaPercent, ib, g.Saved?.StartLetter ?? 0);
            p.From = g.From; p.To = g.To;
            if (g.Saved is { } sp) { p.State = sp.State; p.PocRay = sp.PocRay; p.UndoAt = sp.UndoAt; }
            p.Version = ++_version;
            _profiles.Add(p);
        }
        _sig = sig; _n = n; _firstIdx = firstIdx;
        _prevLast = c[n - 1]; _prevBeforeLast = n >= 2 ? c[n - 2] : default;
        return true;
    }

    private static bool Same(in Candle a, in Candle b) => a.Time == b.Time && a.Open == b.Open && a.High == b.High && a.Low == b.Low && a.Close == b.Close && a.Volume == b.Volume;

    private static string LayoutKey(TpoLayout l, TpoSettings s, SessionMode mode) =>
        l.Signature != s.LayoutSignature(mode) || l.Profiles.Count == 0 ? "-" : $"{l.Profiles.Count}:{l.Version}";

    private static int FirstIndex(Candle[] c, int n, long from)
    {
        int lo = 0, hi = n;
        while (lo < hi) { var m = (lo + hi) >> 1; if (c[m].Time < from) lo = m + 1; else hi = m; }
        return Math.Min(lo, n - 1);
    }

    internal readonly record struct Group(int First, int Last, long From, long To, TpoSavedProfile? Saved);

    /// <summary>Kolejne świece o tym samym przedziale profilu (zapamiętany układ ma pierwszeństwo przed zegarem) tworzą jeden profil; świece poza sesjami są pomijane.</summary>
    internal static List<Group> Groups(Candle[] c, int start, int n, TpoClock clock, List<TpoSavedProfile> saved)
    {
        var res = new List<Group>();
        int gFirst = -1, gLast = -1; long gFrom = 0, gTo = 0; TpoSavedProfile? gSaved = null;
        for (var i = start; i < n; i++)
        {
            var t = c[i].Time;
            long from, to; TpoSavedProfile? sp = FindSaved(saved, t);
            if (sp is not null) { from = sp.From; to = sp.To; }
            else if (!clock.TryKey(t, out from, out to)) continue;
            if (gFirst >= 0 && from == gFrom && to == gTo && gLast == i - 1) { gLast = i; continue; }
            if (gFirst >= 0) res.Add(new Group(gFirst, gLast, gFrom, gTo, gSaved));
            gFirst = gLast = i; gFrom = from; gTo = to; gSaved = sp;
        }
        if (gFirst >= 0) res.Add(new Group(gFirst, gLast, gFrom, gTo, gSaved));
        return res;
    }

    private static TpoSavedProfile? FindSaved(List<TpoSavedProfile> saved, long t)
    {
        if (saved.Count == 0) return null;
        int lo = 0, hi = saved.Count - 1, best = -1;
        while (lo <= hi) { var m = (lo + hi) >> 1; if (saved[m].From <= t) { best = m; lo = m + 1; } else hi = m - 1; }
        return best >= 0 && t < saved[best].To ? saved[best] : null;
    }

    /// <summary>
    /// Automatyczna korekta kroku (§7.1.6): średnia po profilach z (H−L)/(tick·krok) = A; gdy A &lt; 50 i krok &gt; 1 → A·krok, krok 1; potem dopóki A &gt; 150: krok ×10, A /10.
    /// </summary>
    internal static int CorrectStep(Candle[] c, List<Group> groups, double tick, int step)
    {
        step = Math.Max(1, step);
        if (groups.Count == 0) return step;
        double sum = 0;
        foreach (var g in groups)
        {
            double h = double.MinValue, l = double.MaxValue;
            for (var i = g.First; i <= g.Last; i++) { h = Math.Max(h, c[i].High); l = Math.Min(l, c[i].Low); }
            sum += (h - l) / (tick * step);
        }
        return CorrectStep(sum / groups.Count, step);
    }

    /// <summary>Sam wzór korekty dla średniej <paramref name="a"/> przy kroku <paramref name="step"/>.</summary>
    public static int CorrectStep(double a, int step)
    {
        step = Math.Max(1, step);
        if (a < 50 && step > 1) { a *= step; step = 1; }
        while (a > 150 && step < 100_000_000) { step *= 10; a /= 10; }
        return step;
    }

    /// <summary>
    /// Zmiana kroku przeciąganiem skali cen (§7.1.10): <paramref name="ticks"/> = round(przesunięcie/10); kolejno dodaje/odejmuje przyrost zależny od bieżącego kroku
    /// (&lt;10 → 1; 10–19 → 2; 20–99 → 5; 100–199 → 10; 200–499 → 20; 500–999 → 50; 1000–1999 → 100; … ; ≥ 1 000 000 → 100 000), minimum 1.
    /// </summary>
    public static int StepDrag(int start, int ticks)
    {
        static int Inc(int s) => s switch
        {
            < 10 => 1, < 20 => 2, < 100 => 5, < 200 => 10, < 500 => 20, < 1000 => 50, < 2000 => 100, < 5000 => 200, < 10000 => 500,
            < 20000 => 1000, < 50000 => 2000, < 100000 => 5000, < 200000 => 10000, < 500000 => 20000, < 1000000 => 50000, _ => 100000,
        };
        var s = Math.Max(1, start);
        for (var k = 0; k < Math.Abs(ticks); k++) s = ticks > 0 ? s + Inc(s) : Math.Max(1, s - Inc(s));
        return s;
    }

    // ───────────────────────── układ: Merge / Divide / Undo / Reset / stany ─────────────────────────

    /// <summary>Indeks sąsiada do scalenia (prawy albo lewy) albo -1.</summary>
    public int AllowMerge(int i, bool right)
    {
        if (i < 0 || i >= _profiles.Count) return -1;
        var j = right ? i + 1 : i - 1;
        return j >= 0 && j < _profiles.Count ? j : -1;
    }

    /// <summary>Merge right / left: sąsiednie profile w jeden (stan i POC ray z klikniętego, litery od lewego); zapamiętuje granicę do „Undo last merge”.</summary>
    public bool Merge(int i, bool right, TpoLayout layout, TpoSettings s, SessionMode mode)
    {
        var j = AllowMerge(i, right);
        if (j < 0) return false;
        var a = _profiles[Math.Min(i, j)]; var b = _profiles[Math.Max(i, j)]; var clicked = _profiles[i];
        var merged = new TpoSavedProfile { From = a.From, To = b.To, State = clicked.State, PocRay = clicked.PocRay, StartLetter = a.StartLetter, UndoAt = b.BarTimes.Length > 0 ? b.BarTimes[0] : b.From };
        Save(layout, s, mode, x => x == a ? [merged] : x == b ? [] : null);
        layout.Modified = true;
        return true;
    }

    /// <summary>Divide at bar dozwolone: profil ma ≥ 2 świece, a świeca nie jest jego pierwszą.</summary>
    public bool AllowDivide(int i, int bar) => i >= 0 && i < _profiles.Count && _profiles[i].Bars >= 2 && bar >= 1 && bar < _profiles[i].Bars;

    /// <summary>Divide at bar (/ continuous): [pierwsza … bar−1] i [bar … ostatnia], obie części ze stanem oryginału; „continuous” = druga część kontynuuje litery.</summary>
    public bool Divide(int i, int bar, bool continuous, TpoLayout layout, TpoSettings s, SessionMode mode)
    {
        if (!AllowDivide(i, bar)) return false;
        var p = _profiles[i]; var t = p.BarTimes[bar];
        var left = new TpoSavedProfile { From = p.From, To = t, State = p.State, PocRay = p.PocRay, StartLetter = p.StartLetter };
        var right = new TpoSavedProfile { From = t, To = p.To, State = p.State, PocRay = p.PocRay, StartLetter = continuous ? (p.StartLetter + bar) % TpoSettings.Letters : 0 };
        Save(layout, s, mode, x => x == p ? [left, right] : null);
        layout.Modified = true;
        return true;
    }

    public bool AllowUndo(int i) => i >= 0 && i < _profiles.Count && _profiles[i].UndoAt >= 0 && _profiles[i].BarAt(_profiles[i].UndoAt) >= 1;

    /// <summary>Undo last merge: dzieli profil w zapamiętanej granicy (druga część od „A”).</summary>
    public bool Undo(int i, TpoLayout layout, TpoSettings s, SessionMode mode)
    {
        if (!AllowUndo(i)) return false;
        var p = _profiles[i];
        var bar = p.BarAt(p.UndoAt);
        var left = new TpoSavedProfile { From = p.From, To = p.BarTimes[bar], State = p.State, PocRay = p.PocRay, StartLetter = p.StartLetter };
        var right = new TpoSavedProfile { From = p.BarTimes[bar], To = p.To, State = p.State, PocRay = p.PocRay };
        Save(layout, s, mode, x => x == p ? [left, right] : null);
        return true;
    }

    /// <summary>Reset all: układ domyślny (bez scaleń, podziałów, stanów).</summary>
    public static void Reset(TpoLayout layout) { layout.Profiles.Clear(); layout.Modified = false; layout.Version++; }

    /// <summary>Stan / POC ray jednego profilu (<paramref name="i"/> ≥ 0) albo wszystkich (-1).</summary>
    public void SetState(int i, TpoState state, TpoLayout layout, TpoSettings s, SessionMode mode)
    {
        for (var k = 0; k < _profiles.Count; k++) if (i < 0 || k == i) _profiles[k].State = state;
        Save(layout, s, mode, _ => null);
    }

    public void SetPocRay(int i, bool on, TpoLayout layout, TpoSettings s, SessionMode mode)
    {
        for (var k = 0; k < _profiles.Count; k++) if (i < 0 || k == i) _profiles[k].PocRay = on;
        Save(layout, s, mode, _ => null);
    }

    private static TpoSavedProfile Saved(TpoProfile p) =>
        new() { From = p.From, To = p.To, State = p.State, PocRay = p.PocRay, StartLetter = p.StartLetter, UndoAt = p.UndoAt };

    /// <summary>Zapisuje bieżący układ wszystkich profili (wpisy spoza zakresu bieżących profili zostają); <paramref name="map"/> podmienia wybrane profile.</summary>
    private void Save(TpoLayout layout, TpoSettings s, SessionMode mode, Func<TpoProfile, List<TpoSavedProfile>?> map)
    {
        var sig = s.LayoutSignature(mode);
        if (layout.Signature != sig) { layout.Profiles.Clear(); layout.Modified = false; layout.Signature = sig; }
        var list = new List<TpoSavedProfile>();
        if (_profiles.Count > 0)
        {
            long a = _profiles[0].From, b = _profiles[^1].To;
            list.AddRange(layout.Profiles.Where(x => x.To <= a || x.From >= b));
        }
        foreach (var p in _profiles) list.AddRange(map(p) ?? [Saved(p)]);
        layout.Profiles = list;
        layout.Normalize();
        layout.Version++;
    }

    /// <summary>Indeks profilu zawierającego świecę wykresu <paramref name="candleIndex"/>; -1 gdy żaden.</summary>
    public int ProfileOfCandle(int candleIndex)
    {
        for (var i = 0; i < _profiles.Count; i++) if (candleIndex >= _profiles[i].First && candleIndex <= _profiles[i].Last) return i;
        return -1;
    }
}
