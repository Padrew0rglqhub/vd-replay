using System.Text.Json.Serialization;

namespace VdReplay.Core.OrderFlow;

/// <summary>Kolor profilu na wykresie Profile levels (nazwa pola w <see cref="ProfileLevelsSettings"/>).</summary>
public enum LevelColor { PrevDay, PrevWeek, CurDay, CurWeek, Composite, Naked, PrevRth, CurRth, Overnight, PrevOvernight, Custom }

/// <summary>Rodzaj profilu (kolejność rysowania i tag): kompozyt i tygodnie pod spodem, dni na wierzchu.</summary>
public enum LevelKind { Composite, PrevWeek, CurWeek, PrevDay, CurDay, PrevRth, PrevOvernight, PrevCustom, Overnight, Custom, Rth }

/// <summary>
/// Profile levels: profile wolumenu poprzedniego/bieżącego dnia i tygodnia, kompozyt z ostatnich N dni, sesje (RTH, nocna, własne okno) z POC, VAH/VAL,
/// najsilniejszymi HVN/LVN i niezakrytymi POC. Ustawienia mają rozsądne wartości domyślne — bez żadnej konfiguracji wykres wygląda dobrze.
/// </summary>
public sealed class ProfileLevelsSettings
{
    public bool Enabled { get; set; }

    // ── Profiles ──
    public bool PrevDay { get; set; } = true;
    public bool PrevWeek { get; set; } = true;
    public bool CurDay { get; set; } = true;
    public bool CurWeek { get; set; }
    public bool Composite { get; set; } = true;
    public int CompositeDays { get; set; } = 3;
    public bool CompositeToday { get; set; }

    // ── Sessions (godziny RTH i początek dnia z instrumentu) ──
    public bool PrevRth { get; set; } = true;
    public bool CurRth { get; set; } = true;
    public bool Overnight { get; set; } = true;
    public bool PrevOvernight { get; set; }

    // ── Custom (minuty od północy w strefie wykresu; koniec przed początkiem = przez północ) ──
    public bool Custom { get; set; }
    public string CustomName { get; set; } = "LDN";
    public int CustomFromMin { get; set; } = 9 * 60;
    public int CustomToMin { get; set; } = 14 * 60 + 30;
    public bool PrevCustom { get; set; } = true;

    // ── Levels ──
    public bool ShowPoc { get; set; } = true;
    public bool ShowVa { get; set; } = true;
    public bool ShadeVa { get; set; } = true;
    public bool ShowHvn { get; set; } = true;
    public bool ShowLvn { get; set; } = true;
    public bool ShowNaked { get; set; } = true;
    public int NakedDays { get; set; } = 10;

    // ── Nodes ──
    public int MaxNodes { get; set; } = 1;
    /// <summary>Tylko węzły w tej odległości od ceny w % ceny; 0 = wszędzie.</summary>
    public double NodeRangePct { get; set; } = 1.0;
    public int SmoothRows { get; set; } = 2;
    public int NodeLook { get; set; } = 6;

    // ── Histogram ──
    public bool HistPrevDay { get; set; }
    public bool HistCurDay { get; set; }
    public bool HistSessions { get; set; } = true;
    public bool HistComposite { get; set; } = true;
    public int HistWidthPct { get; set; } = 35;
    public int CompWidthPx { get; set; } = 140;
    public int HistOpacity { get; set; } = 55;
    public bool ShowShape { get; set; } = true;

    // ── Labels ──
    public bool ShowLabels { get; set; } = true;
    public bool ShowPrices { get; set; } = true;
    public bool ShowDistance { get; set; } = true;
    public int MergeTicks { get; set; } = 8;
    public int NearTicks { get; set; } = 24;
    public bool NodeLabels { get; set; } = true;

    // ── Draw ──
    /// <summary>true = linie od lewej krawędzi wykresu; false = od początku profilu.</summary>
    public bool FullWidth { get; set; }
    public bool ShowLegend { get; set; } = true;
    public bool Glow { get; set; } = true;

    // ── Profile ──
    public int RowTicks { get; set; } = 4;
    public int ValueAreaPct { get; set; } = 70;

    // ── Colors (HEX; null = domyślny) ──
    public string? PrevDayColor { get; set; }
    public string? PrevWeekColor { get; set; }
    public string? CurDayColor { get; set; }
    public string? CurWeekColor { get; set; }
    public string? CompositeColor { get; set; }
    public string? NakedColor { get; set; }
    public string? PrevRthColor { get; set; }
    public string? CurRthColor { get; set; }
    public string? OvernightColor { get; set; }
    public string? PrevOvernightColor { get; set; }
    public string? CustomColor { get; set; }

    // ── Style ──
    public int PocWidth { get; set; } = 2;
    public int LineAlpha { get; set; } = 225;
    public int NodeAlpha { get; set; } = 140;

    public static string DefaultColor(LevelColor c) => c switch
    {
        LevelColor.PrevDay => "#4DA3FF", LevelColor.PrevWeek => "#A78BFA", LevelColor.CurDay => "#F5A524", LevelColor.CurWeek => "#2DD4BF",
        LevelColor.Composite => "#F472B6", LevelColor.Naked => "#FACC15", LevelColor.PrevRth => "#38BDF8", LevelColor.CurRth => "#FB923C",
        LevelColor.Overnight => "#A3E635", LevelColor.PrevOvernight => "#65A30D", _ => "#E879F9",
    };

    public string? ColorOf(LevelColor c) => c switch
    {
        LevelColor.PrevDay => PrevDayColor, LevelColor.PrevWeek => PrevWeekColor, LevelColor.CurDay => CurDayColor, LevelColor.CurWeek => CurWeekColor,
        LevelColor.Composite => CompositeColor, LevelColor.Naked => NakedColor, LevelColor.PrevRth => PrevRthColor, LevelColor.CurRth => CurRthColor,
        LevelColor.Overnight => OvernightColor, LevelColor.PrevOvernight => PrevOvernightColor, _ => CustomColor,
    };

    public void SetColor(LevelColor c, string? hex)
    {
        switch (c)
        {
            case LevelColor.PrevDay: PrevDayColor = hex; break;
            case LevelColor.PrevWeek: PrevWeekColor = hex; break;
            case LevelColor.CurDay: CurDayColor = hex; break;
            case LevelColor.CurWeek: CurWeekColor = hex; break;
            case LevelColor.Composite: CompositeColor = hex; break;
            case LevelColor.Naked: NakedColor = hex; break;
            case LevelColor.PrevRth: PrevRthColor = hex; break;
            case LevelColor.CurRth: CurRthColor = hex; break;
            case LevelColor.Overnight: OvernightColor = hex; break;
            case LevelColor.PrevOvernight: PrevOvernightColor = hex; break;
            default: CustomColor = hex; break;
        }
    }

    public void Normalize()
    {
        CompositeDays = Math.Clamp(CompositeDays, 2, 20);
        NakedDays = Math.Clamp(NakedDays, 1, 30);
        CustomFromMin = Math.Clamp(CustomFromMin, 0, 1439); CustomToMin = Math.Clamp(CustomToMin, 0, 1439);
        if (CustomFromMin == CustomToMin) CustomToMin = (CustomFromMin + 60) % 1440;
        CustomName = string.IsNullOrWhiteSpace(CustomName) ? "C" : CustomName.Trim();
        if (CustomName.Length > 8) CustomName = CustomName[..8];
        MaxNodes = Math.Clamp(MaxNodes, 1, 10);
        NodeRangePct = Math.Clamp(NodeRangePct, 0, 10);
        SmoothRows = Math.Clamp(SmoothRows, 0, 20); NodeLook = Math.Clamp(NodeLook, 1, 50);
        HistWidthPct = Math.Clamp(HistWidthPct, 10, 100); CompWidthPx = Math.Clamp(CompWidthPx, 60, 400); HistOpacity = Math.Clamp(HistOpacity, 10, 100);
        MergeTicks = Math.Clamp(MergeTicks, 0, 100); NearTicks = Math.Clamp(NearTicks, 0, 400);
        RowTicks = Math.Clamp(RowTicks, 1, 200); ValueAreaPct = Math.Clamp(ValueAreaPct, 10, 99);
        PocWidth = Math.Clamp(PocWidth, 1, 6); LineAlpha = Math.Clamp(LineAlpha, 30, 255); NodeAlpha = Math.Clamp(NodeAlpha, 20, 255);
        foreach (LevelColor c in Enum.GetValues<LevelColor>()) SetColor(c, ProfileColor.Normalize(ColorOf(c)));
    }

    /// <summary>
    /// Podpis ustawień, które zmieniają liczone profile (które profile, okna, wiersz, Value Area, wygładzanie). Ustawienia wyglądu go nie zmieniają,
    /// więc przełączenie koloru, etykiet czy histogramu niczego nie przelicza.
    /// </summary>
    public int ComputeSignature()
    {
        var h = new HashCode();
        h.Add(PrevDay); h.Add(PrevWeek); h.Add(CurDay); h.Add(CurWeek); h.Add(Composite); h.Add(CompositeDays); h.Add(CompositeToday);
        h.Add(PrevRth); h.Add(CurRth); h.Add(Overnight); h.Add(PrevOvernight);
        h.Add(Custom); h.Add(CustomFromMin); h.Add(CustomToMin); h.Add(PrevCustom);
        h.Add(ShowNaked); h.Add(NakedDays); h.Add(SmoothRows); h.Add(NodeLook); h.Add(RowTicks); h.Add(ValueAreaPct);
        return h.ToHashCode();
    }

    [JsonIgnore] public bool Any => Enabled;
}

/// <summary>Węzeł profilu: HVN (szczyt) albo LVN (dolina) z siłą do wyboru najsilniejszych.</summary>
public sealed record LevelNode(double Price, bool High, double Score);

/// <summary>Wynik analizy profilu: POC, Value Area, wiersze, węzły i kształt.</summary>
public sealed class LevelStats
{
    public double Poc, Vah, Val, Lo, Hi, Total;
    public int RowTicks = 1;
    /// <summary>Wiersz 0 = grupa ticków o indeksie <c>MinRow</c> (floor(idx / RowTicks)); <c>Rows[i]</c> = wolumen wiersza.</summary>
    public long MinRow;
    public double[] Rows = [];
    public int PocRow, VaUp, VaDn;
    public List<LevelNode> Nodes = [];
    public string Shape = "";

    public double RowBottom(int i, double tick) => (MinRow + i) * RowTicks * tick - tick / 2;
    public double RowTop(int i, double tick) => (MinRow + i + 1) * RowTicks * tick - tick / 2;
}

/// <summary>Profil wolumenu na poziomach ticków (gęsta tablica od <see cref="MinIdx"/>): suma świec footprintu zakresu.</summary>
public sealed class LevelProfile
{
    public int MinIdx;
    public double[] Vol = [];
    public double Total;
    /// <summary>Najniższy i najwyższy poziom, na którym były transakcje (Lo &gt; Hi = pusty).</summary>
    public int Lo = int.MaxValue, Hi = int.MinValue;

    public bool IsEmpty => Total <= 0 || Vol.Length == 0;
    public const int MaxLevels = 400_000;

    public static LevelProfile FromBar(FootprintBar bar) { var b = new Builder(); b.Add(bar); return b.ToProfile(); }

    public static LevelProfile Sum(IEnumerable<LevelProfile> parts) { var b = new Builder(); foreach (var p in parts) b.Add(p); return b.ToProfile(); }

    /// <summary>Sumuje profile i świece; <see cref="ToProfile"/> robi z tego gęstą tablicę (można dokładać dalej).</summary>
    public sealed class Builder
    {
        private readonly Dictionary<int, double> _v = [];
        private int _lo = int.MaxValue, _hi = int.MinValue;
        private double _total;

        public void Add(FootprintBar bar)
        {
            foreach (var l in bar.Levels)
            {
                if (l.Volume <= 0) continue;
                _v.TryGetValue(l.Idx, out var x); _v[l.Idx] = x + l.Volume; _total += l.Volume;
                if (l.Idx < _lo) _lo = l.Idx;
                if (l.Idx > _hi) _hi = l.Idx;
            }
        }

        public void Add(LevelProfile p)
        {
            for (var i = 0; i < p.Vol.Length; i++)
            {
                var v = p.Vol[i]; if (v <= 0) continue;
                var idx = p.MinIdx + i;
                _v.TryGetValue(idx, out var x); _v[idx] = x + v; _total += v;
                if (idx < _lo) _lo = idx;
                if (idx > _hi) _hi = idx;
            }
        }

        /// <summary>Profil z tego, co zebrano, plus opcjonalnie jedna świeca (część „na żywo”) — bez zmiany buildera.</summary>
        public LevelProfile ToProfile(FootprintBar? extra = null)
        {
            var lo = _lo; var hi = _hi; var total = _total;
            if (extra is not null)
                foreach (var l in extra.Levels)
                {
                    if (l.Volume <= 0) continue;
                    total += l.Volume; if (l.Idx < lo) lo = l.Idx; if (l.Idx > hi) hi = l.Idx;
                }
            if (total <= 0 || lo > hi || (long)hi - lo + 1 > MaxLevels) return new LevelProfile();
            var arr = new double[hi - lo + 1];
            foreach (var kv in _v) arr[kv.Key - lo] += kv.Value;
            if (extra is not null) foreach (var l in extra.Levels) if (l.Volume > 0) arr[l.Idx - lo] += l.Volume;
            return new LevelProfile { MinIdx = lo, Vol = arr, Total = total, Lo = lo, Hi = hi };
        }
    }
}

/// <summary>Analiza profilu: POC i Value Area (te same reguły co profile Left/Right/Step), węzły HVN/LVN i kształt.</summary>
public static class LevelAnalysis
{
    public static LevelStats? Analyze(LevelProfile p, double tick, ProfileLevelsSettings s) =>
        Analyze(p, tick, s.RowTicks, s.ValueAreaPct, s.SmoothRows, s.NodeLook);

    public static LevelStats? Analyze(LevelProfile p, double tick, int rowTicks, int vaPct, int smoothRows, int nodeLook)
    {
        if (p.IsEmpty) return null;
        rowTicks = Math.Max(1, rowTicks);
        var minRow = Floor(p.MinIdx, rowTicks); var maxRow = Floor(p.MinIdx + p.Vol.Length - 1, rowTicks);
        var n = (int)(maxRow - minRow + 1);
        var v = new double[n];
        for (var i = 0; i < p.Vol.Length; i++) if (p.Vol[i] > 0) v[(int)(Floor(p.MinIdx + i, rowTicks) - minRow)] += p.Vol[i];

        // POC i Value Area: ten sam algorytm co dla pozostałych profili (VolumeProfile.Mark)
        var pd = new ProfileData { Step = 1, Idx = new int[n], Value = v, Buy = new int[n], Sell = new int[n] };
        for (var i = 0; i < n; i++) pd.Idx[i] = (int)(minRow + i);
        VolumeProfile.Mark(pd, VaField.Volume, vaPct);
        int poc = pd.Poc, dn = pd.Val, up = pd.Vah;

        var st = new LevelStats { RowTicks = rowTicks, MinRow = minRow, Rows = v, PocRow = poc, VaUp = up, VaDn = dn, Total = p.Total };
        // cena POC = tick o największym wolumenie wewnątrz wiersza POC; VAH/VAL = skrajne ticki wierszy Value Area
        st.Poc = BestTick(p, minRow + poc, rowTicks) * tick;
        st.Vah = ((minRow + up) * rowTicks + rowTicks - 1) * tick;
        st.Val = (minRow + dn) * (double)rowTicks * tick;
        st.Lo = p.Lo * tick; st.Hi = p.Hi * tick;

        var sm = new double[n];
        for (var i = 0; i < n; i++)
        {
            double sum = 0; var cnt = 0;
            for (var k = Math.Max(0, i - smoothRows); k <= Math.Min(n - 1, i + smoothRows); k++) { sum += v[k]; cnt++; }
            sm[i] = sum / cnt;
        }
        st.Shape = ShapeOf(sm, poc, up, dn);
        st.Nodes = Nodes(sm, poc, nodeLook, minRow, rowTicks, tick, p);
        return st;
    }

    private static long Floor(long a, long b) { var q = a / b; return (a % b != 0 && (a < 0) != (b < 0)) ? q - 1 : q; }

    private static long BestTick(LevelProfile p, long row, int rowTicks)
    {
        long best = row * rowTicks; double bv = -1;
        for (var k = 0; k < rowTicks; k++)
        {
            var idx = row * rowTicks + k; var i = idx - p.MinIdx;
            if (i < 0 || i >= p.Vol.Length) continue;
            if (p.Vol[i] > bv) { bv = p.Vol[i]; best = idx; }     // remis: niższy tick
        }
        return best;
    }

    /// <summary>Węzły z wygładzonego profilu: szczyt = HVN (siła: wysokość względem maksimum + wybitność nad dolinami obok), dolina = LVN (siła: głębokość między ramionami).</summary>
    private static List<LevelNode> Nodes(double[] sm, int poc, int look, long minRow, int rowTicks, double tick, LevelProfile p)
    {
        var res = new List<LevelNode>();
        var n = sm.Length;
        var sMax = sm.Length == 0 ? 0 : sm.Max();
        if (n < 2 * look + 3 || sMax <= 0) return res;
        for (var i = look; i < n - look; i++)
        {
            bool isPeak = sm[i] > sm[i - 1], isTrough = sm[i] < sm[i - 1];
            for (var k = 1; k <= look && (isPeak || isTrough); k++)
            {
                if (sm[i - k] > sm[i] || sm[i + k] > sm[i]) isPeak = false;
                if (sm[i - k] < sm[i] || sm[i + k] < sm[i]) isTrough = false;
            }
            if (isPeak && Math.Abs(i - poc) > look)
            {
                var lMin = RangeMin(sm, Math.Max(0, i - 4 * look), i - 1, sm[i]); var rMin = RangeMin(sm, i + 1, Math.Min(n - 1, i + 4 * look), sm[i]);
                var prom = (sm[i] - Math.Max(lMin, rMin)) / sMax;
                res.Add(new LevelNode(BestTick(p, minRow + i, rowTicks) * tick, true, sm[i] / sMax * 0.5 + prom));
            }
            if (isTrough)
            {
                var lMax = RangeMax(sm, Math.Max(0, i - 4 * look), i - 1, sm[i]); var rMax = RangeMax(sm, i + 1, Math.Min(n - 1, i + 4 * look), sm[i]);
                var shoulder = Math.Min(lMax, rMax);
                if (shoulder > 0) res.Add(new LevelNode(((minRow + i) * rowTicks + (rowTicks - 1) / 2) * tick, false, (1 - sm[i] / shoulder) * shoulder / sMax));
            }
        }
        return res;
    }

    private static double RangeMin(double[] a, int from, int to, double def) { if (to < from) return def; var m = double.MaxValue; for (var i = from; i <= to; i++) m = Math.Min(m, a[i]); return m; }
    private static double RangeMax(double[] a, int from, int to, double def) { if (to < from) return def; var m = double.MinValue; for (var i = from; i <= to; i++) m = Math.Max(m, a[i]); return m; }

    /// <summary>Kształt z wygładzonego rozkładu: dwa mocne szczyty z cienką doliną = Double distribution, szeroki obszar = Trend, POC wysoko = P, nisko = b, środek = D.</summary>
    public static string ShapeOf(double[] sm, int poc, int up, int dn)
    {
        var n = sm.Length;
        if (n < 8) return "";
        var max = sm.Max();
        var peaks = new List<int>();
        for (var i = 2; i < n - 2; i++)
            if (sm[i] >= sm[i - 1] && sm[i] >= sm[i + 1] && sm[i] >= sm[i - 2] && sm[i] >= sm[i + 2] && sm[i] >= 0.6 * max) peaks.Add(i);
        for (var a = 0; a < peaks.Count; a++)
            for (var b = a + 1; b < peaks.Count; b++)
            {
                if (peaks[b] - peaks[a] < n / 5) continue;
                var valley = double.MaxValue;
                for (var k = peaks[a]; k <= peaks[b]; k++) valley = Math.Min(valley, sm[k]);
                if (valley <= 0.35 * max) return "Double distribution";
            }
        double pos = (poc + 0.5) / n, vaWidth = (up - dn + 1) / (double)n;
        if (vaWidth > 0.6) return "Trend (elongated)";
        if (pos > 0.62) return "P-shape";
        if (pos < 0.38) return "b-shape";
        return "D-shape";
    }
}

/// <summary>Znacznik poziomu na wykresie (linia + etykieta).</summary>
public sealed class LevelMark
{
    public double Price;
    public string Tag = "", Kind = "";
    public LevelColor Color;
    /// <summary>Priorytet etykiety: mniejszy = ważniejszy.</summary>
    public int Pri;
    public long StartSec;
    public bool Node, Naked, Poc;
}

/// <summary>Jeden widok profilu: statystyki + okno czasu + rodzaj (do koloru, histogramu i etykiety).</summary>
public sealed class LevelView
{
    public LevelKind Kind;
    public string Tag = "", Name = "";
    public LevelColor Color;
    public long FromSec, ToSec;
    public LevelStats Stats = null!;
    /// <summary>Okno jeszcze trwa na chwili odniesienia (sesja/dzień bieżący).</summary>
    public bool Live;
    public int Pri;
    public bool Docked => Kind == LevelKind.Composite;
}

/// <summary>Niezakryty POC: cena, data dnia, od kiedy rysować (koniec dnia) i numer dnia wstecz (1 = poprzedni).</summary>
public sealed record NakedPoc(double Price, string Label, long StartSec, int DaysBack);

/// <summary>Wynik liczenia profili na chwilę odniesienia. <c>Pending</c> = brakuje jeszcze dni z archiwum (liczą się w tle), wynik częściowy.</summary>
public sealed class LevelResult
{
    public List<LevelView> Views = [];
    public List<NakedPoc> Naked = [];
    public bool Pending;
}

/// <summary>Zamiana wyniku profili na znaczniki poziomów (POC, VAH/VAL, najsilniejsze węzły blisko ceny, niezakryte POC) i łączenie etykiet.</summary>
public static class LevelMarks
{
    public static List<LevelMark> Build(LevelResult r, ProfileLevelsSettings s, double px)
    {
        var ms = new List<LevelMark>();
        bool Near(double q) => s.NodeRangePct <= 0 || double.IsNaN(px) || Math.Abs(q - px) <= px * s.NodeRangePct / 100.0;
        foreach (var v in r.Views)
        {
            var st = v.Stats;
            if (s.ShowPoc) ms.Add(new LevelMark { Price = st.Poc, Tag = v.Tag, Kind = "POC", Color = v.Color, Pri = v.Pri, StartSec = v.FromSec, Poc = true });
            if (s.ShowVa)
            {
                ms.Add(new LevelMark { Price = st.Vah, Tag = v.Tag, Kind = "VAH", Color = v.Color, Pri = v.Pri + 1, StartSec = v.FromSec });
                ms.Add(new LevelMark { Price = st.Val, Tag = v.Tag, Kind = "VAL", Color = v.Color, Pri = v.Pri + 1, StartSec = v.FromSec });
            }
            if (s.ShowHvn)
                foreach (var nd in st.Nodes.Where(q => q.High && Near(q.Price)).OrderByDescending(q => q.Score).Take(s.MaxNodes))
                    ms.Add(new LevelMark { Price = nd.Price, Tag = v.Tag, Kind = "HVN", Color = v.Color, Pri = 50 + v.Pri, StartSec = v.FromSec, Node = true });
            if (s.ShowLvn)
                foreach (var nd in st.Nodes.Where(q => !q.High && Near(q.Price)).OrderByDescending(q => q.Score).Take(s.MaxNodes))
                    ms.Add(new LevelMark { Price = nd.Price, Tag = v.Tag, Kind = "LVN", Color = v.Color, Pri = 60 + v.Pri, StartSec = v.FromSec, Node = true });
        }
        if (s.ShowNaked)
            foreach (var n in r.Naked)
            {
                if (n.DaysBack == 1 && s.PrevDay && s.ShowPoc) continue;       // już narysowany jako POC poprzedniego dnia
                ms.Add(new LevelMark { Price = n.Price, Tag = "nPOC", Kind = n.Label, Color = LevelColor.Naked, Pri = 5, StartSec = n.StartSec, Naked = true });
            }
        return ms;
    }
}

/// <summary>Grupa poziomów blisko siebie, pokazana jako jedna etykieta.</summary>
public sealed class LabelGroup
{
    public List<LevelMark> Marks = [];
    public double Price;
}

/// <summary>Łączenie etykiet bliskich poziomów i układanie ich bez nakładania (logika bez WPF).</summary>
public static class LevelLabels
{
    public static string NameOf(LevelMark m) => m.Naked ? $"nPOC {m.Kind}" : $"{m.Tag} {m.Kind}";

    /// <summary>Poziomy w odległości do <paramref name="mergeTicks"/> ticków od pierwszego w grupie (rosnąco po cenie) trafiają do jednej grupy; w grupie ważniejsze pierwsze.</summary>
    public static List<LabelGroup> Group(IEnumerable<LevelMark> marks, int mergeTicks, double tick)
    {
        var groups = new List<List<LevelMark>>();
        var tol = mergeTicks * tick + 1e-9;
        foreach (var m in marks.OrderBy(q => q.Price))
        {
            var g = groups.Count > 0 ? groups[^1] : null;
            if (g is not null && Math.Abs(m.Price - g[0].Price) <= tol) g.Add(m); else groups.Add([m]);
        }
        return groups.Select(g => { var l = g.OrderBy(q => q.Pri).ToList(); return new LabelGroup { Marks = l, Price = l.Average(q => q.Price) }; }).ToList();
    }

    /// <summary>
    /// Układ pionowy etykiet o wysokości <paramref name="h"/>: <paramref name="ys"/> = pożądane środki (rosnąco), wynik = górne krawędzie bez nakładania
    /// (przesuwane w dół tylko tyle, ile trzeba; jeśli stos wychodzi poza dół, cofany w górę).
    /// </summary>
    public static double[] Place(IReadOnlyList<double> ys, double h, double gap, double bottom)
    {
        var tops = new double[ys.Count];
        var last = double.NegativeInfinity;
        for (var i = 0; i < ys.Count; i++) { tops[i] = Math.Max(ys[i] - h / 2, last + gap); last = tops[i] + h; }
        if (ys.Count > 0 && last > bottom)
            for (var i = ys.Count - 1; i >= 0; i--)
            {
                var maxTop = i == ys.Count - 1 ? bottom - h : tops[i + 1] - gap - h;
                if (tops[i] > maxTop) tops[i] = maxTop;
            }
        return tops;
    }
}
