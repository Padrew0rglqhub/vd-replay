using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Narzędzia rysowania (fala 1): tworzenie (klik-klik albo przeciągnięcie, PPM/Esc anuluje, Shift = 45°, magnes do OHLC), zaznaczanie (Ctrl = wiele),
/// przeciąganie punktu albo całości (strzałki w trakcie: świeca / tick), Delete, Lock location, Hide. Gotowe rysunki leżą w pamięci rysunku wykresu
/// (zmiana = <see cref="InvalidateBase"/>); gumowa nitka, przeciągany obiekt, tymczasowy Ruler i uchwyty pod kursorem — na warstwie nakładki.
/// Custom profile / Custom VWAP z paska VA mają własny model i obsługę (CandleChart.VaObjects.cs); oba systemy współistnieją: rysunki są sprawdzane pierwsze, zaznaczenie jednego czyści drugie.
/// Okna (e5d): rysunek należy do okna, w którym postawiono pierwszy punkt (główny wykres albo podokno Delta / Cumulative delta — <see cref="DrawingObject.Pane"/>).
/// Każde okno liczy współrzędne względem SWOJEGO pasa (<see cref="DrSpace"/>): klik w podoknie nie łapie obiektu z wykresu ceny i odwrotnie, punkty spoza okna są przycinane do jego krawędzi.
/// W podoknie: oś Y = wartość wskaźnika, magnes do O/H/L/C świecy wskaźnika, bez magnesu całe jednostki; Price targets i Custom profile/VWAP tylko na wykresie ceny.
/// </summary>
public sealed partial class CandleChart
{
    private List<DrawingObject>? _dr;
    private DrawingPrefs _dp = new();
    private Action? _drChanged, _drToolDone;
    private bool _drHiddenAll;
    private readonly DrawingCreator _creator = new();
    private readonly List<int> _sel = [];
    private DrawingObject? _ruler;          // Ruler jest tymczasowy: znika przy następnym kliknięciu albo Esc, nie trafia do zapisu
    private (int Id, int Handle) _drHover = (0, -1);
    private int _drOvVer;
    private object? _kDraw;
    private DrawingVisual _ovDraw = null!;

    // naciśnięcie / przeciąganie
    private DrawingObject? _drPress; private int _drPressHandle = -1; private Point _drPressAt;
    /// <summary>Comment: przeciąganie samej ramki tekstu (drugi punkt) z zachowaniem miejsca chwytu; <see cref="_drGrab"/> = środek ramki − punkt naciśnięcia.</summary>
    private const int CommentBox = 1;
    private Vector _drGrab;
    private bool _drDragging, _drSwallowUp;
    private readonly Dictionary<int, List<DrawPoint>> _drOrig = [];
    private Point _drLastMouse;
    private int _drExtraIdx, _drExtraTicks;
    private int _drOpenAfterUp;
    private static CandleChart? _dragChart;
    // okno tworzonego rysunku: ustalane przy pierwszym naciśnięciu; do tego czasu podgląd idzie za oknem pod kursorem
    private string? _crPane;
    private bool _crHasPane;
    /// <summary>Kursor nad podoknem z narzędziem, które działa tylko na wykresie ceny: dymek przy kursorze (nazwa narzędzia), klik nic nie stawia.</summary>
    private string? _drBlocked;

    /// <summary>Okno rysunku na ekranie: główny wykres (Pane = null, wartości = cena) albo podokno wskaźnika; pas w pionie i szerokość pola wykresu.</summary>
    private readonly record struct DrSpace(string? Pane, DrawingGeometry.PaneBand Band, double Pw)
    {
        public bool Main => Pane is null;
        public double Y(double v) => Band.Y(v);
        public double V(double y) => Band.Value(y);
        public double Top => Band.Y0;
        public double Bottom => Band.Y0 + Band.H;
        public Rect Clip => new(0, Band.Y0, Pw, Band.H);
    }

    /// <summary>Zmieniło się zaznaczenie albo położenie zaznaczonego rysunku na ekranie (pływający pasek obiektu).</summary>
    public event Action? DrawingSelectionChanged;
    /// <summary>Prośba o okienko zębatka rysunku (Text zaraz po postawieniu — otwierane przy puszczeniu myszy).</summary>
    public event Action<int>? DrawingSettingsRequested;

    /// <summary>Rysunki symbolu tego wykresu (lista wspólna dla wykresów tego symbolu), ustawienia narzędzi, „ukryj wszystkie”, zapis i koniec trybu rysowania.</summary>
    public void SetDrawings(List<DrawingObject>? list, DrawingPrefs prefs, bool hiddenAll, Action changed, Action toolDone)
    {
        if (!ReferenceEquals(list, _dr)) { _sel.Clear(); _ruler = null; _drHover = (0, -1); }
        _dr = list; _dp = prefs; _drHiddenAll = hiddenAll; _drChanged = changed; _drToolDone = toolDone;
        if (_drHiddenAll) _sel.Clear();
        _drOvVer++;
        InvalidateBase();
        DrawingSelectionChanged?.Invoke();
    }

    /// <summary>Rysunki zmienił inny wykres tego samego symbolu.</summary>
    public void RefreshDrawings() { _sel.RemoveAll(id => _dr?.All(d => d.Id != id) ?? true); _drOvVer++; InvalidateBase(); DrawingSelectionChanged?.Invoke(); }

    /// <summary>Narzędzie z lewego paska (null = kursor). Wybór narzędzia czyści zaznaczenie.</summary>
    public void SetDrawTool(string? id)
    {
        var def = DrawingTools.Find(id);
        if (def is { Implemented: true } && id != DrawingTools.CustomProfile)
        {
            if (_creator.Tool?.Id != id) { _creator.Start(def); _crHasPane = false; }
            if (_sel.Count > 0) { _sel.Clear(); InvalidateBase(); DrawingSelectionChanged?.Invoke(); }
            Cursor = Cursors.Cross;
        }
        else { _creator.Cancel(); _crHasPane = false; }
        _drBlocked = null;
        _drOvVer++; UpdateOverlay(false);
    }

    internal string? ActiveDrawTool => _creator.Tool?.Id;
    internal IReadOnlyList<int> SelectedDrawings => _sel;
    internal DrawingObject? PrimaryDrawing => _sel.Count > 0 ? _dr?.FirstOrDefault(d => d.Id == _sel[^1]) : null;
    internal DrawingObject? RulerObject => _ruler;
    private bool DrVisible => _dr is not null && !_drHiddenAll;
    private double Tick => _inst?.TickSize ?? 0.25;

    // ───────────────────────── współrzędne ─────────────────────────
    private TimeAxis Axis => new(_c, _n, SpanSec, Tk);
    private double XOfIdx(double idx) => PlotW - (_right - idx) * _barW;
    private double IdxOfX(double x) => _right - (PlotW - x) / _barW;
    private Point ToScreen(DrawPoint p, DrSpace s) => new(XOfIdx(Axis.Index(p.T)), s.Y(p.P));
    private double RoundTick(double p) => Math.Round(p / Tick) * Tick;
    /// <summary>Krok wartości okna: tick na wykresie ceny, 1 (całe kontrakty) w podoknie.</summary>
    private double Unit(DrSpace s) => s.Main ? Tick : 1;
    private double RoundTo(DrSpace s, double v) => s.Main ? RoundTick(v) : Math.Round(v);

    private DrSpace MainSpace => new(null, new DrawingGeometry.PaneBand(0, _fr.Ph, _fr.Lo, _fr.Hi), _fr.Pw);

    /// <summary>Okno rysunku z ostatniej klatki; null = podokna nie ma na wykresie, jest ukryte okiem albo nie ma skali (brak danych w widoku).</summary>
    private DrSpace? SpaceOf(string? pane)
    {
        if (!_frOk) return null;
        if (pane is null) return MainSpace;
        for (var k = 0; k < _panesDrawnN; k++)   // podokna z OSTATNIEJ klatki (geometria i skala są z niej), nie bieżąca lista wskaźników
            if (_panesDrawn[k] == pane)
                return _paneOk[k] ? new DrSpace(pane, new DrawingGeometry.PaneBand(_paneGeo[k].Y0, _paneGeo[k].H, _paneRange[k].Lo, _paneRange[k].Hi), _fr.Pw) : null;
        return null;
    }

    /// <summary>Okno pod punktem (pole wykresu ceny albo pas podokna); null = oś, rozdzielacz, oś czasu, podokno bez skali.</summary>
    private DrSpace? SpaceAt(Point p)
    {
        if (_n == 0 || !_frOk || p.X < 0 || p.X >= PlotW || p.Y < 0) return null;
        if (p.Y <= _fr.Ph) return MainSpace;
        for (var k = 0; k < _panesDrawnN; k++)
        {
            var (y0, h) = _paneGeo[k];
            if (p.Y >= y0 && p.Y <= y0 + h) return SpaceOf(_panesDrawn[k]);
        }
        return null;
    }

    /// <summary>Podokno jest na wykresie i nie jest ukryte okiem (jego rysunki są widoczne / zaznaczalne).</summary>
    private bool PaneShown(string? pane) => pane is null || (_ind is not null && !_ind.IsHidden(pane) && ActivePanes().Any(a => a.Id == pane));

    /// <summary>Okno tworzonego rysunku: ustalone przy pierwszym naciśnięciu, wcześniej okno pod kursorem.</summary>
    private DrSpace? CrSpace(Point? m) => _crHasPane ? SpaceOf(_crPane) : m is { } p ? SpaceAt(p) : null;

    /// <summary>Świeca wskaźnika podokna (Delta: 0 / max / min / delta, CVD: O/H/L/C) do magnesu; null = brak danych pod kursorem.</summary>
    private (double O, double H, double L, double C)? PaneCandle(string pane, int i)
    {
        if (_pd is null) return null;
        var j = i - _pd.From;
        if (j < 0 || j >= _pd.D.Length) return null;
        if (pane == IndicatorRegistry.Delta) { var d = _pd.D[j]; return d.Has ? (0, d.High, d.Low, d.Delta) : null; }
        var c = _pd.C[j]; return c.Has ? (c.Open, c.High, c.Low, c.Close) : null;
    }

    /// <summary>Punkt danych z pozycji myszy w oknie <paramref name="s"/> (Y przycięte do pasa okna): słaby magnes = najbliższe O/H/L/C świecy pod kursorem (w podoknie: świecy wskaźnika),
    /// ale tylko gdy leży ≤ <see cref="DrawingPrefs.MagnetStrength"/> px od kursora (suwak przy magnesie); inaczej (i bez magnesu) cena zaokrąglona do ticka (w podoknie do całych jednostek); X na środku świecy.
    /// Shift przy narzędziach z kątem 45° (od punktu <paramref name="anchor"/>) ma pierwszeństwo przed magnesem.</summary>
    private DrawPoint Resolve(Point m, DrSpace s, DrawPoint? anchor = null, bool rot45 = false)
    {
        m.Y = s.Band.Clamp(m.Y);
        if (rot45 && anchor is { } a && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            var ap = ToScreen(a, s);
            var q = DrawingGeometry.Snap45(new Px(ap.X, ap.Y), new Px(m.X, m.Y));
            return new DrawPoint(Axis.Time(IdxOfX(q.X)), s.V(s.Band.Clamp(q.Y)));
        }
        var idx = Math.Floor(IdxOfX(m.X));
        var t = Axis.Time(idx + 0.5);
        // słaby magnes dla wszystkich narzędzi (user 08.12: mocny „przyciąga tak, że nie da się nic ustawić”, np. łuk Arc) — tylko gdy O/H/L/C jest ≤ zasięg z suwaka (domyślnie 8 px) od kursora
        if (_dp.Magnet && idx >= 0 && idx < _n)
        {
            double mp;
            if (s.Main) mp = DrawingGeometry.MagnetPrice(in _c[(int)idx], s.V(m.Y));
            else if (PaneCandle(s.Pane!, (int)idx) is { } pc) mp = DrawingGeometry.MagnetValue(pc.O, pc.H, pc.L, pc.C, s.V(m.Y));
            else return new DrawPoint(t, RoundTo(s, s.V(m.Y)));
            if (DrawingGeometry.MagnetReaches(s.Y(mp), m.Y, _dp.MagnetStrength)) return new DrawPoint(t, mp);
        }
        return new DrawPoint(t, RoundTo(s, s.V(m.Y)));
    }

    /// <summary>Fixed text: położenie jako ułamek szerokości okna × <see cref="FixedScale"/> (czas punktu) i ułamek wysokości pasa okna (cena punktu) — niezależne od danych i rozmiaru wykresu.</summary>
    private const double FixedScale = 1_000_000;

    /// <summary>Punkt danych dla narzędzia <paramref name="tool"/>: Fixed text = ułamki ekranu okna; Brush / Marker = czas i wartość bez magnesu i bez zaokrąglenia (rysunek ręczny);
    /// pozostałe = <see cref="Resolve"/> (słaby magnes ≤ 8 px, Shift 45° dla rodziny Line).</summary>
    private DrawPoint ResolveFor(string tool, Point m, DrSpace s, DrawPoint? anchor = null)
    {
        var def = DrawingTools.Find(tool);
        if (def is { Fixed: true }) { var y = s.Band.Clamp(m.Y); return new DrawPoint((long)Math.Round(Math.Clamp(m.X / s.Pw, 0, 1) * FixedScale), (y - s.Top) / Math.Max(1, s.Band.H)); }
        if (def is { ByMove: true }) return new DrawPoint(Axis.Time(IdxOfX(m.X)), s.V(s.Band.Clamp(m.Y)));
        return Resolve(m, s, anchor, def?.Rotation45 == true);
    }

    // ───────────────────────── rysowanie ─────────────────────────
    private readonly Dictionary<(Color, int), Brush> _drFill = [];
    private Brush FillOf(Brush b, int opacityPct)
    {
        var c = (b as SolidColorBrush)?.Color ?? Colors.Gray;
        var k = (c, opacityPct);
        if (_drFill.TryGetValue(k, out var f)) return f;
        f = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * Math.Clamp(opacityPct, 0, 100) / 100.0), c.R, c.G, c.B)); f.Freeze();
        return _drFill[k] = f;
    }

    private Brush LineBrush(DrawingObject d) => OptBrush(d.Style.Color, d.Def?.ColorKey ?? "VaPick06Brush");
    private Brush FillBrush(DrawingObject d) => FillOf(d.Style.FillColor is { } fc ? OptBrush(fc, "VaPick06Brush") : LineBrush(d), d.Style.FillOpacity);
    private string DrPrice(double p) => p.ToString("N" + PriceDecimals(Tick), Inv).Replace(',', ' ');
    /// <summary>Wartość punktu w podpisach: cena z dokładnością ticka albo wartość wskaźnika w całych jednostkach.</summary>
    private string DrVal(DrSpace s, double v) => s.Main ? DrPrice(v) : Num(v);

    /// <summary>Rysunki okna <paramref name="s"/> w rysunku wykresu (pod kursorem, nad świecami / słupkami wskaźnika); przeciągane obiekty rysuje nakładka.</summary>
    private void DrawDrawings(DrawingContext dc, DrSpace s)
    {
        if (!DrVisible) return;
        foreach (var d in _dr!)
        {
            if (d.Pane != s.Pane || d.Hidden || (_drDragging && _drOrig.ContainsKey(d.Id))) continue;
            DrawObject(dc, d, s, _sel.Contains(d.Id));
        }
    }

    /// <summary>Znaczniki na osiach (wartość Horizontal line na osi swojego okna, czas Vertical line) — poza obszarem przyciętym do pola okna.</summary>
    private void DrawDrawingAxisTags(DrawingContext dc, DrSpace s, double th)
    {
        if (!DrVisible) return;
        foreach (var d in _dr!)
            if (d.Pane == s.Pane && !d.Hidden && !(_drDragging && _drOrig.ContainsKey(d.Id))) AxisTag(dc, d, s, th);
    }

    /// <summary>Rysunki podokna <paramref name="pane"/> (woła rysowanie podokien zaraz po słupkach wskaźnika), przycięte do jego pasa.</summary>
    private void DrawPaneDrawings(DrawingContext dc, string pane, double th)
    {
        if (!DrVisible || SpaceOf(pane) is not { } s) return;
        dc.PushClip(new RectangleGeometry(s.Clip));
        DrawDrawings(dc, s);
        dc.Pop();
        DrawDrawingAxisTags(dc, s, th);
    }

    private void AxisTag(DrawingContext dc, DrawingObject d, DrSpace s, double th)
    {
        if (!d.Style.ShowLabel || d.Points.Count == 0) return;
        var b = LineBrush(d); var pw = s.Pw;
        if (d.Tool is DrawingTools.HLine or DrawingTools.CrossLine)
        {
            var y = s.Y(d.Points[0].P);
            if (y < s.Top || y > s.Bottom) return;
            var t = Txt(DrVal(s, d.Points[0].P), 11, _onAccent, bold: true);
            dc.DrawRectangle(b, null, new Rect(pw + 1, Math.Floor(y) - 9, AxisW - 1, 18));
            dc.DrawText(t, new Point(pw + 8, Math.Floor(y) - t.Height / 2));
        }
        if (d.Tool is DrawingTools.VLine or DrawingTools.CrossLine)
        {
            var x = XOfIdx(Axis.Index(d.Points[0].T));
            if (x < 0 || x > pw) return;
            var ts = VdReplay.Core.Replay.BlindDates.Format(MarketTime.ToDisplay(d.Points[0].T), _iv.IsDays ? "dd.MM.yyyy" : "dd.MM HH:mm");
            var t = Txt(ts, 11, _onAccent, bold: true);
            var w = t.Width + 12;
            var tx = Math.Clamp(x - w / 2, 0, pw - w);
            dc.DrawRectangle(b, null, new Rect(tx, th + 1, w, TimeAxisH - 2));
            dc.DrawText(t, new Point(tx + 6, th + 5));
        }
    }

    private const double HandleR = 4.5;

    private void DrawHandles(DrawingContext dc, DrawingObject d, IReadOnlyList<Point> pts, DrSpace s, bool dim = false)
    {
        var pen = OptPen(LineBrush(d), LineKind.Solid, dim ? 1 : 2);
        foreach (var h in HandleList(d, pts, s))
        {
            var p = new Point(h.At.X, h.At.Y);
            if (h.Shape == DrawingGeometry.HandleShape.Square) dc.DrawRectangle(dim ? null : _bg, pen, new Rect(Math.Round(p.X - HandleR) + 0.5, Math.Round(p.Y - HandleR) + 0.5, 2 * HandleR - 1, 2 * HandleR - 1));
            else dc.DrawEllipse(dim ? null : _bg, pen, p, HandleR, HandleR);
        }
    }

    /// <summary>Uchwyty na ekranie (model w <see cref="DrawingGeometry.Handles"/>): Horizontal line ma uchwyt w miejscu kliknięcia (cena), Vertical line — na środku wysokości swojego okna.</summary>
    private List<DrawingGeometry.Handle> HandleList(DrawingObject d, IReadOnlyList<Point> pts, DrSpace sp)
    {
        var pw = sp.Pw;
        if (d.Tool == DrawingTools.HLine) return [new(new Px(Math.Clamp(pts[0].X, 12, pw - 12), pts[0].Y), DrawingGeometry.HandleShape.Round, 0, 0)];
        if (d.Tool == DrawingTools.VLine) return [new(new Px(pts[0].X, Math.Clamp(pts[0].Y, sp.Top + 12, Math.Max(sp.Top + 12, sp.Bottom - 12))), DrawingGeometry.HandleShape.Round, 0, 0)];
        if (d.Tool == DrawingTools.Comment) return [new(new Px(pts[0].X, pts[0].Y), DrawingGeometry.HandleShape.Round, 0, 0)];   // ramkę tekstu łapie się za nią samą (CommentBox), uchwyt nie zasłania tekstu
        return DrawingGeometry.Handles(d.Tool, pts.Select(p => new Px(p.X, p.Y)).ToList());
    }

    private List<Point> HandlePoints(DrawingObject d, IReadOnlyList<Point> pts, DrSpace sp) => HandleList(d, pts, sp).Select(h => new Point(h.At.X, h.At.Y)).ToList();

    /// <summary>Punkty rysunku na ekranie. Fixed text: z ułamków okna; Regression channel: cena końców = wartość prostej regresji (nie kliknięta cena).</summary>
    private List<Point> ScreenPts(DrawingObject d, DrSpace sp)
    {
        if (d.Def is { Fixed: true }) return d.Points.Select(p => new Point(p.T / FixedScale * sp.Pw, sp.Top + p.P * sp.Band.H)).ToList();
        var pts = d.Points.Select(p => ToScreen(p, sp)).ToList();
        if (d.Tool == DrawingTools.Regression && RegFit(d) is { } rf)
            for (var i = 0; i < pts.Count && i < 2; i++) pts[i] = new Point(pts[i].X, sp.Y(rf.Fit.At(rf.Idx[i] - rf.Lo)));
        if (DrawingTools.IsMinotauro(d.Tool))   // punkty 3–4 niosą tylko czas (szerokość pudełek) — leżą na wysokości punktu 2
            for (var i = 2; i < pts.Count; i++) pts[i] = new Point(pts[i].X, pts[1].Y);
        return pts;
    }

    private void DrawObject(DrawingContext dc, DrawingObject d, DrSpace sp, bool selected)
    {
        if (d.Points.Count == 0 || d.Def is not { } def) return;
        var s = d.Style; var pts = ScreenPts(d, sp); var pw = sp.Pw;
        var b = LineBrush(d); var pen = OptPen(b, s.Line, s.Width);
        switch (d.Tool)
        {
            case DrawingTools.HLine:
            {
                var y = Floor05(pts[0].Y);
                dc.DrawLine(pen, new Point(0, y), new Point(pw, y));
                if (s.Text.Length > 0) { var t = Txt(s.Text, 11, b); dc.DrawText(t, new Point(pw - t.Width - 8, y - t.Height - 2)); }
                break;
            }
            case DrawingTools.VLine:
            {
                var x = Floor05(pts[0].X);
                dc.DrawLine(pen, new Point(x, sp.Top), new Point(x, sp.Bottom));
                if (s.Text.Length > 0) { var t = Txt(s.Text, 11, b); dc.DrawText(t, new Point(x + 5, sp.Top + 8)); }
                break;
            }
            case DrawingTools.Line:
            {
                var (a, c) = DrawingGeometry.Extend(new Px(pts[0].X, pts[0].Y), new Px(pts[1].X, pts[1].Y), s.LeftRay, s.RightRay, 0, pw);
                dc.DrawLine(pen, new Point(a.X, a.Y), new Point(c.X, c.Y));
                if (s.Text.Length > 0) { var t = Txt(s.Text, 11, b); dc.DrawText(t, new Point((pts[0].X + pts[1].X) / 2 - t.Width / 2, (pts[0].Y + pts[1].Y) / 2 - t.Height - 4)); }
                break;
            }
            case DrawingTools.Rect:
            {
                var r = RectOf(d, pts, pw);
                dc.DrawRectangle(s.Fill ? FillBrush(d) : null, pen, r);
                if (s.MiddleLine) { var my = Floor05(r.Top + r.Height / 2); dc.DrawLine(OptPen(b, LineKind.Dash, 1), new Point(r.Left, my), new Point(r.Right, my)); }
                if (s.ShowLabel)
                {
                    var top = Math.Max(d.Points[0].P, d.Points[1].P); var bot = Math.Min(d.Points[0].P, d.Points[1].P);
                    var tt = Txt(DrVal(sp, top), 10.5, b); var tb = Txt(DrVal(sp, bot), 10.5, b);
                    dc.DrawText(tt, new Point(r.Right - tt.Width - 4, r.Top - tt.Height - 1));
                    dc.DrawText(tb, new Point(r.Right - tb.Width - 4, r.Bottom + 1));
                }
                if (s.Text.Length > 0) { var t = Txt(s.Text, s.FontSize, b); dc.DrawText(t, new Point(r.Left + r.Width / 2 - t.Width / 2, r.Top + r.Height / 2 - t.Height / 2)); }
                break;
            }
            case DrawingTools.Circle:
            {
                var rad = (pts[1] - pts[0]).Length;
                dc.DrawEllipse(s.Fill ? FillBrush(d) : null, pen, pts[0], rad, rad);
                break;
            }
            case DrawingTools.FibRetracement: DrawFib(dc, d, pts, sp, b); break;
            case DrawingTools.Ruler: DrawRuler(dc, d, pts, sp); break;
            case DrawingTools.PriceTargets: DrawTargets(dc, d, pts, pw, b); break;
            case DrawingTools.UpArrow or DrawingTools.DownArrow:
                dc.DrawGeometry(b, null, ArrowGeo(pts[0], s.Size, d.Tool == DrawingTools.UpArrow));
                break;
            case DrawingTools.Text or DrawingTools.FixedText:
            {
                var r = TextRect(d, pts[0]);
                if (s.TextBack) dc.DrawRoundedRectangle(_legendBack ??= Dim(_bg, 0.9), OptPen(Res("LineStrongBrush"), LineKind.Solid, 1), r, 4, 4);
                DrawTextLines(dc, d, r, b);
                if (selected) dc.DrawRectangle(null, OptPen(b, LineKind.Dash, 1), r);
                break;
            }
            default: DrawWave2(dc, d, pts, sp, b, pen, selected); break;
        }
        if (selected) DrawHandles(dc, d, pts, sp);
    }

    private void DrawTextLines(DrawingContext dc, DrawingObject d, Rect r, Brush b)
    {
        var y = r.Top + 4;
        foreach (var line in TextLines(d.Style.Text)) { var t = Txt(line, d.Style.FontSize, b); dc.DrawText(t, new Point(r.Left + 6, y)); y += t.Height; }
    }

    private static string[] TextLines(string s) => (s.Length == 0 ? " " : s).Replace("\r", "").Split('\n');

    private Rect TextRect(DrawingObject d, Point p)
    {
        var (w, h) = TextSize(d);
        return new Rect(p.X - w / 2, p.Y - h / 2, w, h);
    }

    private (double W, double H) TextSize(DrawingObject d)
    {
        double w = 0, h = 0;
        foreach (var line in TextLines(d.Style.Text)) { var t = Txt(line, d.Style.FontSize, _text); w = Math.Max(w, t.Width); h += t.Height; }
        return (w + 12, h + 8);
    }

    private static Rect RectOf(DrawingObject d, IReadOnlyList<Point> pts, double pw)
    {
        var l = Math.Min(pts[0].X, pts[1].X); var r = Math.Max(pts[0].X, pts[1].X);
        if (d.Style.LeftRay) l = Math.Min(l, 0);
        if (d.Style.RightRay) r = Math.Max(r, pw);
        var t = Math.Min(pts[0].Y, pts[1].Y); var b = Math.Max(pts[0].Y, pts[1].Y);
        return new Rect(Math.Floor(l) + 0.5, Math.Floor(t) + 0.5, Math.Max(1, Math.Round(r - l)), Math.Max(1, Math.Round(b - t)));
    }

    private static Geometry ArrowGeo(Point tip, double s, bool up)
    {
        var k = up ? 1 : -1; var y0 = tip.Y + k * 3;   // ostrze 3 px od ceny
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(tip.X, y0), true, true);
            c.LineTo(new Point(tip.X - s * 0.5, y0 + k * s * 0.55), true, false);
            c.LineTo(new Point(tip.X - s * 0.17, y0 + k * s * 0.55), true, false);
            c.LineTo(new Point(tip.X - s * 0.17, y0 + k * s * 1.15), true, false);
            c.LineTo(new Point(tip.X + s * 0.17, y0 + k * s * 1.15), true, false);
            c.LineTo(new Point(tip.X + s * 0.17, y0 + k * s * 0.55), true, false);
            c.LineTo(new Point(tip.X + s * 0.5, y0 + k * s * 0.55), true, false);
        }
        g.Freeze();
        return g;
    }

    private IEnumerable<(FibLevel L, double Price)> FibLevels(DrawingObject d) =>
        (d.Style.Levels ?? []).Where(l => l.On).Select(l => (l, DrawingGeometry.FibPrice(d.Points[0].P, d.Points[1].P, l.Value, d.Style.Reverse)));

    private (double L, double R) FibSpan(DrawingObject d, IReadOnlyList<Point> pts, double pw)
    {
        var l = Math.Min(pts[0].X, pts[1].X); var r = Math.Max(pts[0].X, pts[1].X);
        if (d.Style.LeftRay) l = 0;
        if (d.Style.RightRay) r = pw;
        return (l, r);
    }

    private void DrawFib(DrawingContext dc, DrawingObject d, IReadOnlyList<Point> pts, DrSpace sp, Brush b)
    {
        var (l, r) = FibSpan(d, pts, sp.Pw);
        var lv = FibLevels(d).OrderBy(x => x.Price).ToList();
        if (d.Style.FillLevels)
            for (var i = 0; i + 1 < lv.Count; i++)
            {
                var y0 = sp.Y(lv[i].Price); var y1 = sp.Y(lv[i + 1].Price);
                var lb = lv[i + 1].L.Color is { } c ? OptBrush(c, "VaPick06Brush") : b;
                dc.DrawRectangle(FillOf(lb, d.Style.FillOpacity), null, new Rect(l, Math.Min(y0, y1), Math.Max(0, r - l), Math.Abs(y1 - y0)));
            }
        var lastLabelY = double.NaN;
        foreach (var (lev, price) in lv)
        {
            var y = Floor05(sp.Y(price));
            var lb = lev.Color is { } c ? OptBrush(c, "VaPick06Brush") : b;
            dc.DrawLine(OptPen(lb, d.Style.Line, d.Style.Width), new Point(l, y), new Point(r, y));
            var pct = lev.Value.ToString("0.###", Inv);
            var label = d.Style.LabelMode switch
            {
                FibLabelMode.Percent => pct + "%",
                FibLabelMode.Price => DrVal(sp, price),
                FibLabelMode.PriceAndPercent => $"{pct}% ({DrVal(sp, price)})",
                _ => null,
            };
            if (label is null) continue;
            var t = Txt(label, 10.5, lb);
            if (Math.Abs(y - lastLabelY) < t.Height) continue;   // poziomy bliżej niż wysokość tekstu: podpis tylko pierwszego (bez nakładania)
            lastLabelY = y;
            dc.DrawText(t, new Point(Math.Max(4, l + 4), y - t.Height - 1));
        }
        if (d.Style.ShowTrendLine) dc.DrawLine(OptPen(b, LineKind.Dash, 1), pts[0], pts[1]);
    }

    /// <summary>Czas jako „40m”, „2h 05m”, „3d 4h”.</summary>
    internal static string Span(long sec)
    {
        sec = Math.Abs(sec);
        if (sec < 3600) return $"{sec / 60}m";
        if (sec < 86400) return $"{sec / 3600}h {sec % 3600 / 60:00}m";
        return $"{sec / 86400}d {sec % 86400 / 3600}h";
    }

    internal DrawingGeometry.RulerStats RulerStatsOf(DrawingObject d)
    {
        var ax = Axis;
        var i0 = (int)Math.Floor(ax.Index(d.Points[0].T)); var i1 = (int)Math.Floor(ax.Index(d.Points[1].T));
        return DrawingGeometry.Measure(_c, _n, i0, i1, d.Points[0].P, d.Points[1].P, Tick, d.Points[0].T, d.Points[1].T);
    }

    private void DrawRuler(DrawingContext dc, DrawingObject d, IReadOnlyList<Point> pts, DrSpace sp)
    {
        var st = RulerStatsOf(d);
        var up = st.DeltaPrice >= 0;
        var col = up ? _up : Res("ImbSellBrush");
        var r = new Rect(pts[0], pts[1]);
        dc.DrawRectangle(FillOf(col, d.Style.FillOpacity), null, r);
        var pen = OptPen(col, LineKind.Solid, 1);
        var midX = Floor05(r.Left + r.Width / 2); var midY = Floor05(r.Top + r.Height / 2);
        dc.DrawLine(pen, new Point(midX, r.Top), new Point(midX, r.Bottom));
        dc.DrawLine(pen, new Point(r.Left, midY), new Point(r.Right, midY));
        var tipY = pts[1].Y; var k = pts[1].Y < pts[0].Y ? 1 : -1;
        dc.DrawLine(pen, new Point(midX, tipY), new Point(midX - 4, tipY + 5 * k));
        dc.DrawLine(pen, new Point(midX, tipY), new Point(midX + 4, tipY + 5 * k));
        var sign = up ? "+" : "−";
        // w podoknie: różnica wartości wskaźnika (ticki, procent i wolumen ceny nie mają tam sensu)
        var lines = sp.Main
            ? new List<string>
            {
                $"{sign}{DrPrice(Math.Abs(st.DeltaPrice))}  ({sign}{Math.Abs(st.Ticks)} ticks)  {sign}{Math.Abs(st.Percent):0.00}%",
                $"{st.Bars} bars  ·  {Span(st.Seconds)}",
                "Vol " + st.Volume.ToString("N0", Inv).Replace(',', ' '),
            }
            : [$"{sign}{Num(Math.Abs(st.DeltaPrice))}", $"{st.Bars} bars  ·  {Span(st.Seconds)}"];
        var ts = lines.Select(x => Txt(x, 11, _text)).ToList();
        var w = ts.Max(t => t.Width) + 14; var h = ts.Sum(t => t.Height) + 8;
        var bx = Math.Clamp(midX - w / 2, 2, Math.Max(2, sp.Pw - w - 2));
        var by = up ? r.Top - h - 6 : r.Bottom + 6;
        by = Math.Clamp(by, sp.Top + 2, Math.Max(sp.Top + 2, sp.Bottom - h - 2));
        dc.DrawRoundedRectangle(FillOf(col, 85), null, new Rect(bx, by, w, h), 4, 4);
        var y = by + 4;
        foreach (var t in ts) { dc.DrawText(t, new Point(bx + 7, y)); y += t.Height; }
    }

    internal DrawingGeometry.TargetStats TargetStatsOf(DrawingObject d) =>
        DrawingGeometry.Targets(d.Points[0].P, d.Points[1].P, d.Points[2].P, Tick, _inst?.TickValue ?? 5, d.Style.RiskUnit, d.Style.Risk);

    private void DrawTargets(DrawingContext dc, DrawingObject d, IReadOnlyList<Point> pts, double pw, Brush b)
    {
        var st = TargetStatsOf(d);
        var x0 = Math.Min(pts[0].X, pts[1].X); var x1 = Math.Max(pts[0].X, pts[1].X);
        if (x1 - x0 < 8) x1 = x0 + 8;
        var ye = pts[0].Y; var ys = pts[1].Y; var yt = pts[2].Y;
        var tp = _up; var sl = Res("ImbSellBrush");
        var op = d.Style.Fill ? d.Style.FillOpacity : 0;
        dc.DrawRectangle(FillOf(tp, op), OptPen(FillOf(tp, 70), LineKind.Solid, 1), new Rect(new Point(x0, ye), new Point(x1, yt)));
        dc.DrawRectangle(FillOf(sl, op), OptPen(FillOf(sl, 70), LineKind.Solid, 1), new Rect(new Point(x0, ye), new Point(x1, ys)));
        dc.DrawLine(OptPen(b, LineKind.Solid, Math.Max(1, d.Style.Width)), new Point(x0, Floor05(ye)), new Point(x1, Floor05(ye)));
        void Tag(string text, Brush back, double y, bool above)
        {
            var t = Txt(text, 10.5, _text);
            var w = t.Width + 10; var h = t.Height + 2;
            var x = Math.Clamp(x0 + (x1 - x0) / 2 - w / 2, 2, Math.Max(2, pw - w - 2));
            var ty = above ? y - h - 3 : y + 3;
            dc.DrawRoundedRectangle(back, null, new Rect(x, ty, w, h), 3, 3);
            dc.DrawText(t, new Point(x + 5, ty + 1));
        }
        var tUp = yt < ys;
        Tag($"Target {DrPrice(d.Points[2].P)}  ·  {st.TargetTicks} ticks  ·  ${st.RewardMoney:N0}".Replace(',', ' '), FillOf(tp, 80), yt, tUp);
        Tag($"Stop {DrPrice(d.Points[1].P)}  ·  {st.StopTicks} ticks  ·  ${st.RiskMoney:N0}".Replace(',', ' '), FillOf(sl, 80), ys, !tUp);
        var mid = Txt($"{(st.Long ? "Long" : "Short")}  ·  {st.Qty} ct  ·  R:R {st.RiskReward:0.00}", 10.5, _text);
        var mx = Math.Clamp(x1 + 6, 2, Math.Max(2, pw - mid.Width - 12));
        if (mx + mid.Width + 10 > pw) mx = x0 - mid.Width - 16;
        dc.DrawRoundedRectangle(_legendBack ??= Dim(_bg, 0.9), OptPen(b, LineKind.Solid, 1), new Rect(mx, ye - mid.Height / 2 - 2, mid.Width + 10, mid.Height + 4), 3, 3);
        dc.DrawText(mid, new Point(mx + 5, ye - mid.Height / 2));
    }

    /// <summary>Nakładka rysunków: przeciągane obiekty, podgląd tworzonego, tymczasowy Ruler, uchwyty obiektu pod kursorem.</summary>
    /// <summary>Każdy obiekt w swoim oknie (przycięty do pasa tego okna); dymek „tylko na wykresie ceny” przy kursorze nad podoknem.</summary>
    private void DrawDrawingOverlay(DrawingContext dc, double pw, double ph, double th, double lo, double hi)
    {
        if (_dr is null) return;
        void In(DrSpace? s, Action<DrSpace> draw)
        {
            if (s is not { } sp) return;
            dc.PushClip(new RectangleGeometry(sp.Clip)); draw(sp); dc.Pop();
        }
        if (_drDragging)
            foreach (var d in _dr) if (_drOrig.ContainsKey(d.Id)) In(SpaceOf(d.Pane), s => DrawObject(dc, d, s, true));
        if (_creator.Tool is { } tool && _creator.Preview() is { } pp && _mouse is not null && _drBlocked is null)
            In(CrSpace(_mouse), s =>
            {
                var tmp = new DrawingObject { Tool = tool.Id, Pane = s.Pane, Points = pp, Style = _dp.StyleFor(tool.Id) };
                if (tool.Id == DrawingTools.PriceTargets) CompleteTargets(tmp);
                DrawObject(dc, tmp, s, false);
                DrawHandles(dc, tmp, ScreenPts(tmp, s), s);
            });
        if (_ruler is not null) In(SpaceOf(_ruler.Pane), s => DrawObject(dc, _ruler, s, false));
        if (!_drDragging && _creator.Tool is null && _drHover.Id != 0 && !_sel.Contains(_drHover.Id) && DrVisible && _dr.FirstOrDefault(x => x.Id == _drHover.Id) is { Hidden: false } hv)
            In(SpaceOf(hv.Pane), s =>
            {
                var hp = ScreenPts(hv, s);
                DrawHandles(dc, hv, hp, s, dim: true);
                if (hv.Tool == DrawingTools.Note && !hv.Style.AlwaysShowText) DrawNoteText(dc, hv, hp[0]);   // Note: tekst po najechaniu (na nakładce — bez przebudowy rysunku)
            });
        if (_drDragging) foreach (var d in _dr) if (_drOrig.ContainsKey(d.Id) && SpaceOf(d.Pane) is { } s) AxisTag(dc, d, s, th);
        if (_drBlocked is not null && _mouse is { } m) DrawBlockedHint(dc, _drBlocked, m, pw);
    }

    /// <summary>Dymek przy kursorze nad podoknem: wybrane narzędzie działa tylko na wykresie ceny.</summary>
    private void DrawBlockedHint(DrawingContext dc, string tool, Point m, double pw)
    {
        var t = Txt(DrawingTools.PaneBlockedHint(tool), 11, _text);
        var w = t.Width + 14; var h = t.Height + 6;
        var x = Math.Clamp(m.X + 14, 2, Math.Max(2, pw - w - 2)); var y = m.Y - h - 8;
        dc.DrawRoundedRectangle(_label, OptPen(_line, LineKind.Solid, 1), new Rect(x, y, w, h), 4, 4);
        dc.DrawText(t, new Point(x + 7, y + 3));
    }

    // ───────────────────────── trafienia ─────────────────────────
    /// <summary>Obiekt pod punktem (od wierzchu): (rysunek, indeks uchwytu albo -1 = ciało) albo (null, -1).</summary>
    /// <summary>Tylko obiekty okna pod punktem — klik w podoknie nie łapie rysunku wykresu ceny i odwrotnie (jak w starej platformie po poprawce 15.10).</summary>
    internal (DrawingObject? Obj, int Handle) DrawingHit(Point p)
    {
        if (!DrVisible || !_frOk || SpaceAt(p) is not { } sp) return (null, -1);
        for (var k = _dr!.Count - 1; k >= 0; k--)
        {
            var d = _dr[k];
            if (d.Pane != sp.Pane || d.Hidden || d.Points.Count == 0 || d.Def is null) continue;
            var pts = ScreenPts(d, sp);
            var hp = HandlePoints(d, pts, sp);
            var best = -1; var bestD = DrawingGeometry.HitHandle;
            for (var i = 0; i < hp.Count; i++) { var dd = (hp[i] - p).Length; if (dd <= bestD) { bestD = dd; best = i; } }   // najbliższy uchwyt (narożnik i środek boku małego prostokąta leżą blisko siebie)
            if (best >= 0) return (d, best);
            if (BodyHit(d, pts, p, sp)) return (d, -1);
        }
        return (null, -1);
    }

    private bool BodyHit(DrawingObject d, List<Point> pts, Point p, DrSpace sp)
    {
        var pw = sp.Pw;
        const double L = DrawingGeometry.HitLine;
        var q = new Px(p.X, p.Y);
        switch (d.Tool)
        {
            case DrawingTools.HLine: return Math.Abs(p.Y - pts[0].Y) <= L;
            case DrawingTools.VLine: return Math.Abs(p.X - pts[0].X) <= L;
            case DrawingTools.Line:
            {
                var (a, b) = DrawingGeometry.Extend(new Px(pts[0].X, pts[0].Y), new Px(pts[1].X, pts[1].Y), d.Style.LeftRay, d.Style.RightRay, 0, pw);
                return DrawingGeometry.DistToSegment(q, a, b) <= L;
            }
            case DrawingTools.Rect:
            {
                var r = RectOf(d, pts, pw);
                var outer = r; outer.Inflate(L, L);
                if (!outer.Contains(p)) return false;
                if (d.Style.Fill) return true;
                var inner = r; inner.Inflate(-L, -L);
                return inner.IsEmpty || !inner.Contains(p);
            }
            case DrawingTools.Circle:
            {
                var rad = (pts[1] - pts[0]).Length; var dist = (p - pts[0]).Length;
                return Math.Abs(dist - rad) <= L || (d.Style.Fill && dist <= rad);
            }
            case DrawingTools.FibRetracement:
            {
                var (l, r) = FibSpan(d, pts, pw);
                if (d.Style.ShowTrendLine && DrawingGeometry.DistToSegment(q, new Px(pts[0].X, pts[0].Y), new Px(pts[1].X, pts[1].Y)) <= L) return true;
                if (p.X < l - L || p.X > r + L) return false;
                return FibLevels(d).Any(x => Math.Abs(sp.Y(x.Price) - p.Y) <= L);
            }
            case DrawingTools.PriceTargets:
            {
                var x0 = Math.Min(pts[0].X, pts[1].X); var x1 = Math.Max(Math.Max(pts[0].X, pts[1].X), x0 + 8);
                var y0 = Math.Min(pts[1].Y, pts[2].Y); var y1 = Math.Max(pts[1].Y, pts[2].Y);
                return p.X >= x0 - L && p.X <= x1 + L && p.Y >= y0 - L && p.Y <= y1 + L;
            }
            case DrawingTools.UpArrow or DrawingTools.DownArrow:
                return Inflated(ArrowGeo(pts[0], d.Style.Size, d.Tool == DrawingTools.UpArrow).Bounds, 3).Contains(p);
            case DrawingTools.Text or DrawingTools.FixedText: return TextRect(d, pts[0]).Contains(p);
        }
        return Wave2Hit(d, pts, p, sp);
    }

    private static Rect Inflated(Rect r, double by) { r.Inflate(by, by); return r; }

    /// <summary>Prostokąt zaznaczonego obiektu na ekranie (do ustawienia pływającego paska); null = nic zaznaczonego albo poza widokiem.</summary>
    internal Rect? SelectionBounds()
    {
        if (PrimaryDrawing is not { } d || !_frOk || !DrVisible || d.Hidden || SpaceOf(d.Pane) is not { } sp) return null;
        var raw = ScreenPts(d, sp);
        var pts = HandlePoints(d, raw, sp);
        if (d.Tool == DrawingTools.Circle) { var c = pts[0]; var rad = (pts[1] - pts[0]).Length; return new Rect(c.X - rad, c.Y - rad, 2 * rad, 2 * rad); }
        if (d.Tool is DrawingTools.Text or DrawingTools.FixedText) return TextRect(d, raw[0]);
        if (Wave2Bounds(d, raw, sp) is { } wb) return wb;
        var r = new Rect(raw[0], raw[0]);
        foreach (var p in raw.Concat(pts)) r.Union(p);
        if (d.Tool == DrawingTools.PriceTargets) r.Union(ToScreen(d.Points[2], sp));
        return r;
    }

    // ───────────────────────── mysz ─────────────────────────
    private bool InPlot(Point p) => _n > 0 && _frOk && p.X >= 0 && p.X < PlotW && p.Y >= 0 && p.Y <= PlotH;

    /// <summary>Narzędzie nie działa w oknie <paramref name="s"/> (Price targets w podoknie) — przed postawieniem pierwszego punktu.</summary>
    private bool BlockedIn(DrawingToolDef tool, DrSpace? s) => !_crHasPane && s is { Main: false } && !DrawingTools.AllowedInPane(tool.Id);

    private bool DrMouseDown(Point p, MouseButtonEventArgs e)
    {
        _drSwallowUp = false;
        if (_dr is null) return false;
        var at = SpaceAt(p);
        if (_creator.Tool is { } tool)
        {
            // po pierwszym punkcie okno jest ustalone: klik poza nim (ale w polu wykresu) stawia punkt na krawędzi okna
            var s = _crHasPane ? (InPlot(p) ? SpaceOf(_crPane) : null) : at;
            if (s is not { } sp) return false;
            Focus();
            if (BlockedIn(tool, sp)) { _drSwallowUp = true; return true; }   // klik w podoknie nic nie stawia (dymek przy kursorze)
            if (!_crHasPane) { _crPane = sp.Pane; _crHasPane = true; }
            var anchor = _creator.Placed.Count > 0 ? _creator.Placed[0] : (DrawPoint?)null;
            var dp = ResolveFor(tool.Id, p, sp, anchor);
            if (_creator.Down(new Px(p.X, p.Y), dp)) Complete();
            _drSwallowUp = true; CaptureMouse();
            _drOvVer++; UpdateOverlay(false);
            return true;
        }
        if (at is null) return false;
        if (_ruler is not null) { _ruler = null; _drOvVer++; UpdateOverlay(false); }
        var (obj, handle) = DrawingHit(p);
        if (obj is null)
        {
            if (_sel.Count > 0) { _sel.Clear(); InvalidateBase(); DrawingSelectionChanged?.Invoke(); }
            return false;
        }
        Focus();
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl) { if (!_sel.Remove(obj.Id)) _sel.Add(obj.Id); }
        else if (!_sel.Contains(obj.Id)) { _sel.Clear(); _sel.Add(obj.Id); }
        else { _sel.Remove(obj.Id); _sel.Add(obj.Id); }   // ten obiekt staje się głównym (pasek)
        if (_selProfile != 0 || _selVwap != 0) { _selProfile = 0; _selVwap = 0; }
        InvalidateBase(); DrawingSelectionChanged?.Invoke();
        if (handle >= 0 && HandleList(obj, ScreenPts(obj, at.Value), at.Value)[handle].Whole) handle = -1;   // środek linii = przesuń całość
        if (handle < 0 && obj.Tool == DrawingTools.HLine && _sel.Count == 1) handle = 0;   // Horizontal line za linię = jak za uchwyt: cena z magnesu / ticka
        if (handle < 0 && obj.Tool == DrawingTools.Comment && _sel.Count == 1 && obj.Points.Count >= 2)
        {
            var box = ScreenPts(obj, at.Value)[1];
            if (TextRect(obj, box).Contains(p)) { handle = CommentBox; _drGrab = box - p; }   // za ramkę: rusza tylko ramka (strzałka zostaje w punkcie)
        }
        _drPress = ctrl ? null : obj; _drPressHandle = handle; _drPressAt = p;
        _drSwallowUp = true;
        CaptureMouse();
        return true;
    }

    private bool DrMouseMove(Point p)
    {
        if (_dr is null) return false;
        if (_creator.Tool is { } tool)
        {
            if (!_frOk || _n == 0) return false;
            var s = CrSpace(p);
            _drBlocked = s is not null && BlockedIn(tool, s) ? tool.Name : null;
            if (s is { } sp && _drBlocked is null)
            {
                var anchor = _creator.Placed.Count > 0 ? _creator.Placed[0] : (DrawPoint?)null;
                // z wciśniętym LPM: Brush / Marker dokłada punkty (limit 200 kończy rysunek); pozostałe narzędzia — podgląd jak bez przycisku
                if (_creator.Drag(new Px(p.X, p.Y), ResolveFor(tool.Id, p, sp, anchor))) Complete();
            }
            Cursor = _drBlocked is not null ? Cursors.No : Cursors.Cross;
            _drOvVer++;
            return true;
        }
        if (_drawMode is not null)
        {
            // Custom profile / VWAP z paska VA: tylko na wykresie ceny — nad podoknem dymek
            var blocked = SpaceAt(p) is { Main: false } ? (_drawMode == "vwap" ? "Custom VWAP" : "Custom profile") : null;
            if (blocked != _drBlocked) { _drBlocked = blocked; _drOvVer++; }
            if (blocked is not null) { Cursor = Cursors.No; return true; }
        }
        else if (_drBlocked is not null) { _drBlocked = null; _drOvVer++; }
        if (_drPress is { } pr && !_drDragging)
        {
            if ((p - _drPressAt).Length < 1 || pr.Locked) return true;
            BeginDrag(pr);
        }
        if (_drDragging) { _drLastMouse = p; ApplyDrag(p); _drOvVer++; return true; }
        if (SpaceAt(p) is null) { if (_drHover.Id != 0) { _drHover = (0, -1); _drOvVer++; } return false; }
        var (obj, handle) = DrawingHit(p);
        var h = (obj?.Id ?? 0, obj is null ? -1 : handle);
        if (h != _drHover) { _drHover = h; _drOvVer++; }
        if (obj is null) return false;
        Cursor = obj.Locked ? Cursors.Arrow : handle >= 0 ? Cursors.SizeAll : Cursors.Hand;
        return true;
    }

    private bool DrMouseUp(Point p)
    {
        if (_dr is null) return false;
        var swallow = _drSwallowUp; _drSwallowUp = false;
        if (_creator.Tool is { } tool && swallow)
        {
            var anchor = _creator.Placed.Count > 0 ? _creator.Placed[0] : (DrawPoint?)null;
            if (_crHasPane && SpaceOf(_crPane) is { } sp && _creator.Up(new Px(p.X, p.Y), ResolveFor(tool.Id, p, sp, anchor))) Complete();
            else if (tool.ByMove && !_creator.Pressed && _creator.Placed.Count == 0) _crHasPane = false;   // Brush: klik bez ruchu nic nie narysował — okno ustala następne wciśnięcie
            _drOvVer++; UpdateOverlay(false);
            FireOpenAfterUp();
            return true;
        }
        if (_drDragging)
        {
            EndDrag();
            return true;
        }
        _drPress = null;
        FireOpenAfterUp();
        return swallow;
    }

    private void FireOpenAfterUp()
    {
        if (_drOpenAfterUp == 0) return;
        var id = _drOpenAfterUp; _drOpenAfterUp = 0;
        DrawingSettingsRequested?.Invoke(id);
    }

    /// <summary>PPM w dół przy aktywnym narzędziu jest tylko pochłaniany; PPM w górę anuluje rysowanie, a przy zmiennej liczbie punktów (Polygon, Elliott) kończy rysunek,
    /// gdy postawiono minimum (3b.1.4 pkt 5).</summary>
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (_creator.Active) { e.Handled = true; return; }
        base.OnMouseRightButtonDown(e);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (_creator.Active) { RightUpWhileDrawing(); e.Handled = true; return; }
        if (MenuRightUp(e)) { e.Handled = true; return; }   // menu wykresu (e7h) — rysunki, poziomy i legenda mają swoje akcje
        base.OnMouseRightButtonUp(e);
    }

    private void RightUpWhileDrawing()
    {
        if (_creator.FinishShort()) { Complete(); if (IsMouseCaptured) ReleaseMouseCapture(); _drSwallowUp = false; UpdateOverlay(false); FireOpenAfterUp(); return; }
        CancelTool();
    }

    private void CancelTool()
    {
        _creator.Cancel(); _drSwallowUp = false; _crHasPane = false; _drBlocked = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        _drOvVer++; UpdateOverlay(false);
        _drToolDone?.Invoke();
    }

    /// <summary>Price targets: trzeci punkt (cel) = wejście ± R × ryzyko; stop równy wejściu → 20 ticków; prawa krawędź co najmniej 12 świec za wejściem.</summary>
    private void CompleteTargets(DrawingObject d)
    {
        var e = d.Points[0]; var s = d.Points[1];
        if (Math.Abs(s.P - e.P) < Tick / 2) s.P = e.P - 20 * Tick;
        var ax = Axis;
        if (ax.Index(s.T) < ax.Index(e.T) + 3) s.T = ax.Time(ax.Index(e.T) + 12);
        var t = new DrawPoint(s.T, DrawingGeometry.DefaultTarget(e.P, s.P, d.Style.TargetR, Tick));
        d.Points = [e, s, t];
    }

    private void Complete()
    {
        if (_creator.Tool is not { } tool || _dr is null) return;
        var d = new DrawingObject { Tool = tool.Id, Pane = _crHasPane ? _crPane : null, Points = [.. _creator.Placed], Style = _dp.StyleFor(tool.Id) };
        _crHasPane = false;
        if (tool.Id == DrawingTools.PriceTargets) CompleteTargets(d);
        if (tool.Temporary) _ruler = d;
        else
        {
            d.Id = Math.Max(NextIdHint?.Invoke() ?? 0, (_dr.Count == 0 ? 0 : _dr.Max(x => x.Id)) + 1);
            _dr.Add(d);
            _sel.Clear(); _sel.Add(d.Id);
            if (tool.Id is DrawingTools.Text or DrawingTools.FixedText or DrawingTools.Note or DrawingTools.Comment) _drOpenAfterUp = d.Id;   // okienko z polem tekstu na puszczeniu myszy
            InvalidateBase();
            _drChanged?.Invoke();
            DrawingSelectionChanged?.Invoke();
        }
        var stay = _dp.StayInDrawingMode || Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (stay) _creator.Start(tool);
        else { _creator.Cancel(); _drToolDone?.Invoke(); }
        _drOvVer++;
    }

    /// <summary>Najmniejsze wolne Id w całej sesji (rysunki innych symboli) — podaje karta wykresu.</summary>
    internal Func<int>? NextIdHint;

    private void BeginDrag(DrawingObject pr)
    {
        _drDragging = true; _dragChart = this; _drExtraIdx = 0; _drExtraTicks = 0;
        _drOrig.Clear();
        if (_drPressHandle >= 0) _drOrig[pr.Id] = [.. pr.Points];
        else foreach (var d in _dr!) if (_sel.Contains(d.Id) && !d.Locked && d.Pane == pr.Pane) _drOrig[d.Id] = [.. d.Points];   // całość: zaznaczone obiekty okna złapanego obiektu (inne okna mają inną skalę)
        InvalidateBase();   // przeciągane obiekty przechodzą na nakładkę: rysunek wykresu raz bez nich
    }

    private void ApplyDrag(Point p)
    {
        if (_drPress is not { } pr || SpaceOf(pr.Pane) is not { } sp) return;
        var ax = Axis;
        if (pr.Tool == DrawingTools.Comment && _drPressHandle == CommentBox && _drOrig.TryGetValue(pr.Id, out var oc))
        {
            var m = p + _drGrab;
            var np = new DrawPoint(ax.Time(IdxOfX(m.X) + _drExtraIdx), RoundTo(sp, sp.V(sp.Band.Clamp(m.Y))) + _drExtraTicks * Unit(sp));
            pr.Points = [oc[0], np];
            return;
        }
        if (_drPressHandle >= 0 && _drOrig.TryGetValue(pr.Id, out var orig0))
        {
            var h = HandleList(pr, orig0.Select(o => ToScreen(o, sp)).ToList(), sp)[_drPressHandle];
            var other = pr.Tool is DrawingTools.Line or DrawingTools.LineArrow && h.TPoint is 0 or 1 ? orig0[1 - h.TPoint] : (DrawPoint?)null;
            var np = ResolveFor(pr.Tool, p, sp, other);   // magnes także przy przeciąganiu uchwytu; punkt przycięty do okna
            if (_drExtraIdx != 0) np.T = ax.Time(ax.Index(np.T) + _drExtraIdx);
            np.P += _drExtraTicks * Unit(sp);
            var mode = pr.Def?.Select ?? DrawSelectMode.All;
            if (mode == DrawSelectMode.Y) h = h with { TPoint = -1 };
            if (mode == DrawSelectMode.X) h = h with { PPoint = -1 };
            pr.Points = DrawingGeometry.MoveHandle(pr.Tool, orig0, h, np);
            return;
        }
        var dIdx = Math.Round(IdxOfX(p.X) - IdxOfX(_drPressAt.X)) + _drExtraIdx;
        var dP = RoundTo(sp, sp.V(p.Y) - sp.V(_drPressAt.Y)) + _drExtraTicks * Unit(sp);
        foreach (var d in _dr!)
        {
            if (!_drOrig.TryGetValue(d.Id, out var orig)) continue;
            if (d.Def is { Fixed: true })
            {
                // Fixed text: przesunięcie w ułamkach okna (nie w świecach / cenie)
                var fx = (p.X - _drPressAt.X) / sp.Pw * FixedScale; var fy = (p.Y - _drPressAt.Y) / Math.Max(1, sp.Band.H);
                d.Points = orig.Select(o => new DrawPoint((long)Math.Round(Math.Clamp(o.T + fx, 0, FixedScale)), Math.Clamp(o.P + fy, 0, 1))).ToList();
                continue;
            }
            var mode = d.Def?.Select ?? DrawSelectMode.All;
            d.Points = orig.Select(o => new DrawPoint(mode == DrawSelectMode.Y ? o.T : ax.Time(ax.Index(o.T) + dIdx), mode == DrawSelectMode.X ? o.P : o.P + dP)).ToList();
        }
    }

    private void EndDrag()
    {
        _drDragging = false; _drPress = null; _drOrig.Clear();
        if (_dragChart == this) _dragChart = null;
        _drOvVer++;
        InvalidateBase();
        _drChanged?.Invoke();
        DrawingSelectionChanged?.Invoke();
    }

    /// <summary>Strzałki w trakcie przeciągania: ←/→ o jedną świecę, ↑/↓ o jeden tick (w podoknie o 1) (woła okno przed klawiszami replaya). true = obsłużone.</summary>
    internal static bool DragKey(Key key)
    {
        if (_dragChart is not { _drDragging: true } c) return false;
        switch (key)
        {
            case Key.Left: c._drExtraIdx--; break;
            case Key.Right: c._drExtraIdx++; break;
            case Key.Up: c._drExtraTicks++; break;
            case Key.Down: c._drExtraTicks--; break;
            default: return false;
        }
        c.ApplyDrag(c._drLastMouse);
        c._drOvVer++; c.UpdateOverlay(false);
        return true;
    }

    /// <summary>Delete / Esc dla rysunków. true = obsłużone.</summary>
    private bool DrKeyDown(Key key)
    {
        if (key == Key.Escape)
        {
            if (_creator.Active) { CancelTool(); return true; }
            if (_ruler is not null) { _ruler = null; _drOvVer++; UpdateOverlay(false); return true; }
            if (_sel.Count > 0) { _sel.Clear(); InvalidateBase(); DrawingSelectionChanged?.Invoke(); return true; }
            return false;
        }
        if (key == Key.Delete && _sel.Count > 0 && _dr is not null) { RemoveSelectedDrawings(); return true; }
        return false;
    }

    internal void RemoveSelectedDrawings()
    {
        if (_dr is null || _sel.Count == 0) return;
        _dr.RemoveAll(d => _sel.Contains(d.Id));
        _sel.Clear(); _drHover = (0, -1); _drOvVer++;
        InvalidateBase(); _drChanged?.Invoke(); DrawingSelectionChanged?.Invoke();
    }

    /// <summary>Zmiana stylu / blokady / ukrycia z paska obiektu albo okienka zębatka.</summary>
    internal void DrawingEdited(bool deselectHidden = true)
    {
        if (deselectHidden && _dr is not null) _sel.RemoveAll(id => _dr.FirstOrDefault(d => d.Id == id) is null or { Hidden: true });
        _drOvVer++;
        InvalidateBase(); _drChanged?.Invoke(); DrawingSelectionChanged?.Invoke();
    }

    // ───────────────────────── zrzuty i testy (te same ścieżki co mysz) ─────────────────────────
    private static MouseButtonEventArgs LeftArgs() => new(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = MouseLeftButtonDownEvent };

    /// <summary>Punkt ekranu świecy <paramref name="candle"/> (środek) na cenie <paramref name="price"/>.</summary>
    internal int IndexAt(double x) => IndexAtX(x);
    internal Point ScreenOf(int candle, double price) => new(XCenter(candle), Y(price, _fr.Lo, _fr.Hi, _fr.Ph));
    /// <summary>Punkt ekranu świecy <paramref name="candle"/> na wartości <paramref name="value"/> podokna <paramref name="pane"/> (ostatnia klatka).</summary>
    internal Point PaneScreenOf(string pane, int candle, double value) => new(XCenter(candle), SpaceOf(pane)!.Value.Y(value));
    /// <summary>Pas podokna na ekranie: (góra, wysokość, zakres wartości); null = podokna nie ma / bez skali.</summary>
    internal (double Y0, double H, double Lo, double Hi)? PaneBandOf(string pane) => SpaceOf(pane) is { } s ? (s.Band.Y0, s.Band.H, s.Band.Lo, s.Band.Hi) : null;
    /// <summary>Świeca wskaźnika podokna (magnes) — do kontroli w zrzutach.</summary>
    internal (double O, double H, double L, double C)? PaneCandleAt(string pane, int i) => PaneCandle(pane, i);
    internal string? BlockedHint => _drBlocked;
    internal bool DrawingsHiddenAll => !DrVisible;

    internal bool SimDown(Point p) => DrMouseDown(p, LeftArgs()) || VaMouseDown(p, LeftArgs());
    internal void SimMove(Point p) { _mouse = p; DrMouseMove(p); UpdateOverlay(false); }
    internal bool SimUp(Point p) { var r = DrMouseUp(p); if (IsMouseCaptured) ReleaseMouseCapture(); return r; }
    internal bool SimKey(Key k) => DrKeyDown(k);
    internal void SimRightUp() { if (_creator.Active) RightUpWhileDrawing(); }
    internal int BaseVersion => _baseVersion;
    internal double BarWidth => _barW;
    /// <summary>Uchwyt <paramref name="k"/> rysunku na ekranie (ostatnia klatka).</summary>
    internal Point HandleScreen(DrawingObject d, int k) { var sp = SpaceOf(d.Pane)!.Value; return HandlePoints(d, ScreenPts(d, sp), sp)[k]; }
    internal void SelectDrawing(int id) { _sel.Clear(); if (id != 0) _sel.Add(id); InvalidateBase(); DrawingSelectionChanged?.Invoke(); }
    /// <summary>Zaznaczenie kilku rysunków naraz (jak Ctrl+klik) — zrzuty z uchwytami wszystkich narzędzi.</summary>
    internal void SelectDrawings(IEnumerable<int> ids) { _sel.Clear(); _sel.AddRange(ids); InvalidateBase(); DrawingSelectionChanged?.Invoke(); }
    internal bool CreatorPressed => _creator.Pressed;
}
