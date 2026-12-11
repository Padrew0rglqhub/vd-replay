using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Tpo;

namespace VdReplay.App.Views;

/// <summary>
/// Panel TPO Chart (§7.1): profile TPO ze świec interwału Build from, po kolei od lewej, każdy we własnym prostokącie (oś X nieliniowa, odstęp 5 px).
/// Rysunek profilu (litery/komórki, słupek OHLC, markery, IB, VA) siedzi w pamięci podręcznej per profil (klucz: wersja profilu, skala, styl) — przesuw to tylko przesunięcie,
/// w replayu przerysowywany jest wyłącznie profil bieżący. Kursor, ramki, przyciski i podświetlenia są na osobnej warstwie (<see cref="_ov"/>).
/// </summary>
public sealed partial class TpoChartView : FrameworkElement
{
    internal const double AxisW = 76, TimeH = 22, StatRowH = 18, RightPad = 40, Gap = TpoSettings.MarginBetweenProfiles;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly ChartViewModel _vm;
    private readonly TpoBuilder _b = new();
    private Candle[] _c = [];
    private int _n;
    private bool _correct = true, _fitPending = true;
    internal TpoSettings S => _vm.Tpo!;
    internal TpoBuilder Builder => _b;

    // widok
    private double _lo, _hi;
    private bool _autoY = true;
    private double _scroll;          // przesunięcie w px względem położenia „ostatni profil przy prawej krawędzi”
    private int _styleVer;

    // geometria ostatniej klatki
    internal readonly record struct Slot(int Index, TpoProfile P, double X0, double X1, double LettersX, double LettersW);
    private readonly List<Slot> _slots = [];
    private double _pw, _ph, _k, _cellH, _statsY, _headW;
    private bool _frOk;

    private readonly Brush _bg, _grid, _text, _soft, _muted, _panel, _line, _accent, _danger, _poc, _va, _hoverBack;
    private readonly Pen _gridPen, _linePen, _crossPen, _framePen, _selPen, _vaPen, _pocPen;
    private readonly Typeface _face, _faceBold;
    private readonly (byte, byte, byte)[] _heatStops;
    private readonly DrawingVisual _ov = new();

    public TpoChartView(ChartViewModel vm)
    {
        _vm = vm;
        _bg = Res("InsetBrush"); _grid = Res("LineBrush"); _text = Res("TextBrush"); _soft = Res("TextSoftBrush"); _muted = Res("MutedBrush");
        _panel = Res("PanelBrush"); _line = Res("LineStrongBrush"); _accent = Res("AccentBrush"); _danger = Dim(Res("DangerBrush"), 0.22);
        _poc = Res("PocBrush"); _va = Res("VaBrush"); _hoverBack = Dim(_text, 0.28);
        _gridPen = MkPen(_grid, 1); _linePen = MkPen(_line, 1);
        _crossPen = MkPen(Dim(_muted, 0.8), 1, [4, 4]);
        _framePen = MkPen(_muted, 1, [4, 3]); _selPen = MkPen(_accent, 1, [4, 3]);
        _vaPen = MkPen(_va, 2); _pocPen = MkPen(_poc, 1);
        var ff = (FontFamily)(Application.Current?.TryFindResource("UiFont") ?? new FontFamily("Segoe UI"));
        _face = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _faceBold = new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        _heatStops = [.. Enumerable.Range(1, 6).Select(i => { var c = (Color)Application.Current!.FindResource("TpoHeat" + i); return (c.R, c.G, c.B); })];
        AddVisualChild(_ov);
        ZoneWatch.On(this, () => Rebuild(true));
        ClipToBounds = true;
        Focusable = true;
        Cursor = System.Windows.Input.Cursors.Cross;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _ov;

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private static Brush Dim(Brush b, double o) { var c = b.Clone(); c.Opacity = o; c.Freeze(); return c; }
    private static Pen MkPen(Brush b, double w, double[]? dash = null) { var p = new Pen(b, w); if (dash is not null) p.DashStyle = new DashStyle(dash, 0); p.Freeze(); return p; }

    // ───────────────────────── dane ─────────────────────────
    /// <summary>Świece panelu (w replayu bufor silnika do T). <paramref name="reset"/> = nowe dane (symbol, interwał, sesja): przeliczenie z korektą kroku i dopasowanie widoku.</summary>
    public void SetData(Candle[] candles, int count, bool reset)
    {
        _c = candles; _n = Math.Min(count, candles.Length);
        if (reset) { _correct = true; _fitPending = true; _autoY = true; _scroll = 0; }
        Rebuild();
    }

    /// <summary>Zmiana ustawień: przeliczenie profili (z korektą kroku) albo samo przerysowanie.</summary>
    public void SettingsChanged(bool recalc)
    {
        _styleVer++;
        _profCache.Clear();
        if (recalc) { _correct = true; _b.Invalidate(); }
        Rebuild(force: true);
    }

    /// <summary>Układ profili zmieniony (Merge / Divide / stan / POC ray): przeliczenie bez korekty kroku.</summary>
    internal void LayoutChanged()
    {
        _b.Invalidate();
        Rebuild(force: true);
        _vm.TpoLayoutChanged();
    }

    private void Rebuild(bool force = false)
    {
        if (_vm.Tpo is null) return;
        var changed = _b.Update(_c, _n, S, _vm.Mode, _vm.Instrument, _vm.TpoLayout, _correct);
        _correct = false;
        if (changed || force) { InvalidateVisual(); }
    }

    // ───────────────────────── geometria ─────────────────────────
    private int CellW => S.CellWidth > 0 ? S.CellWidth : 8;
    private double Inc => _b.Profiles.Count > 0 ? _b.Profiles[^1].Inc : _vm.Instrument.TickSize;
    private double MarkerSize => Math.Clamp(Math.Min(CellW, _cellH > 0 ? _cellH : CellW), 6, 14);
    private double StatsH => S.ShowStats && S.StatColumns.Count > 0 ? S.StatColumns.Count * StatRowH + 1 : 0;

    internal double PriceAt(double y) => _hi - y / _k;
    internal double YOf(double price) => (_hi - price) * _k;

    /// <summary>Strefy techniczne profilu (§7.1.10): lewa = słupek OHLC, słupek IB, liczba liter, marker Open „outside”, kreska VA; prawa = marker Close „outside”.</summary>
    private (double Left, double Right) Tech(TpoProfile p)
    {
        var s = S; var x = CellW; var m = MarkerSize;
        double left = 0;
        if (s.ShowBar) left += (x > 12 ? 10 : x > 3 ? 5 : 4) + 3;
        if (s.ShowIb && s.IbStyle == TpoIbStyle.Bar) left += 7;
        if (s.ShowRowCount) left += Txt(p.BaseWidth.ToString(Inv), 10, _muted).Width + 4;
        if (s.ShowOpen && s.OpenMarker == TpoMarker.ArrowOutside) left += m / 2 + 2;
        if (s.ShowValueArea) left += 3;
        double right = 0;
        if (s.ShowClose && s.CloseMarker == TpoMarker.ArrowOutside && (p.State == TpoState.Split || p.RowCount(p.CloseLvl) >= p.BaseWidth)) right = m / 2 + 5;
        right += VolumeZone(p);
        return (left, right);
    }

    private double ProfWidth(TpoProfile p)
    {
        if (p.Overloaded) return 60;
        var (l, r) = Tech(p);
        return l + p.WidthCells * CellW + r;
    }

    /// <summary>Prostokąty profili: ostatni kończy się <see cref="RightPad"/> px przed osią ceny (+ przesuw), wcześniejsze w lewo z odstępem 5 px.</summary>
    private void LayoutSlots()
    {
        _slots.Clear();
        var ps = _b.Profiles;
        var x1 = _pw - RightPad + _scroll;
        var tmp = new Slot[ps.Count];
        for (var i = ps.Count - 1; i >= 0; i--)
        {
            var p = ps[i];
            var w = ProfWidth(p);
            var x0 = x1 - w;
            var (l, _) = p.Overloaded ? (0, 0) : Tech(p);
            tmp[i] = new Slot(i, p, x0, x1, x0 + l, p.WidthCells * CellW);
            x1 = x0 - Gap;
        }
        _slots.AddRange(tmp);
    }

    private double ContentWidth() => _b.Profiles.Sum(ProfWidth) + Gap * Math.Max(0, _b.Profiles.Count - 1);

    /// <summary>Pierwsze dopasowanie (§7.1.10 Auto-fit): zakres cen wszystkich profili; skala X = największy poziom zoomu, przy którym zakres mieści się w wysokości.</summary>
    private void Fit()
    {
        _fitPending = false;
        if (_b.Profiles.Count == 0) return;
        if (S.CellWidth == 0)
        {
            var lo = _b.Profiles.Min(p => p.MinLvl); var hi = _b.Profiles.Max(p => p.MaxLvl);
            var rows = Math.Max(1, hi - lo + 1);
            var z = TpoSettings.ZoomLevels.Where(v => v * rows < _ph).DefaultIfEmpty(TpoSettings.ZoomLevels[0]).Max();
            S.CellWidth = Math.Clamp(z, 4, 24);
        }
        _scroll = 0; _autoY = true;
    }

    /// <summary>Automatyczna skala ceny: zakres widocznych profili z marginesem (miejsce na przyciski nad zaznaczonym profilem).</summary>
    private void AutoY()
    {
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (var s in _slots)
        {
            if (s.X1 < 0 || s.X0 > _pw || s.P.Overloaded) continue;
            lo = Math.Min(lo, s.P.Price(s.P.MinLvl) - s.P.Inc); hi = Math.Max(hi, s.P.Price(s.P.MaxLvl) + s.P.Inc);
        }
        if (lo > hi) { var p = _b.Profiles[^1]; lo = p.Low; hi = p.High; }
        if (hi - lo < Inc * 4) { var m = (hi + lo) / 2; lo = m - Inc * 2; hi = m + Inc * 2; }
        var span = hi - lo;
        _lo = lo - span * 0.03; _hi = hi + span * 0.07;
    }

    // ───────────────────────── rysunek ─────────────────────────
    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRectangle(_bg, null, new Rect(0, 0, w, h));
        _frOk = false;
        if (_vm.Tpo is null || _b.Profiles.Count == 0 || w < 40 || h < 40) { UpdateOverlay(); return; }
        var s = S;
        _pw = Math.Max(10, w - AxisW);
        _ph = Math.Max(10, h - TimeH - StatsH);
        if (_fitPending) Fit();
        LayoutSlots();
        if (_autoY || !(_hi > _lo)) AutoY();
        if (s.FixedRatio)
        {
            // Fixed Width/Height ratio: komórki kwadratowe (wysokość wiersza = szerokość komórki), skala ceny tylko przesuwa
            var mid = (_lo + _hi) / 2; var half = _ph / 2 / (CellW / Inc);
            _lo = mid - half; _hi = mid + half;
        }
        _k = _ph / (_hi - _lo);
        _cellH = Inc * _k;
        LayoutSlots();   // strefy techniczne zależą od wysokości komórki
        _frOk = true;

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, _pw, _ph)));
        var ticks = ChartMath.PriceTicks(_lo, _hi, Math.Max(2, (int)(_ph / 60))).ToList();
        foreach (var t in ticks) { var y = Math.Floor(YOf(t)) + 0.5; dc.DrawLine(_gridPen, new Point(0, y), new Point(_pw, y)); }
        var alive = new HashSet<int>();
        var prange = ProfileRange();
        foreach (var sl in _slots)
        {
            if (sl.X1 < -2 || sl.X0 > _pw + 2) continue;
            alive.Add(sl.P.Version);
            var d = ProfileDrawing(sl, prange);
            var dy = YOf(sl.P.Price(sl.P.MaxLvl) + sl.P.Inc / 2);
            dc.PushTransform(new TranslateTransform(Math.Round(sl.X0), dy));
            dc.DrawDrawing(d);
            dc.Pop();
            if (sl.P.PocRay && s.Poc != TpoPoc.None && !sl.P.Overloaded)
            {
                var y = Math.Floor(YOf(sl.P.Poc)) + 0.5;
                dc.DrawLine(_pocPen, new Point(sl.X1, y), new Point(_pw, y));
            }
        }
        DrawLines(dc);
        dc.Pop();
        foreach (var key in _profCache.Keys.Where(k => !alive.Contains(k)).ToList()) _profCache.Remove(key);

        // oś ceny
        dc.DrawRectangle(_panel, null, new Rect(_pw, 0, AxisW, _ph + TimeH + StatsH));
        dc.DrawLine(_linePen, new Point(_pw + 0.5, 0), new Point(_pw + 0.5, h));
        var lastY = _n > 0 ? YOf(_c[_n - 1].Close) : double.NaN;
        foreach (var t in ticks)
        {
            var y = YOf(t);
            if (y < 6 || y > _ph - 6 || Math.Abs(y - lastY) < 16) continue;
            var ft = Txt(Fmt(t), 11, _muted);
            dc.DrawText(ft, new Point(_pw + 8, y - ft.Height / 2));
        }
        if (_n > 0)
        {
            var last = _c[_n - 1].Close; var y = YOf(last);
            if (y >= 0 && y <= _ph)
            {
                var ft = Txt(Fmt(last), 11, Res("OnAccentBrush"), bold: true);
                var r = new Rect(_pw + 2, Math.Round(y - 9), AxisW - 4, 18);
                dc.DrawRoundedRectangle(_accent, null, r, 3, 3);
                dc.DrawText(ft, new Point(_pw + 8, r.Top + (18 - ft.Height) / 2));
            }
        }
        // wiersz dat pod profilami
        var ty = _ph;
        dc.DrawRectangle(_panel, null, new Rect(0, ty, _pw, TimeH));
        dc.DrawLine(_linePen, new Point(0, ty + 0.5), new Point(_pw, ty + 0.5));
        dc.PushClip(new RectangleGeometry(new Rect(0, ty, _pw, TimeH)));
        var clock = new TpoClock(s, _vm.Mode, _vm.Instrument);
        foreach (var sl in _slots)
        {
            if (sl.X1 < 0 || sl.X0 > _pw || sl.P.BarTimes.Length == 0) continue;
            var ft = Txt(ProfileLabel(sl.P, clock), 11, _soft);
            if (ft.Width > sl.X1 - sl.X0 + Gap) ft = Txt(ShortLabel(sl.P, clock), 11, _soft);
            dc.DrawText(ft, new Point(Math.Round(sl.X0 + 2), ty + (TimeH - ft.Height) / 2));
            dc.DrawLine(_linePen, new Point(Math.Round(sl.X0) + 0.5, ty + 1), new Point(Math.Round(sl.X0) + 0.5, ty + 5));
        }
        dc.Pop();
        if (StatsH > 0) DrawStats(dc, w);
        UpdateOverlay();
    }

    /// <summary>Cena z liczbą miejsc po przecinku ticka (NQ/ES 0,25 → 2, MGC 0,1 → 1).</summary>
    internal string Fmt(double p)
    {
        var t = _vm.Instrument.TickSize; var d = 0;
        while (d < 4 && Math.Abs(t * Math.Pow(10, d) - Math.Round(t * Math.Pow(10, d))) > 1e-9) d++;
        return p.ToString("N" + d, Inv).Replace(',', ' ');
    }

    private string ProfileLabel(TpoProfile p, TpoClock clock)
    {
        var s = S;
        var pl = MarketTime.ToDisplay(p.BarTimes[0]);
        if (VdReplay.Core.Replay.BlindDates.On)   // blind mode: dzień tygodnia (+ godzina dla profili minutowych/godzinowych)
            return VdReplay.Core.Replay.BlindDates.Blind(s.ProfilePeriod is TpoPeriod.Minute or TpoPeriod.Hour ? pl : clock.TradingDate(p.BarTimes[0]),
                s.ProfilePeriod is TpoPeriod.Minute or TpoPeriod.Hour ? "HH:mm" : "ddd") + (s.SplitSessions && _vm.Mode == SessionMode.Eth ? (IsRthProfile(p) ? " RTH" : " ON") : "");
        if (s.SplitSessions && _vm.Mode == SessionMode.Eth)
            return clock.TradingDate(p.BarTimes[0]).ToString("ddd dd.MM", Inv) + (IsRthProfile(p) ? " RTH" : " ON");
        return s.ProfilePeriod switch
        {
            TpoPeriod.Minute or TpoPeriod.Hour => pl.ToString("ddd dd.MM HH:mm", Inv),
            TpoPeriod.Week => "Week " + clock.TradingDate(p.BarTimes[0]).ToString("dd.MM", Inv),
            TpoPeriod.Month => clock.TradingDate(p.BarTimes[0]).ToString("MMM yyyy", Inv),
            _ => clock.TradingDate(p.BarTimes[0]).ToString("ddd dd.MM", Inv),
        };
    }

    private string ShortLabel(TpoProfile p, TpoClock clock) =>
        S.ProfilePeriod is TpoPeriod.Minute or TpoPeriod.Hour ? MarketTime.ToDisplay(p.BarTimes[0]).ToString("HH:mm", Inv) : clock.TradingDate(p.BarTimes[0]).ToString("dd", Inv);

    private bool IsRthProfile(TpoProfile p)
    {
        var ny = MarketTime.ToNewYork(p.BarTimes[0]).TimeOfDay;
        return ny >= _vm.Instrument.RthOpen && ny < _vm.Instrument.RthClose;
    }

    /// <summary>Pomiar: ms na klatkę nagrania rysunku panelu — „zimno” (bez pamięci profili, np. zmiana skali) i „ciepło” (przesuw, kolejna klatka bez zmian).</summary>
    internal (double Cold, double Warm, int Profiles) BenchRender(int frames)
    {
        var dv = new DrawingVisual();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var f = 0; f < frames; f++) { _profCache.Clear(); using var dc = dv.RenderOpen(); OnRender(dc); }
        var cold = sw.Elapsed.TotalMilliseconds / frames;
        sw.Restart();
        for (var f = 0; f < frames; f++) { _scroll += 1; using var dc = dv.RenderOpen(); OnRender(dc); }
        _scroll -= frames;
        return (cold, sw.Elapsed.TotalMilliseconds / frames, _b.Profiles.Count);
    }

    // ───────────────────────── rysunek profilu (pamięć podręczna) ─────────────────────────
    private readonly Dictionary<int, (string Key, DrawingGroup D)> _profCache = [];
    /// <summary>Pomiar/testy: ile razy nagrano rysunek profilu.</summary>
    internal static int ProfileRecords;

    private DrawingGroup ProfileDrawing(Slot sl, (double Min, double Max) prange)
    {
        var p = sl.P;
        var flow = FlowOf(p);
        var key = $"{CellW}/{Math.Round(_cellH, 3).ToString(Inv)}/{_styleVer}/{p.State}/{p.PocRay}/{sl.LettersX - sl.X0:0.##}/{flow?.Stamp}/{flow?.Loaded}/{prange.Min}/{prange.Max}";
        if (_profCache.TryGetValue(p.Version, out var e) && e.Key == key) return e.D;
        var g = new DrawingGroup();
        using (var dc = g.Open()) RecordProfile(dc, sl, flow, prange);
        g.Freeze();
        ProfileRecords++;
        _profCache[p.Version] = (key, g);
        return g;
    }

    /// <summary>Wiersz w układzie lokalnym profilu: góra wiersza poziomu <paramref name="lvl"/> (0 = najwyższy poziom).</summary>
    private double RowTop(TpoProfile p, int lvl) => (p.MaxLvl - lvl) * _cellH;

    private void RecordProfile(DrawingContext dc, Slot sl, TpoFlow? flow, (double Min, double Max) prange)
    {
        var p = sl.P; var s = S;
        var w = sl.X1 - sl.X0;
        if (p.Overloaded)
        {
            var hgt = Math.Max(40, (p.MaxLvl - p.MinLvl + 1) * _cellH);
            dc.DrawRectangle(_danger, null, new Rect(0, 0, w, Math.Min(hgt, 4000)));
            var ft = Txt("Incorrect parameters", 11, _text);
            dc.DrawText(ft, new Point(2, 4));
            return;
        }
        var x = CellW; var ch = _cellH; var lx = sl.LettersX - sl.X0;
        double cur = 0;
        // słupek OHLC profilu
        if (s.ShowBar)
        {
            var bw = x > 12 ? 10 : x > 3 ? 5 : 4;
            var br = p.Direction == TpoDir.Up ? RoleBrush(TpoPaintRole.Up) : p.Direction == TpoDir.Down ? RoleBrush(TpoPaintRole.Down) : _muted;
            var cx = cur + bw / 2.0;
            dc.DrawRectangle(br, null, new Rect(Math.Floor(cx) - 0.5, RowTop(p, p.MaxLvl) + ch * 0.15, 2, (p.MaxLvl - p.MinLvl + 0.7) * ch));
            var oy = RowTop(p, p.OpenLvl) + ch / 2; var cy = RowTop(p, p.CloseLvl) + ch / 2;
            dc.DrawRectangle(br, null, new Rect(cur, Math.Round(oy) - 1, Math.Floor(cx), 2));
            dc.DrawRectangle(br, null, new Rect(Math.Floor(cx), Math.Round(cy) - 1, bw - Math.Floor(cx) + cur, 2));
            cur += bw + 3;
        }
        // słupek IB (styl Bar)
        if (s.ShowIb && s.IbStyle == TpoIbStyle.Bar)
        {
            if (p.HasIb)
            {
                var ib = RoleBrush(TpoPaintRole.Ib);
                dc.DrawRectangle(ib, null, new Rect(cur, RowTop(p, p.IbHighLvl) + 1, 4, (p.IbHighLvl - p.IbLowLvl + 1) * ch - 2));
                if (s.IbOpenMarker) dc.DrawRectangle(_text, null, new Rect(cur - 1, Math.Round(RowTop(p, p.OpenLvl) + ch / 2) - 1, 6, 2));
            }
            cur += 7;
        }
        // liczba liter w wierszu
        if (s.ShowRowCount && ch >= 8)
        {
            for (var lv = p.MinLvl; lv <= p.MaxLvl; lv++)
            {
                var n = p.RowCount(lv); if (n == 0) continue;
                var ft = Txt(n.ToString(Inv), Math.Min(10, ch - 1), _muted);
                dc.DrawText(ft, new Point(cur, RowTop(p, lv) + (ch - ft.Height) / 2));
            }
        }
        // kreska Value Area przy literach
        if (s.ShowValueArea && p.HasVa)
            dc.DrawRectangle(_va, null, new Rect(lx - 3, RowTop(p, p.VahLvl) + 1, 2, (p.VahLvl - p.ValLvl + 1) * ch - 2));

        // litery / komórki
        var fontSize = Math.Min(x, ch);
        var boxes = s.Display == TpoDisplay.Boxes || fontSize < 7;
        var showText = fontSize >= 7 && (s.Display == TpoDisplay.Letters || fontSize >= 9);
        var textSize = Math.Max(6, Math.Min(fontSize - (boxes ? 2 : 1), 22));
        var gap = x >= 4 && ch >= 4 ? 1.0 : 0.0;
        var flowMode = s.Coloring >= TpoColoring.DeltaProfile;
        var eachDash = s.EachBar != TpoEachBar.None && s.EachBarType == TpoEachBarType.Dash;
        for (var lv = p.MinLvl; lv <= p.MaxLvl; lv++)
        {
            var row = p.Rows[lv - p.MinLvl];
            if (row.Count == 0) continue;
            var top = RowTop(p, lv);
            for (var j = 0; j < row.Count; j++)
            {
                var l = row[j];
                var fv = flowMode ? flow?.Value(s.Coloring, lv, l.Bar, prange.Min, prange.Max) ?? new TpoFlowValue(false, 0, 0, 0) : default;
                var paint = TpoPainter.Resolve(s, p, lv, l, fv);
                var each = eachDash ? TpoPainter.EachRole(s.EachBar, l.Type) : null;
                foreach (var col in Columns(p, j, l.Bar))
                {
                    var cx0 = lx + col * x;
                    var (fill, txt) = CellBrushes(paint, boxes);
                    if (boxes) dc.DrawRectangle(fill, null, new Rect(cx0, top, Math.Max(1, x - gap), Math.Max(1, ch - gap)));
                    if (showText && txt is not null)
                    {
                        var ft = Txt(l.Char.ToString(), textSize, txt);
                        dc.DrawText(ft, new Point(cx0 + (x - gap - ft.Width) / 2, top + (ch - gap - ft.Height) / 2));
                    }
                    // marker na każdej świecy typu „Dash”: krótka kreska przy lewej krawędzi komórki
                    if (each is { } er) dc.DrawRectangle(RoleBrush(er), null, new Rect(cx0, top + Math.Max(0, (ch - gap) / 2 - 1), Math.Max(2, Math.Round(x * 0.25)), Math.Min(2, Math.Max(1, ch - gap))));
                }
            }
        }
        // markery open / close (strzałki)
        var m = MarkerSize;
        if (s.ShowOpen && s.OpenMarker != TpoMarker.LetterBack)
        {
            var oy = RowTop(p, p.OpenLvl) + ch / 2;
            var ox = s.OpenMarker == TpoMarker.ArrowOutside ? lx - 3 - m / 2 - 1 : lx;
            Arrow(dc, ox, oy, m, right: true, Hex(s.OpenColor, "TextBrush"));
        }
        if (s.ShowClose && s.CloseMarker != TpoMarker.LetterBack)
        {
            var cy = RowTop(p, p.CloseLvl) + ch / 2;
            var endCol = p.State == TpoState.Split ? p.Bars : p.State == TpoState.SplitAndStandard ? p.Bars + 1 + p.RowCount(p.CloseLvl) : p.RowCount(p.CloseLvl);
            if (p.State == TpoState.StandardAndSplit) endCol = p.BaseWidth + 1 + p.Bars;
            var cx = lx + endCol * x;
            if (s.CloseMarker == TpoMarker.Arrow) cx -= m / 2 + 1;
            Arrow(dc, cx + 1, cy, m, right: false, Hex(s.CloseColor, "TextBrush"));
        }
        // profil wolumenu w prawej strefie profilu
        if (s.VolumeProfile) { var vz = VolumeZone(p); DrawVolumeProfile(dc, p, flow, w - vz, vz); }
    }

    /// <summary>Kolumny litery wg trybu (§7.1.10): Standard = pozycja w wierszu, Split = kolumna świecy, złożenia = obie części z kolumną przerwy.</summary>
    private static IEnumerable<int> Columns(TpoProfile p, int j, int bar) => p.State switch
    {
        TpoState.Split => [bar],
        TpoState.StandardAndSplit => [j, p.BaseWidth + 1 + bar],
        TpoState.SplitAndStandard => [bar, p.Bars + 1 + j],
        _ => [j],
    };

    /// <summary>Strzałka markera: trójkąt o boku <paramref name="m"/> z ciemną obwódką; <paramref name="right"/> = grot w prawo, wierzchołek w (x + m/2, y).</summary>
    private void Arrow(DrawingContext dc, double x, double y, double m, bool right, Brush fill)
    {
        var h = m / 2;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            if (right) { c.BeginFigure(new Point(x - h / 2, y - h), true, true); c.LineTo(new Point(x + h / 2 + 1, y), true, false); c.LineTo(new Point(x - h / 2, y + h), true, false); }
            else { c.BeginFigure(new Point(x + h / 2, y - h), true, true); c.LineTo(new Point(x - h / 2 - 1, y), true, false); c.LineTo(new Point(x + h / 2, y + h), true, false); }
        }
        g.Freeze();
        dc.DrawGeometry(fill, _markerPen ??= MkPen(_bg, 1), g);
    }
    private Pen? _markerPen;

    // ───────────────────────── kolory ─────────────────────────
    private readonly Dictionary<string, Brush> _brushes = [];
    private readonly Dictionary<(Brush, int), Brush> _dim = [];
    private readonly Brush?[] _heat = new Brush?[101];

    /// <summary>Kolor z ustawień (HEX) albo domyślny z palety.</summary>
    internal Brush Hex(string? hex, string defaultKey)
    {
        var key = hex is not null && ProfileColor.TryParse(hex, out _, out _, out _) ? hex : "@" + defaultKey;
        if (_brushes.TryGetValue(key, out var b)) return b;
        if (key[0] != '@' && ProfileColor.TryParse(key, out var r, out var g, out var bl)) b = new SolidColorBrush(Color.FromRgb(r, g, bl));
        else b = Res(defaultKey).Clone();
        b.Freeze();
        return _brushes[key] = b;
    }

    private Brush DimOf(Brush b, double o)
    {
        var k = (b, (int)Math.Round(o * 100));
        if (_dim.TryGetValue(k, out var d)) return d;
        return _dim[k] = Dim(b, o * ((b as SolidColorBrush)?.Opacity ?? 1));
    }

    private Brush HeatBrush(double f)
    {
        var i = (int)Math.Round(Math.Clamp(f, 0, 1) * 100);
        if (_heat[i] is { } b) return b;
        var (r, g, bl) = TpoPainter.Heat(i / 100.0, _heatStops);
        var nb = new SolidColorBrush(Color.FromRgb(r, g, bl)); nb.Freeze();
        return _heat[i] = nb;
    }

    internal Brush RoleBrush(TpoPaintRole role)
    {
        var s = S;
        return role switch
        {
            TpoPaintRole.Single => Hex(s.SingleColor, "VaBrush"),
            TpoPaintRole.Up or TpoPaintRole.DeltaUp => Hex(s.UpColor, "ImbBuyBrush"),
            TpoPaintRole.Down or TpoPaintRole.DeltaDown => Hex(s.DownColor, "ImbSellBrush"),
            TpoPaintRole.None or TpoPaintRole.DeltaNone => Hex(s.NoneColor, "TextSoftBrush"),
            TpoPaintRole.OutOfVa => Hex(s.OutOfVaBack, "ControlBrush"),
            TpoPaintRole.Ib => Hex(s.IbColor, "VaPick03Brush"),
            TpoPaintRole.Midpoint => Hex(s.MidpointColor, "VaPick09Brush"),
            TpoPaintRole.PocFinal => Hex(s.PocFinalColor, "PocBrush"),
            TpoPaintRole.PocMigrating => Hex(s.PocMigratingColor, "VaPick06Brush"),
            TpoPaintRole.OpenMarker => Hex(s.OpenColor, "TextBrush"),
            TpoPaintRole.CloseMarker => Hex(s.CloseColor, "TextBrush"),
            TpoPaintRole.EachOpen => Hex(s.EachOpenColor, "TextBrush"),
            TpoPaintRole.EachClose => Hex(s.EachCloseColor, "VaPick07Brush"),
            TpoPaintRole.EachHalf => Hex(s.EachHalfColor, "VaPick02Brush"),
            TpoPaintRole.Volume => Hex(null, "AccentBrush"),
            TpoPaintRole.NotLoaded => _muted,
            _ => Hex(s.SingleColor, "VaBrush"),
        };
    }

    /// <summary>Pędzle komórki i litery: Boxes = wypełnienie kolorem roli + litera kolorem tekstu komórek; Letters = sama litera kolorem roli. Shadow = przygaszenie poza VA.</summary>
    private (Brush Fill, Brush? Text) CellBrushes(TpoPaint paint, bool boxes)
    {
        var s = S;
        var c = paint.Role == TpoPaintRole.Heat ? HeatBrush(paint.Heat) : RoleBrush(paint.Role);
        if (paint.Strength < 0.999) c = DimOf(c, Math.Clamp(paint.Strength, 0.1, 1));
        Brush text;
        if (boxes) text = paint.Role == TpoPaintRole.OutOfVa ? Hex(s.OutOfVaText, "TextBrush") : Hex(s.BoxTextColor, "InsetBrush");
        else text = paint.Role == TpoPaintRole.OutOfVa ? Hex(s.OutOfVaText, "TextBrush") : c;
        if (paint.Shadow) { c = DimOf(c, 0.3); text = DimOf(text, boxes ? 0.6 : 0.35); }
        return (c, text);
    }

    private readonly Dictionary<(string, double, Brush, bool), FormattedText> _txt = [];

    internal FormattedText Txt(string s, double size, Brush brush, bool bold = false)
    {
        var k = (s, size, brush, bold);
        if (_txt.TryGetValue(k, out var t)) return t;
        if (_txt.Count > 6000) _txt.Clear();
        return _txt[k] = new FormattedText(s, Inv, FlowDirection.LeftToRight, bold ? _faceBold : _face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}
