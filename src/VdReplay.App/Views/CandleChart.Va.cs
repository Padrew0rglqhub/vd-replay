using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>Narzędzia paska Volume Analysis rysowane na wykresie: profile Left/Right (dane z poziomów ticków, jak footprint; w replayu tylko ticki ≤ T).</summary>
public sealed partial class CandleChart
{
    private VaSettings? _va;
    private bool _vaPending;
    private static readonly string[] PeriodBrushKeys = ["VaBrush", "MutedBrush", "AccentBrush", "TextSoftBrush", "DownBrush"];
    private readonly Dictionary<(string, double), Brush> _vaBrushes = [];

    /// <summary>Ustawienia narzędzi VA wykresu (profile, VWAP…); zmiana = przerysowanie.</summary>
    public void SetVa(VaSettings? va, Action? changed = null, string? drawMode = null, Action? drawDone = null)
    {
        _va = va; _vaChanged = changed; _drawDone = drawDone;
        if (_drawMode != drawMode) { _drawMode = drawMode; _drawAnchor = -1; }
        if (_va is null || _va.CustomProfiles.All(x => x.Id != _selProfile)) _selProfile = 0;
        InvalidateBase();
    }

    private Brush VaBrush(string key, double opacity)
    {
        if (_vaBrushes.TryGetValue((key, opacity), out var b)) return b;
        return _vaBrushes[(key, opacity)] = Dim(Res(key), opacity);
    }

    /// <summary>Pędzel profilu: kolor wybrany przez użytkownika (HEX z ustawień) albo klucz z palety, z zadanym kryciem.</summary>
    private Brush ProfBrush(string key, string? hex, double opacity)
    {
        if (!ProfileColor.TryParse(hex, out var r, out var g, out var b)) return VaBrush(key, opacity);
        var ck = (ProfileColor.Format(r, g, b), opacity);
        if (_vaBrushes.TryGetValue(ck, out var br)) return br;
        if (_vaBrushes.Count > 400) _vaBrushes.Clear();   // przeciąganie suwaka krycia nie zalewa pamięci
        var nb = new SolidColorBrush(Color.FromRgb(r, g, b)) { Opacity = opacity }; nb.Freeze();
        return _vaBrushes[ck] = nb;
    }

    /// <summary>Ostatnie dane wykresu: koniec ostatniej świecy, w replayu najwyżej koniec minuty kursora T (to samo odniesienie co profile Left/Right; stabilne w obrębie minuty).</summary>
    private long HistRef() => HistoryWindow.Reference(_c[_n - 1].Time + EdgeSec, _engine is null ? null : _engine.OpenMinuteSec);

    /// <summary>Granica historii narzędzia [s UTC] (long.MinValue = All).</summary>
    private long HistBoundary(HistorySpan h) => h.All ? long.MinValue : h.Boundary(HistRef());

    /// <summary>Indeks pierwszej świecy objętej historią narzędzia (0 dla All; ostatnia świeca jest zawsze objęta).</summary>
    private int HistIndex(HistorySpan h) => h.All || _n == 0 ? 0 : Math.Min(LowerIndex(h.Boundary(HistRef())), _n - 1);

    private Pen? _histPen;

    /// <summary>Delikatna pionowa kreska (przerywana, kolor Line) tam, gdzie kończy się historia narzędzia (tylko gdy granica jest w widoku), z nazwą narzędzia przy dolnej krawędzi pola ceny.</summary>
    private void DrawHistoryMarks(DrawingContext dc, double pw, double ph, double th, int first, int last)
    {
        if (_n == 0 || first >= last) return;
        var marks = new List<(int Idx, string Name, string Span)>(8);
        void Add(string name, HistorySpan h) { if (h.All) return; var i = HistIndex(h); if (i > first && i <= last) marks.Add((i, name, h.Label)); }
        if (_feed is not null && _fps is { Enabled: true } f) Add("FOOTPRINT", f.History);
        if (_va is not null && _feed is not null)
        {
            if (_va.Steps.Any(x => x.Enabled)) foreach (var s in _va.Steps.Where(x => x.Enabled)) Add("STEP PROFILE", s.History);
            foreach (var s in _va.Vwaps.Where(x => x.Enabled)) Add("VWAP", s.History);
            foreach (var s in _va.Power.Where((x, k) => x.Enabled || _va.PowerRth?[k].Enabled == true)) Add("BIG TRADES", s.History);
            if (_va.Bubbles.Enabled) Add("ORDER BUBBLES", _va.Bubbles.History);
            if (_va.TimeStats is { Enabled: true } ts) Add("TIME STATISTICS", ts.History);
            if (_va.TimeHist is { Enabled: true } th2) Add("TIME HISTOGRAM", th2.History);
        }
        if (_ind is { Any: true } ind) Add("DELTA / CVD", ind.History);
        if (marks.Count == 0) return;
        if (_histPen is null) { _histPen = new Pen(Dim(_line, 0.8), 1) { DashStyle = new DashStyle([3, 4], 0) }; _histPen.Freeze(); }
        foreach (var g in marks.GroupBy(x => x.Idx).OrderBy(x => x.Key))
        {
            var x = Math.Floor(XCenter(g.Key) - _barW / 2) + 0.5;
            if (x < 2 || x > pw - 2) continue;
            dc.DrawLine(_histPen, new Point(x, 0), new Point(x, th));   // bez podpisu — user: napisy „history …” przeszkadzały
        }
    }

    /// <summary>Szerokość świecy w sekundach: interwał czasowy = jego długość (min. 60 s); V/T = typowy czas trwania świecy (średnia z ostatnich do 50), min. 1 s — do ekstrapolacji za ostatnią świecą.</summary>
    private long SpanSec => Tk ? TickSpanSec() : Math.Max(60, _iv.Minutes * 60L);

    /// <summary>Koniec świecy w sekundach od jej otwarcia przy mapowaniu czasu na świece: interwał czasowy = jego długość; V/T = 1 s (świeca obejmuje czas do otwarcia następnej, brzeg „do” bierze świece otwarte w tej sekundzie).</summary>
    private long EdgeSec => Tk ? 1 : SpanSec;

    /// <summary>Order flow świec o czasie otwarcia z [from, to) sklejony w jeden zakres poziomów (profile, własne profile). Świece czasowe: z minut ticków (w replayu do T), V/T: ze świec zbudowanych przez builder. Null = brak danych (<paramref name="pend"/> = dzień jeszcze się liczy).</summary>
    private FootprintBar? RangeBar(long from, long to, out bool pend)
    {
        if (!Tk) return _feed!.Range(from, to, _engine, out pend);
        pend = false;
        return Vt is { } vt ? _feed!.RangeTick(vt, LowerIndex(from), LowerIndex(to) - 1) : null;
    }

    private long TickSpanSec()
    {
        if (_n < 2) return 60;
        var a = Math.Max(0, _n - 50);
        return Math.Max(1, (_c[_n - 1].Time - _c[a].Time) / Math.Max(1, _n - 1 - a));
    }
    /// <summary>Najmniejsza wysokość wiersza profilu na ekranie [px]: poziomy łączone tak, żeby słupek miał miejsce na 1 px przerwy.</summary>
    private const double ProfileRowPx = 4;
    private readonly List<(FormattedText T, Point P)> _vaLabels = [];

    /// <summary>Pod świecami: profile.</summary>
    private void DrawVaBack(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last)
    {
        _vaPending = false; _vaLabels.Clear();
        if (_feed is null || _inst is null) return;
        if (_va is not null)
        {
            var t = Now();
            if (_va.Left.Enabled) DrawSideProfile(dc, _va.Left, true, pw, ph, lo, hi, first, last);
            if (_va.Right.Enabled) DrawSideProfile(dc, _va.Right, false, pw, ph, lo, hi, first, last);
            var t2 = Now(); ToolTicks[TP.Side] += t2 - t;
            foreach (var sp in _va.Steps) if (sp.Enabled) DrawStepProfile(dc, sp, pw, ph, lo, hi, first, last);
            var t3 = Now(); ToolTicks[TP.Step] += t3 - t2;
            DrawCustomProfiles(dc, pw, ph, lo, hi);
            ToolTicks[TP.CustomProf] += Now() - t3;
        }
        DrawLevelsBack(dc, pw, ph, lo, hi);
        DrawFlowBack(dc, pw, ph, lo, hi);
    }

    /// <summary>Indeks pierwszej świecy o czasie &gt;= <paramref name="time"/> (n, gdy wszystkie wcześniejsze).</summary>
    private int LowerIndex(long time)
    {
        int lo = 0, hi = _n;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (_c[m].Time < time) lo = m + 1; else hi = m; }
        return lo;
    }

    /// <summary>Lewa krawędź slotu świecy, od której zaczyna się czas <paramref name="time"/> (po ostatniej świecy: jej prawa krawędź).</summary>
    private double XOfTime(long time)
    {
        var i = LowerIndex(time);
        return i >= _n ? XCenter(_n - 1) + _barW / 2 : XCenter(i) - _barW / 2;
    }

    /// <summary>Step profile: osobny profil dla każdego okresu w widocznym zakresie; histogram rośnie w prawo od początku okresu (40% jego szerokości).</summary>
    private void DrawStepProfile(DrawingContext dc, StepProfileSettings s, double pw, double ph, double lo, double hi, int first, int last)
    {
        var visFrom = _c[first].Time; var visTo = _c[last].Time + EdgeSec;
        // History: tylko dane od granicy; okres, który ją przecina, liczy się od granicy (pierwszy profil jest wtedy krótszy)
        var bound = HistBoundary(s.History);
        if (visTo <= bound) return;
        visFrom = Math.Max(visFrom, bound);
        const int step = 1;   // jak w profilach bocznych: wartości nie zależą od skali pionowej
        if (s.Mode == StepMode.Session)
        {
            foreach (var (a0, b) in VaSessions.Windows(s.Session, _inst!, s.CustomFromMin, s.CustomToMin, visFrom, visTo))
            {
                var a = Math.Max(a0, bound); if (b <= a) continue;
                // od pierwszej do ostatniej świecy sesji (luki bez świec — np. przerwa 17-18 NY — nie rozciągają profilu)
                var i0 = LowerIndex(a); var i1 = LowerIndex(b) - 1;
                if (i0 >= _n || i1 < i0) continue;
                DrawStepWindow(dc, s, a, b, XCenter(i0) - _barW / 2, XCenter(i1) + _barW / 2, step, pw, ph, lo, hi);
            }
            return;
        }
        var start = VaPeriods.Start(visFrom, s.Unit, s.Value);
        for (var guard = 0; start < visTo && guard < 60; guard++)
        {
            var end = VaPeriods.Next(start, s.Unit, s.Value);
            var a = Math.Max(start, bound);
            if (LowerIndex(a) < _n) DrawStepWindow(dc, s, a, end, XOfTime(a), XOfTime(end), step, pw, ph, lo, hi);
            start = end;
        }
    }

    private void DrawStepWindow(DrawingContext dc, StepProfileSettings s, long start, long end, double xl, double xr, int step, double pw, double ph, double lo, double hi)
    {
        if (!StepSideGeometry.Visible(s.Side, xl, xr, s.WidthPercent, pw)) return;
        var (baseX, dir, maxW) = StepSideGeometry.Place(s.Side, xl, xr, s.WidthPercent);
        var bar = RangeBar(start, end, out var pend);
        if (pend) _vaPending = true;
        if (bar is null) return;
        var pd = VolumeProfile.Build(bar, s.Field, step, s.VaPercent);
        DrawProfile(dc, pd, s.Field, s.PocOn, s.VaOn, s.Labels && maxW > 110, "", "VaBrush", baseX, dir, maxW, pw, ph, lo, hi, -1, s.Color, s.Opacity);
    }

    private static readonly string[] VwapBrushKeys = ["PocBrush", "VaBrush", "TextSoftBrush", "ImbBuyBrush", "ImbSellBrush"];
    private readonly List<(string Name, string Key, VwapSettings S, VwapResult R)> _vwapFrame = [];

    /// <summary>Nad świecami: VWAP #1–#5 (linia, pasma odchylenia, MPD, przedłużenia w prawo) i komunikat o liczeniu.</summary>
    private void DrawVaFront(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last)
    {
        _vwapFrame.Clear();
        foreach (var (t, p) in _vaLabels) dc.DrawText(t, p);
        if (!Tk) DrawBarSelection(dc, ph);   // wybór świecy do taśmy: V/T później
        var tv = Now();
        if (_va is not null) for (var k = 0; k < _va.Vwaps.Length; k++) if (_va.Vwaps[k].Enabled) DrawVwap(dc, k, pw, ph, lo, hi, first, last);
        DrawCustomVwaps(dc, pw, ph, lo, hi, first, last);
        ToolTicks[TP.Vwap] += Now() - tv;
        DrawPowerTrades(dc, pw, ph, lo, hi, first, last);
        DrawOrderBubbles(dc, pw, ph, lo, hi, first, last);
        DrawLevelsFront(dc, pw, ph, lo, hi);
        DrawFlowFront(dc, pw, ph, lo, hi, first, last);
        if (_vaPending) dc.DrawText(Txt("Calculating profile…", 11, _muted), new Point(10, 62));
    }

    private void DrawSideProfile(DrawingContext dc, SideProfileSettings s, bool left, double pw, double ph, double lo, double hi, int first, int last)
    {
        // odniesienie = ostatnie dane wykresu (replay: T), to samo dla Left i Right; widok (przewijanie/zoom) wpływa tylko na „Visible range”
        var refSec = VaPeriods.Reference(_c[_n - 1].Time + EdgeSec, _engine is null ? null : _engine.OpenMinuteSec);
        const int step = 1;   // wartości profilu z pełnych poziomów: zoom pionowy zmienia tylko łączenie słupków przy rysowaniu (DrawProfile)
        var k = 0;
        var sessStart = VaSessions.CurrentSessionStart(_inst!, refSec - 1);
        foreach (var period in s.Periods)
        {
            var (f, t) = VaPeriods.Range(period, refSec, _c[0].Time, _c[first].Time, _c[last].Time + EdgeSec, sessStart);
            var colorKey = PeriodBrushKeys[k++ % PeriodBrushKeys.Length];
            if (t <= f) continue;
            var pend = false;
            // V/T: widoczny zakres = dokładnie widoczne świece (kilka świec może otwierać się w tej samej sekundzie)
            var bar = Tk && period == VaPeriod.VisibleRange ? (Vt is { } vtv ? _feed!.RangeTick(vtv, first, last) : null) : RangeBar(f, t, out pend);
            if (pend) _vaPending = true;
            if (bar is null) continue;
            var pd = VolumeProfile.Build(bar, s.Field, step, s.VaPercent);
            DrawProfile(dc, pd, s.Field, s.PocOn, s.VaOn, s.Labels, VaPeriods.Label(period), colorKey,
                        left ? 0 : pw, left ? 1 : -1, pw * s.WidthPercent / 100.0, pw, ph, lo, hi, k - 1, s.Color, s.Opacity);
        }
    }

    /// <summary>Histogram profilu od krawędzi <paramref name="baseX"/> w kierunku <paramref name="dir"/> (1 = w prawo, -1 = w lewo), najdłuższy słupek = <paramref name="maxW"/>.</summary>
    private void DrawProfile(DrawingContext dc, ProfileData pd, VaField field, bool pocOn, bool vaOn, bool labels, string caption, string colorKey,
                             double baseX, int dir, double maxW, double pw, double ph, double lo, double hi, int order, string? hex = null, int opacity = ProfileColor.DefaultOpacity)
    {
        if (pd.Count == 0 || pd.MaxAbs <= 0) return;
        var tick = _inst!.TickSize;
        var geo = new StreamGeometry?[6]; var ctx = new StreamGeometryContext?[6];
        void Rect(int kind, double x0, double x1, double y0, double y1)
        {
            if (ctx[kind] is null) { geo[kind] = new StreamGeometry(); ctx[kind] = geo[kind]!.Open(); }
            var c = ctx[kind]!; var a = Math.Min(x0, x1); var b = Math.Max(x0, x1);
            c.BeginFigure(new Point(a, y0), true, true); c.LineTo(new Point(b, y0), false, false); c.LineTo(new Point(b, y1), false, false); c.LineTo(new Point(a, y1), false, false);
        }
        double RowTop(int i) => Y((pd.Idx[i] + pd.Step) * tick - tick / 2, lo, hi, ph);
        double RowBot(int i) => Y(pd.Idx[i] * tick - tick / 2, lo, hi, ph);
        // tylko rysunek: cienkie poziomy łączone w słupki ≥ ProfileRowPx (żeby zmieściła się 1 px przerwa);
        // POC, VAH, VAL i etykiety liczone dalej z pełnych poziomów
        var g = Math.Max(1, (int)Math.Ceiling(ProfileRowPx / Math.Max(1e-6, pd.Step * tick / (hi - lo) * ph)));
        var span = (long)pd.Step * g;
        var groups = new List<(int A, int B, double V, double Buy, double Sell)>();
        for (var i = 0; i < pd.Count;)
        {
            var key = Math.Floor((double)pd.Idx[i] / span); double v = 0, b = 0, s = 0; var j = i;
            while (j < pd.Count && Math.Floor((double)pd.Idx[j] / span) == key) { v += pd.Value[j]; if (field == VaField.BuySell) { b += pd.Buy[j]; s += pd.Sell[j]; } j++; }
            groups.Add((i, j - 1, v, b, s)); i = j;
        }
        var gMax = groups.Max(x => Math.Abs(x.V));
        if (gMax <= 0) gMax = 1;
        var scale = maxW / gMax;
        foreach (var (a, bIdx, v, buy, sell) in groups)
        {
            var yt = Math.Round(RowTop(bIdx)); var yb = Math.Round(RowBot(a));
            if (yb < 0 || yt > ph) continue;
            var h = Math.Max(1, yb - yt); var y1 = yt + (h >= 3 ? h - 1 : h);   // 1 px przerwy między słupkami
            var mid = (a + bIdx) / 2;
            var inVa = !vaOn || (mid >= pd.Val && mid <= pd.Vah);
            if (field == VaField.BuySell)
            {
                var total = buy + sell; if (total <= 0) { Rect(inVa ? 0 : 1, baseX, baseX + dir * Math.Max(1, v * scale), yt, y1); continue; }
                var len = Math.Max(1, v * scale); var sl = len * sell / total;
                if (sl > 0) Rect(inVa ? 4 : 5, baseX, baseX + dir * sl, yt, y1);
                Rect(inVa ? 2 : 3, baseX + dir * sl, baseX + dir * len, yt, y1);
            }
            else
            {
                if (v == 0) continue;
                var len = Math.Max(1, Math.Abs(v) * scale);
                var kind = field == VaField.Delta ? (v > 0 ? (inVa ? 2 : 3) : (inVa ? 4 : 5)) : (inVa ? 0 : 1);
                Rect(kind, baseX, baseX + dir * len, yt, y1);
            }
        }
        for (var kd = 0; kd < 6; kd++)
        {
            if (ctx[kd] is null) continue;
            ctx[kd]!.Close(); geo[kd]!.Freeze();
            // półprzezroczyste: Value Area jaśniejsza od reszty profilu, świece zawsze widać przez słupki
            // krycie ustawiane w kolorze profilu: Value Area pełne, reszta słabsza (OutsideVaRatio)
            var key = kd < 2 ? colorKey : kd < 4 ? "FpAskBrush" : "FpBidBrush";
            var a = opacity / 100.0 * (kd % 2 == 0 ? 1 : ProfileColor.OutsideVaRatio);
            dc.DrawGeometry(ProfBrush(key, kd < 2 ? hex : null, a), null, geo[kd]);
        }

        // POC = cienka żółta linia przez profil, VAH/VAL = przerywane linie; małe etykiety przy końcu linii
        var x1 = baseX + dir * maxW;
        void Label(string text, double y, Brush b)
        {
            var t = Txt(text, 9.5, b);
            var lx = dir > 0 ? x1 + 4 : x1 - 4 - t.Width;
            _vaLabels.Add((t, new Point(Math.Max(3, lx), y - t.Height / 2)));   // etykiety rysowane nad świecami (DrawVaFront)
        }
        if (pocOn && pd.Poc >= 0)
        {
            var yt = Math.Round(RowTop(pd.Poc)); var yb = Math.Round(RowBot(pd.Poc)); var ym = Math.Floor((yt + yb) / 2) + 0.5;
            var pen = new Pen(VaBrush("PocBrush", 0.9), 1); pen.Freeze();
            dc.DrawLine(pen, new Point(Math.Min(baseX, x1), ym), new Point(Math.Max(baseX, x1), ym));
            if (labels) Label("POC " + PriceText((pd.Idx[pd.Poc] + (pd.Step - 1) / 2.0) * tick), ym, VaBrush("PocBrush", 0.9));
        }
        if (vaOn && pd.Val >= 0)
        {
            var vah = Math.Round(RowTop(pd.Vah)); var val = Math.Round(RowBot(pd.Val));
            var pen = new Pen(ProfBrush(colorKey, hex, 0.5), 1) { DashStyle = new DashStyle([2, 3], 0) }; pen.Freeze();
            dc.DrawLine(pen, new Point(Math.Min(baseX, x1), vah + 0.5), new Point(Math.Max(baseX, x1), vah + 0.5));
            dc.DrawLine(pen, new Point(Math.Min(baseX, x1), val - 0.5), new Point(Math.Max(baseX, x1), val - 0.5));
            if (labels)
            {
                var lb = ProfBrush(colorKey == "VaBrush" ? "VaBrush" : "TextSoftBrush", hex, 0.75);
                Label("VAH " + PriceText((pd.Idx[pd.Vah] + pd.Step - 1) * tick), vah + 0.5, lb);
                Label("VAL " + PriceText(pd.Idx[pd.Val] * tick), val - 0.5, lb);
            }
        }
        if (labels && order >= 0)
        {
            var t = Txt(caption, 9.5, _muted);
            dc.DrawText(t, new Point(dir > 0 ? baseX + 6 : baseX - 6 - t.Width, 52 + order * 14));   // pod legendą (ma podkład)
        }
    }

    private string PriceText(double p) => p.ToString("N2", System.Globalization.CultureInfo.InvariantCulture).Replace(',', ' ');

    private void DrawVwap(DrawingContext dc, int k, double pw, double ph, double lo, double hi, int first, int last)
    {
        var s = _va!.Vwaps[k]; var key = VwapBrushKeys[k];
        var ext = s.ForwardExtensions && !s.Rolling ? s.ForwardCount : 0;
        var start = Math.Max(VaVwap.StartIndex(_c, _n, first, s, ext), HistIndex(s.History));   // History: linia liczy się od granicy
        if (start > last) return;
        var r = VaVwap.Compute(_c, start, last, s);
        _vwapFrame.Add(("VWAP" + (k + 1), key, s, r));
        DrawVwapSeries(dc, s, key, r, start, first, last, ext, "VWAP" + (k + 1), pw, ph, lo, hi);
    }

    /// <summary>Linia VWAP, pasma odchylenia, MPD, przedłużenia w prawo i etykieta; wartości w <paramref name="r"/> od świecy <paramref name="start"/>, rysowane dla [max(first, start), last].</summary>
    private void DrawVwapSeries(DrawingContext dc, VwapSettings s, string key, VwapResult r, int start, int first, int last, int ext, string label, double pw, double ph, double lo, double hi)
    {
        var brush = VaBrush(key, 1);
        // linia główna cienka i wygładzona, pasma odchylenia tylko jako delikatne kreski — nie konkurują ze świecami
        var solid = new Pen(VaBrush(key, 0.9), 1.25) { LineJoin = PenLineJoin.Round }; solid.Freeze();
        var band = new Pen(VaBrush(key, 0.38), 1) { DashStyle = new DashStyle([3, 3], 0) }; band.Freeze();
        var mpd = new Pen(VaBrush(key, 0.3), 1) { DashStyle = new DashStyle([1, 3], 0) }; mpd.Freeze();
        var ray = new Pen(VaBrush(key, 0.45), 1) { DashStyle = new DashStyle([5, 4], 0) }; ray.Freeze();
        var smooth = new DrawingGroup(); RenderOptions.SetEdgeMode(smooth, EdgeMode.Unspecified);
        var sdc = smooth.Open();

        var lines = new List<(Func<int, double> V, Pen Pen)> { (i => r.Vwap[i - r.From], solid) };
        if (s.ShowStd)
            for (var b = 0; b < 5; b++)
            {
                if (!s.BandOn[b]) continue;
                var m = VwapSettings.BandMultipliers[b];
                lines.Add((i => r.Vwap[i - r.From] + m * r.Dev[i - r.From], band)); lines.Add((i => r.Vwap[i - r.From] - m * r.Dev[i - r.From], band));
            }
        if (s.ShowMpd) { lines.Add((i => r.MpdHi[i - r.From], mpd)); lines.Add((i => r.MpdLo[i - r.From], mpd)); }

        var from = Math.Max(first, start);
        foreach (var (v, pen) in lines)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                var open = false; long seg = long.MinValue;
                for (var i = from; i <= last; i++)
                {
                    var val = v(i);
                    if (double.IsNaN(val)) { open = false; continue; }
                    var pt = new Point(XCenter(i), Y(val, lo, hi, ph));
                    if (!open || r.Segment[i - r.From] != seg) { ctx.BeginFigure(pt, false, false); open = true; seg = r.Segment[i - r.From]; }
                    else ctx.LineTo(pt, true, false);
                }
            }
            g.Freeze();
            sdc.DrawGeometry(null, pen, g);
        }
        sdc.Close();
        dc.DrawDrawing(smooth);

        if (ext > 0)
        {
            // promienie w prawo od ostatniej wartości każdego z ostatnich (ext + 1) okresów
            var ends = new List<int>();
            for (var i = start; i <= last; i++)
                if (i == last || r.Segment[i - r.From] != r.Segment[i + 1 - r.From]) ends.Add(i);
            foreach (var i in ends.TakeLast(ext + 1))
                foreach (var (v, _) in lines)
                {
                    var val = v(i); if (double.IsNaN(val)) continue;
                    var y = Math.Floor(Y(val, lo, hi, ph)) + 0.5;
                    if (i + 1 <= last || i == last) dc.DrawLine(ray, new Point(XCenter(i), y), new Point(pw, y));
                }
        }
        if (s.ShowLabel && !double.IsNaN(r.At(last)))
        {
            var t = Txt(label, 9.5, brush);
            dc.DrawText(t, new Point(Math.Max(4, XCenter(last) - t.Width - 6), Y(r.At(last), lo, hi, ph) - t.Height - 3));
        }
    }

    /// <summary>Znaczniki ceny VWAP na osi (po prawej): wartość z ostatniej widocznej świecy.</summary>
    private void DrawVwapMarkers(DrawingContext dc, double pw, double ph, double lo, double hi, int last)
    {
        foreach (var (_, key, s, r) in _vwapFrame)
        {
            if (!s.ShowPriceMarker) continue;
            var v = r.At(last);
            if (double.IsNaN(v)) continue;
            var y = Math.Floor(Y(v, lo, hi, ph)) + 0.5;
            if (y < 8 || y > ph - 8) continue;
            var t = Txt(PriceText(v), 11, _onAccent, bold: true);
            dc.DrawRectangle(VaBrush(key, 0.95), null, new Rect(pw + 1, y - 9, AxisW - 1, 18));
            dc.DrawText(t, new Point(pw + 8, y - t.Height / 2));
        }
    }
}
