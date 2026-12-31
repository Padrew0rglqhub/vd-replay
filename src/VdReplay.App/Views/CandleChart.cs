using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Charting;

namespace VdReplay.App.Views;

/// <summary>
/// Własny wykres świec (OnRender, bez bibliotek). Oś po indeksie świecy (luki ściśnięte), czas w strefie wykresu (MarketTime.Display),
/// zoom kółkiem z kotwicą pod kursorem, przesuw przeciąganiem, skala pionowa przeciąganiem osi ceny
/// (dwuklik = autoskala), crosshair i linijka O/H/L/C/V. Rysowane są tylko widoczne świece.
/// </summary>
public sealed partial class CandleChart : FrameworkElement
{
    private const double AxisW = 76;
    private const double TimeAxisH = 24;
    private const double VolumeFrac = 0.15;
    private const double TopPad = 0.08, BottomPad = 0.24, BottomPadNoVolume = 0.08;
    private bool ShowVolume => _ind is { Volume: true } && !IndOff(VdReplay.Core.OrderFlow.IndicatorRegistry.Volume);
    private const int DefaultVisible = 150, RightSlots = 5;
    private const double MinBarW = 0.05, MaxBarW = 60, MaxFootprintBarW = 220;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // dane
    private Candle[] _c = [];
    private int _n;               // liczba ważnych świec w _c (w replayu bufor jest większy; nic za _n nie istnieje dla wykresu)
    private ChartInterval _iv = ChartInterval.M5;
    /// <summary>Wykres świec wolumenowych/tickowych: oś = numer świecy, narzędzia po przedziałach czasu są wyłączone (etap B).</summary>
    private bool Tk => _iv.IsTickBased;
    private SessionMode _mode = SessionMode.Eth;
    private string _symbol = "";

    // widok
    private double _right;      // indeks (ułamkowy) przy prawej krawędzi pola wykresu
    private double _barW = 8;   // szerokość slotu świecy [px]
    private bool _resetPending = true;
    private bool _auto = true;
    private double _lo, _hi;    // zakres ceny w trybie ręcznym

    // mysz
    private Point? _mouse;
    private Point? _fixedFraction;   // crosshair „na sztywno” (zrzuty): ułamki pola wykresu
    private bool _panning, _scaling;
    private Point _dragStart;
    private double _dragRight, _dragLo, _dragHi;
    /// <summary>Przeciąganie zaczęte na cenach (nie w podoknie): ruch w pionie przesuwa też cenę (skala ręczna, powrót: »| albo dwuklik osi).</summary>
    private bool _panPrice;

    // narzędzia rysowania (ze wspólnej palety)
    private readonly Brush _bg, _up, _down, _upDim, _downDim, _grid, _line, _text, _soft, _muted, _label, _onAccent, _cross;
    private readonly Pen _gridPen, _linePen, _crossPen, _lastPen;
    private readonly Typeface _face;

    public CandleChart()
    {
        _bg = Res("InsetBrush"); _up = Res("AccentBrush"); _down = Res("DownBrush");
        _grid = Res("LineBrush"); _line = Res("LineStrongBrush"); _text = Res("TextBrush"); _soft = Res("TextSoftBrush");
        _muted = Res("MutedBrush"); _label = Res("ControlBrush"); _onAccent = Res("OnAccentBrush");
        _upDim = Dim(_up, 0.38); _downDim = Dim(_down, 0.38); _cross = Dim(_muted, 0.8);
        _gridPen = new Pen(_grid, 1); _gridPen.Freeze();
        _linePen = new Pen(_grid, 1); _linePen.Freeze();
        _crossPen = new Pen(_cross, 1) { DashStyle = new DashStyle([4, 4], 0) }; _crossPen.Freeze();
        _lastPen = new Pen(_muted, 1) { DashStyle = new DashStyle([2, 3], 0) }; _lastPen.Freeze();
        _face = new Typeface((FontFamily)(Application.Current?.TryFindResource("UiFont") ?? new FontFamily("Segoe UI")),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        InitCustom();
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Cross;
        InitOverlay();
        InitHeat();
        ZoneWatch.On(this, InvalidateVisual);   // separatory (klucz strefy w SeparatorCache), oś, etykiety rysunków
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    private static Brush Dim(Brush b, double opacity)
    {
        var c = b.Clone();
        c.Opacity = opacity;
        c.Freeze();
        return c;
    }

    /// <summary>Świece V/T: widok zbliżył się do lewego końca danych — poproś o starszy dzień (wywołuje UI; <see cref="OlderAvailable"/> mówi, czy jest co doczytać).</summary>
    public event Action? OlderRequested;
    public Func<bool>? OlderAvailable { get; set; }
    private bool _olderAsked;
    private long _prepSeen;
    internal void OlderFinished() { _olderAsked = false; InvalidateVisual(); }

    /// <param name="prependedTotal">Łączna liczba świec V/T dołożonych na początek przy doczytywaniu historii; przyrost od poprzedniego wywołania przesuwa widok (indeksy rosną), więc świece nie „skaczą”.</param>
    public void SetData(Candle[] candles, int count, ChartInterval iv, SessionMode mode, string symbol, bool resetView, long prependedTotal = 0)
    {
        var oldN = _n;
        var prepended = resetView ? 0 : (int)Math.Max(0, prependedTotal - _prepSeen);
        _prepSeen = prependedTotal;
        _olderAsked = false;
        _c = candles; _n = Math.Min(count, candles.Length); _iv = iv; _mode = mode; _symbol = symbol;
        if (resetView) { _sepCache.Clear(); _resetPending = true; _auto = true; if (_cvSaved is not null) { _cvSaved = null; _animActive = false; ClusterViewChanged?.Invoke(); } }
        else
        {
            if (prepended > 0)
            {
                _right += prepended; _dragRight += prepended; oldN += prepended;   // te same świece, nowe indeksy
                _sepCache.Clear(); InvalidateBase();
            }
            if (_n != oldN && _right >= oldN - 1e-6) _right += _n - oldN;   // widok przy prawej krawędzi „jedzie” za nową świecą (także w tył po cofnięciu replaya)
            ClusterFollow(oldN);
        }
        InvalidateVisual();
    }

    /// <summary>Pomiar: czas (ticki Stopwatch) przygotowania footprintu / komórek / świec+tekstu, sumowany po klatkach.</summary>
    internal static readonly long[] ProfTicks = new long[6];
    internal static int ProfFrames;
    /// <summary>Pomiar per narzędzie (ticki Stopwatch, sumowane po klatkach): indeksy = <see cref="TP"/>.</summary>
    internal static readonly long[] ToolTicks = new long[24];
    internal static int ToolFrames;
    internal static class TP
    {
        public const int FpPrepare = 0, FpDraw = 1, Side = 2, Step = 3, CustomProf = 4, Vwap = 5, PowerDetect = 6, PowerDraw = 7, TimeStats = 8, TimeHist = 9, PaneData = 10, PaneDraw = 11, Candles = 12, Total = 13, Overlay = 14, Separators = 15, Grid = 16, Volume = 17, Levels = 18, Range = 19, Marks = 20, Heatmap = 21;
        public static readonly string[] Names = ["footprint prepare", "footprint draw", "side profiles", "step profiles", "custom objects", "vwap", "power detect", "power draw", "time statistics", "time histogram", "delta/cvd data", "delta/cvd draw", "candles+grid+rest", "TOTAL", "mouse layer", "time separators", "grid+time axis", "volume", "price levels", "price range", "history marks", "order book heatmap"];
    }
    private static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
    private (long End, int Visible, double PriceSpan)? _viewReq;
    private double _followSpan;

    /// <summary>Ustawia widok: prawa krawędź na ostatniej świecy o czasie &lt;= <paramref name="endTimeSec"/>, widocznych <paramref name="visible"/> świec (zrzuty, pomiary).</summary>
    internal void SetView(long endTimeSec, int visible, double priceSpan = 0) { _viewReq = (endTimeSec, Math.Max(2, visible), priceSpan); InvalidateVisual(); }

    /// <summary>Crosshair na sztywno (zrzuty): ułamki szerokości/wysokości pola wykresu.</summary>
    public void SetFixedCrosshair(double fx, double fy) { _fixedFraction = new Point(fx, fy); InvalidateBase(); }

    /// <summary>Pomiar kosztu budowy klatki (nagrywanie rysunku) przy przesuwie o 3 świece na klatkę; zwraca ms/klatkę i liczbę widocznych świec.</summary>
    internal (double msPerFrame, int visible) BenchPan(int frames, double barW)
    {
        if (_n == 0) return (0, 0);
        var saveR = _right; var saveW = _barW; var saveAuto = _auto; var saveMouse = _mouse;
        _resetPending = false; _barW = barW; _auto = true;
        _mouse = new Point(PlotW / 2, PlotH / 2);
        var dv = new DrawingVisual();
        var visible = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var f = 0; f < frames; f++)
        {
            _right = _n * 0.5 + f * 3;
            using (var dc = dv.RenderOpen()) RecordBase(dc);
            var (a, b) = Visible(); visible = b - a + 1;
        }
        sw.Stop();
        _right = saveR; _barW = saveW; _auto = saveAuto; _mouse = saveMouse;
        return (sw.Elapsed.TotalMilliseconds / frames, visible);
    }

    /// <summary>
    /// Pomiar offscreen przewijania oddalonego wykresu: <paramref name="frames"/> klatek z przesuwem o 1% widocznych świec; zwraca ms/klatkę nagrania rysunku (wątek UI)
    /// i ms/klatkę rastrowania tego rysunku do bitmapy (programowo — przybliżenie kosztu wątku renderującego, który przy skomplikowanej geometrii też rośnie z liczbą figur).
    /// </summary>
    internal (double recordMs, double rasterMs, int visible) BenchZoomPan(int frames, double barW)
    {
        if (_n == 0) return (0, 0, 0);
        var saveR = _right; var saveW = _barW; var saveAuto = _auto; var saveMouse = _mouse;
        _resetPending = false; _barW = barW; _auto = true; _mouse = null;
        var visible = 0; double rec = 0, ras = 0;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var step = Math.Max(1, PlotW / barW / 100);
        for (var f = 0; f < frames; f++)
        {
            _right = Math.Min(_n, PlotW / barW + 10 + f * step);
            var dv = new DrawingVisual();
            var t0 = Now();
            using (var dc = dv.RenderOpen()) RecordBase(dc);
            var t1 = Now();
            rtb.Clear(); rtb.Render(dv);
            var t2 = Now();
            rec += t1 - t0; ras += t2 - t1;
            var (a, b) = Visible(); visible = b - a + 1;
        }
        _right = saveR; _barW = saveW; _auto = saveAuto; _mouse = saveMouse;
        var ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency / frames;
        return (rec * ms, ras * ms, visible);
    }

    /// <summary>Pomiar w prawdziwym oknie: przesuwa widok o <paramref name="candles"/> świec w lewo (ujemne = w prawo) i prosi o przerysowanie.</summary>
    internal void BenchPanBy(double candles)
    {
        if (_n == 0) return;
        _resetPending = false;
        _right = ChartMath.ClampRight(_right - candles, _n, PlotW, _barW);
        InvalidateVisual();
    }

    /// <summary>Pomiar w prawdziwym oknie: kursor nad wykresem (crosshair, legenda, podświetlenia) bez zmiany widoku.</summary>
    internal void BenchMouseAt(double fx, double fy)
    {
        _mouse = new Point(fx * PlotW, fy * PriceH);
        AfterMouseMoved();
    }

    /// <summary>Pomiar w prawdziwym oknie: zoom kółkiem o <paramref name="factor"/> z kotwicą na środku pola wykresu.</summary>
    internal void BenchZoomBy(double factor)
    {
        if (_n == 0) return;
        _resetPending = false;
        var maxBar = Math.Min(MaxSlot, PlotW); var minBar = Math.Max(MinBarW, PlotW / 20000.0);
        (_right, _barW) = ChartMath.ZoomAt(_right, _barW, PlotW, PlotW / 2, factor, minBar, maxBar);
        _right = ChartMath.ClampRight(_right, _n, PlotW, _barW);
        InvalidateVisual();
    }

    /// <summary>Koszt jednej klatki (nagranie rysunku bez rastrowania) w ms — pomiar płynności odtwarzania.</summary>
    internal double BenchRender()
    {
        var dv = new DrawingVisual();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (var dc = dv.RenderOpen()) RecordBase(dc);
        return sw.Elapsed.TotalMilliseconds;
    }

    // ───────────────────────── geometria ─────────────────────────
    private double PlotW => Math.Max(10, ActualWidth - AxisW);
    private double PlotH => Math.Max(10, ActualHeight - TimeAxisH);
    /// <summary>Wysokość obszaru ceny (bez podokien Delta / CVD).</summary>
    private double PriceH => Math.Max(10, PlotH - PanesTotal() - StatsH);

    /// <summary>„Do ostatniego baru”: bieżąca świeca (w replayu ostatnia do T) przy prawej krawędzi z normalnym marginesem jak przy starcie; zoom poziomy bez zmian, cena wraca do automatycznej skali (żeby świeca była w widoku).</summary>
    public void ScrollToLast()
    {
        if (_n == 0) return;
        _resetPending = false; _animActive = false; _viewReq = null;
        _right = ChartMath.RightForLast(_n, RightSlots + (int)Math.Ceiling(FlowMarginPx() / Math.Max(_barW, 1)), PlotW, _barW);
        if (_cvSaved is null) _auto = true;
        else { ref readonly var k = ref _c[_n - 1]; (_lo, _hi) = ClusterView.Center(k.Low, k.High, _hi - _lo); }   // Footprint view: skala ręczna, wyśrodkuj na ostatniej świecy
        InvalidateBase();
    }

    private void ApplyDefaultView()
    {
        _resetPending = false;
        var slots = Math.Min(_n, DefaultVisible) + RightSlots;
        var mpx = FlowMarginPx();   // Flow map: pasek przy prawej krawędzi nie zasłania ostatnich świec
        _barW = Math.Clamp((PlotW - mpx) / Math.Max(slots, 1), MinBarW, MaxBarW);
        _right = _n + RightSlots + mpx / _barW;
        _auto = true;
    }

    private double XCenter(int i) => PlotW - (_right - (i + 0.5)) * _barW;

    private int IndexAtX(double x) => (int)Math.Floor(_right - (PlotW - x) / _barW);

    private (int first, int last) Visible()
    {
        var first = (int)Math.Floor(_right - PlotW / _barW);
        var last = (int)Math.Ceiling(_right);
        return (Math.Max(first, 0), Math.Min(last, _n - 1));
    }

    private (double lo, double hi) PriceRange(int first, int last)
    {
        if (!_auto) return (_lo, _hi);
        if (_followSpan > 0 && last >= first)
        {
            var kl = _c[last]; var mid = (kl.High + kl.Low) / 2;
            return (mid - _followSpan / 2, mid + _followSpan / 2);
        }
        var mn = double.MaxValue; var mx = double.MinValue;
        for (var i = first; i <= last; i++)
        {
            ref readonly var k = ref _c[i];
            if (k.Low < mn) mn = k.Low;
            if (k.High > mx) mx = k.High;
        }
        if (mn > mx) return (0, 1);
        return ChartMath.AutoScale(mn, mx, TopPad, ShowVolume ? BottomPad : BottomPadNoVolume);
    }

    private static double Y(double price, double lo, double hi, double h) => h - (price - lo) / (hi - lo) * h;

    // ───────────────────────── rysowanie ─────────────────────────
    private long _tRenderStart;

    // Cache rysunku: wykres zapisany do DrawingGroup jest odtwarzany, dopóki klucz (widok, dane, ustawienia, hover Big trades) się nie zmieni.
    private int _baseVersion;
    private DrawingGroup? _baseDrawing;
    private ChartRenderKey? _baseKey;
    /// <summary>Pomiar/testy: ile razy rysunek wykresu zbudowano od nowa, a ile razy odtworzono z pamięci.</summary>
    internal static int BaseRecorded, BaseReused;

    /// <summary>Unieważnia rysunek wykresu (zmiana ustawień, narzędzi, danych z dysku, zaznaczenia): następna klatka zbuduje go od nowa.</summary>
    private void InvalidateBase() { _baseVersion++; InvalidateVisual(); }

    private ChartRenderKey MakeKey()
    {
        if (_n == 0) return new ChartRenderKey(_right, _barW, _auto, _lo, _hi, ActualWidth, ActualHeight, 0, 0, 0, 0, 0, 0, 0, _engine?.CursorUs ?? 0, _baseVersion, -1);
        ref readonly var k = ref _c[_n - 1];
        return new ChartRenderKey(_right, _barW, _auto, _lo, _hi, ActualWidth, ActualHeight, _n, k.Time, k.Open, k.High, k.Low, k.Close, k.Volume,
            _engine?.CursorUs ?? 0, _baseVersion, PowerHoverCandidate());
    }

    /// <summary>Pomiar bez nakładki i bez pamięci rysunku: nagranie samego wykresu.</summary>
    private void RecordBase(DrawingContext dc)
    {
        _tRenderStart = Now();
        OnRenderCore(dc);
        ToolTicks[TP.Total] += Now() - _tRenderStart; ToolFrames++;
    }

    protected override void OnRender(DrawingContext dc)
    {
        _tRenderStart = Now();
        var key = MakeKey();
        var stable = !_resetPending && _viewReq is null && !_animActive;
        if (stable && _baseDrawing is not null && !ChartRenderKey.Invalidated(_baseKey, key))
        {
            dc.DrawDrawing(_baseDrawing); BaseReused++;
        }
        else
        {
            var g = new DrawingGroup();
            using (var gc = g.Open()) OnRenderCore(gc);
            _baseDrawing = g; _baseKey = MakeKey(); BaseRecorded++;
            dc.DrawDrawing(g);
        }
        UpdateOverlay(true);
        DrawTrading();
        NotifySelectionMoved();
        ToolTicks[TP.Total] += Now() - _tRenderStart; ToolFrames++;
    }

    private Rect? _selBoundsSent;
    /// <summary>Po przerysowaniu: zaznaczony rysunek zmienił miejsce na ekranie (przesuw, zoom, replay) — pływający pasek idzie za nim (po klatce, bez układu w trakcie rysowania).</summary>
    private void NotifySelectionMoved()
    {
        // rysunki podokna, które zniknęło (wskaźnik usunięty / ukryty okiem), wypadają z zaznaczenia — wracają razem z podoknem, ale niezaznaczone
        if (_sel.Count > 0 && _dr is not null) _sel.RemoveAll(id => _dr.FirstOrDefault(d => d.Id == id) is { } d && !PaneShown(d.Pane));
        var b = _sel.Count > 0 ? SelectionBounds() : null;
        if (Nullable.Equals(b, _selBoundsSent)) return;
        _selBoundsSent = b;
        Dispatcher.BeginInvoke(() => DrawingSelectionChanged?.Invoke(), System.Windows.Threading.DispatcherPriority.Render);
    }

    private void OnRenderCore(DrawingContext dc)
    {
        _frOk = false; _frameNo++; _panesDrawnN = 0;
        var w = ActualWidth; var h = ActualHeight;
        if (w < 40 || h < 40) return;
        dc.DrawRectangle(_bg, null, new Rect(0, 0, w, h));
        if (_n == 0) return;
        if (_viewReq is { } vr)
        {
            _viewReq = null; _resetPending = false; _auto = true;
            int lo2 = 0, hi2 = _n;
            while (lo2 < hi2) { var mid = (lo2 + hi2) >>> 1; if (_c[mid].Time <= vr.End) lo2 = mid + 1; else hi2 = mid; }
            _barW = Math.Clamp(PlotW / (vr.Visible + 1.5), MinBarW, MaxSlot);
            _right = Math.Max(lo2, 1) + 0.2 + FlowMarginPx() / _barW;
            _followSpan = vr.PriceSpan;   // > 0: zakres pionowy o zadanej rozpiętości (pkt) wokół ostatniej świecy widoku (przybliżenie komórek footprintu)
        }
        StepAnim();
        if (_resetPending) ApplyDefaultView();
        _right = ChartMath.ClampRight(_right, _n, PlotW, _barW);

        var pw = PlotW; var th = PlotH; var ph = PriceH;
        var (first, last) = Visible();
        if (last < first) return;
        if (Tk && !_olderAsked && _right - PlotW / _barW < Math.Max(40, PlotW / _barW) && OlderAvailable?.Invoke() == true)
        {
            _olderAsked = true;   // do końca danych po lewej mniej niż ekran: doczytaj starszy dzień (nie w trakcie rysowania)
            Dispatcher.BeginInvoke(() => OlderRequested?.Invoke(), System.Windows.Threading.DispatcherPriority.Background);
        }
        var tR = Now();
        var (lo, hi) = PriceRange(first, last);
        ToolTicks[TP.Range] += Now() - tR;

        _fr = new Frame(pw, ph, th, lo, hi, first, last); _frOk = true;
        var tHm = Now();
        DrawHeatmap(dc, pw, ph, lo, hi, first, last);   // księga L2 pod wszystkim (siatka i świece na wierzchu)
        ToolTicks[TP.Heatmap] += Now() - tHm;
        var tG = Now();
        DrawGrid(dc, pw, ph, th, lo, hi, first, last);
        var tS = Now();
        DrawTimeSeparators(dc, pw, th, first, last);
        DrawNewsMarkers(dc, pw, th, first, last);
        ToolTicks[TP.Grid] += tS - tG; ToolTicks[TP.Separators] += Now() - tS;
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var fp = PrepareFootprint(first, last, lo, hi, pw, ph);
        _paneFp = fp;   // podokna rysują słupki tej samej szerokości co świece (też przy komórkach footprintu)
        var t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        ToolTicks[TP.FpPrepare] += t1 - t0;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, pw, ph)));   // świece i komórki nie wchodzą na oś ceny
        var tH = Now();
        if (_va?.TimeHist is { Enabled: true } tHist) DrawTimeHistogram(dc, tHist, pw, ph, first, last);
        else if (ShowVolume && (fp is null || fp.T < 0.5)) { var tV = Now(); DrawVolume(dc, pw, ph, first, last); ToolTicks[TP.Volume] += Now() - tV; }
        ToolTicks[TP.TimeHist] += Now() - tH;
        var tFb = Now();
        if (fp is not null) DrawFootprintBack(dc, fp, pw, ph, lo, hi, first, last);
        ToolTicks[TP.FpDraw] += Now() - tFb;
        var tVa = System.Diagnostics.Stopwatch.GetTimestamp();
        DrawVaBack(dc, pw, ph, lo, hi, first, last);
        ProfTicks[3] += System.Diagnostics.Stopwatch.GetTimestamp() - tVa;
        if (_opt is { LevelsToBackground: true }) DrawPriceLevels(dc, pw, ph, lo, hi, labels: false);
        var t2 = System.Diagnostics.Stopwatch.GetTimestamp();
        var tC = Now();
        DrawCandles(dc, pw, ph, lo, hi, first, last, fp);
        ToolTicks[TP.Candles] += Now() - tC;
        var tFf = Now();
        if (fp is not null) DrawFootprintFront(dc, fp, pw, ph, lo, hi);
        ToolTicks[TP.FpDraw] += Now() - tFf;
        DrawVaFront(dc, pw, ph, lo, hi, first, last);
        var tL = Now();
        if (_opt is not null) DrawPriceLevels(dc, pw, ph, lo, hi, lines: !_opt.LevelsToBackground);
        ToolTicks[TP.Levels] += Now() - tL;
        DrawCustomMain(dc, pw, ph, lo, hi, first, last);
        DrawDrawings(dc, MainSpace);
        dc.Pop();
        DrawDrawingAxisTags(dc, MainSpace, th);
        var t3 = System.Diagnostics.Stopwatch.GetTimestamp();
        ProfTicks[0] += t1 - t0; ProfTicks[1] += t2 - t1; ProfTicks[2] += t3 - t2; ProfFrames++;
        DrawLastPrice(dc, pw, ph, lo, hi);
        DrawHeatNote(dc, ph);
        var tSt = System.Diagnostics.Stopwatch.GetTimestamp();
        DrawTimeStats(dc, pw, ph, first, last);
        ToolTicks[TP.TimeStats] += System.Diagnostics.Stopwatch.GetTimestamp() - tSt;
        ProfTicks[4] += System.Diagnostics.Stopwatch.GetTimestamp() - tSt;
        DrawVwapMarkers(dc, pw, ph, lo, hi, last);
        DrawClock(dc, pw, ph);

        // ramki osi
        dc.DrawLine(_linePen, new Point(pw + 0.5, 0), new Point(pw + 0.5, th));
        dc.DrawLine(_linePen, new Point(0, th + 0.5), new Point(w, th + 0.5));
        if (HasPanes) DrawPanes(dc, pw, ph, th, first, last, null);
        var tM = Now();
        DrawHistoryMarks(dc, pw, ph, th, first, last);
        ToolTicks[TP.Marks] += Now() - tM;
        // crosshair, etykiety pod kursorem, legenda i dymek Big trades rysuje osobna warstwa (CandleChart.Overlay.cs)
    }

    private void DrawGrid(DrawingContext dc, double pw, double ph, double th, double lo, double hi, int first, int last)
    {
        _gridPrice.Clear(); _gridTime.Clear();
        // poziome + etykiety ceny
        var decimals = Decimals(hi - lo);
        var yLast = Math.Floor(Math.Clamp(Y(_c[_n - 1].Close, lo, hi, ph), 0, ph - 1)) + 0.5;
        foreach (var p in ChartMath.PriceTicks(lo, hi, Math.Max(3, (int)(ph / 52))))
        {
            var y = Math.Floor(Y(p, lo, hi, ph)) + 0.5;
            if (y < 1 || y > ph - 1) continue;
            dc.DrawLine(_gridPen, new Point(0, y), new Point(pw, y));
            if (y < 9 || y > ph - 8 || Math.Abs(y - yLast) < 12) continue; // bez etykiety pod etykietą ostatniej ceny / na krawędzi
            var t = Txt(p.ToString("N" + decimals, Inv).Replace(',', ' '), 11, _muted);
            dc.DrawText(t, new Point(pw + 8, y - t.Height / 2));
            _gridPrice.Add((y, new Rect(pw + 8, y - t.Height / 2, t.Width, t.Height)));
        }
        // pionowe + etykiety czasu (strefa wykresu)
        var step = ChartMath.TimeLabelStep(_barW, 92);
        var from = Math.Max(first / step * step, 0);
        DateTime? prev = from - step >= 0 ? Stamp(from - step) : null;
        for (var i = from; i <= last; i += step)
        {
            if (i < first) { prev = Stamp(i); continue; }
            var x = Math.Floor(XCenter(i)) + 0.5;
            if (x < 30 || x > pw - 30) { prev = Stamp(i); continue; }
            var cur = Stamp(i);
            dc.DrawLine(_gridPen, new Point(x, 0), new Point(x, th));
            var t = Txt(AxisLabel(cur, prev), 11, _muted);
            dc.DrawText(t, new Point(x - t.Width / 2, th + 5));
            _gridTime.Add((x, new Rect(x - t.Width / 2, th + 5, t.Width, t.Height)));
            prev = cur;
        }
    }

    private DateTime Stamp(int i) => _iv.IsDays
        ? Aggregator.TradingDate(_c[i].Time, _mode)
        : MarketTime.ToDisplay(_c[i].Time);

    private string AxisLabel(DateTime cur, DateTime? prev)
    {
        if (VdReplay.Core.Replay.BlindDates.On)   // blind mode: zamiast daty dzień tygodnia, godziny bez zmian
            return !_iv.IsDays && prev is { } bq && bq.Date == cur.Date ? cur.ToString("HH:mm", Inv) : cur.ToString("ddd", Inv);
        if (_iv.IsDays)
            return prev is { } p && p.Year == cur.Year ? cur.ToString("dd.MM", Inv) : cur.ToString("dd.MM.yy", Inv);
        if (prev is { } q && q.Date == cur.Date) return Tk && (cur - q).TotalSeconds < 60 ? cur.ToString("HH:mm:ss", Inv) : cur.ToString("HH:mm", Inv);
        return cur.ToString("dd.MM", Inv);
    }

    /// <summary>Kolumny pikseli oddalonego wykresu (świeca &lt; 2 px): wspólne dla świec i wolumenu jednej klatki.</summary>
    private readonly List<PixelColumn> _cols = [];
    private int _frameNo, _colsFrame = -1;
    private const double ColumnModeBarW = 2;

    private List<PixelColumn> Columns(int first, int last, double pw)
    {
        if (_colsFrame != _frameNo) { PixelColumns.Aggregate(_c, first, last, _right, _barW, pw, _cols); _colsFrame = _frameNo; }   // raz na klatkę (świece i wolumen)
        return _cols;
    }

    private void DrawVolume(DrawingContext dc, double pw, double ph, int first, int last)
    {
        long vmax = 1;
        for (var i = first; i <= last; i++) if (_c[i].Volume > vmax) vmax = _c[i].Volume;
        var maxH = ph * VolumeFrac;
        if (_barW < BitmapCandleBarW && !VectorCandlesOnly) { DrawVolumeBitmap(dc, pw, ph, first, last, vmax, maxH); return; }
        var up = new StreamGeometry(); var dn = new StreamGeometry();
        using (var cu = up.Open()) using (var cd = dn.Open())
        {
            if (_barW < ColumnModeBarW)
            {
                // oddalenie: jeden słupek (najwyższy wolumen) na kolumnę pikseli zamiast słupka na świecę
                foreach (var col in Columns(first, last, pw))
                {
                    if (col.MaxVolume <= 0) continue;
                    var bh = Math.Max(1, col.MaxVolume / (double)vmax * maxH);
                    var ctx = col.Up ? cu : cd;
                    ctx.BeginFigure(new Point(col.Col, ph), true, true);
                    ctx.LineTo(new Point(col.Col, ph - bh), false, false);
                    ctx.LineTo(new Point(col.Col + 1, ph - bh), false, false);
                    ctx.LineTo(new Point(col.Col + 1, ph), false, false);
                }
            }
            else
            {
                var bw = Math.Max(1, Math.Round(_barW * 0.7));
                for (var i = first; i <= last; i++)
                {
                    ref readonly var k = ref _c[i];
                    if (k.Volume <= 0) continue;
                    var bh = Math.Max(1, k.Volume / (double)vmax * maxH);
                    var x = Math.Round(XCenter(i) - bw / 2);
                    var ctx = k.Close >= k.Open ? cu : cd;
                    ctx.BeginFigure(new Point(x, ph), true, true);
                    ctx.LineTo(new Point(x, ph - bh), false, false);
                    ctx.LineTo(new Point(x + bw, ph - bh), false, false);
                    ctx.LineTo(new Point(x + bw, ph), false, false);
                }
            }
        }
        up.Freeze(); dn.Freeze();
        dc.DrawGeometry(IndBrush("volume.up", "AccentBrush", 0.38), null, up);
        dc.DrawGeometry(IndBrush("volume.down", "DownBrush", 0.38), null, dn);
    }

    private void DrawCandles(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last, FpFrame? fp = null)
    {
        if (fp is null && _barW < BitmapCandleBarW && !VectorCandlesOnly && DrawCandlesBitmap(dc, pw, ph, lo, hi, first, last)) return;
        var wickUp = new StreamGeometry(); var wickDn = new StreamGeometry();
        var bodyUp = new StreamGeometry(); var bodyDn = new StreamGeometry();
        // obramowanie: kontur 1 px wewnątrz korpusu; korpus węższy/niższy niż 3 px = cały wypełniony kolorem obramowania
        var brdUp = new StreamGeometry(); var brdDn = new StreamGeometry(); var brdSmUp = new StreamGeometry(); var brdSmDn = new StreamGeometry();
        var cs = _opt?.Candles ?? DefaultCandles;
        using (var wu = wickUp.Open()) using (var wd = wickDn.Open()) using (var bu = bodyUp.Open()) using (var bd = bodyDn.Open())
        using (var ru = brdUp.Open()) using (var rd = brdDn.Open()) using (var su = brdSmUp.Open()) using (var sd = brdSmDn.Open())
        {
            if (_barW < ColumnModeBarW)
            {
                // tryb kolumnowy: kilka świec na jeden piksel — jedna kreska high-low na kolumnę (kolor: close ostatniej vs open pierwszej)
                // kreska jako wypełniony prostokąt 1 px (wypełnienie prostokątów renderuje się taniej niż poszerzanie pióra dla ~2 tys. kresek)
                foreach (var col in Columns(first, last, pw))
                {
                    var ctx = col.Up ? bu : bd;
                    var top = Math.Floor(Y(col.High, lo, hi, ph)); var bot = Math.Max(Math.Floor(Y(col.Low, lo, hi, ph)) + 1, top + 1);
                    ctx.BeginFigure(new Point(col.Col, top), true, true);
                    ctx.LineTo(new Point(col.Col + 1, top), false, false);
                    ctx.LineTo(new Point(col.Col + 1, bot), false, false);
                    ctx.LineTo(new Point(col.Col, bot), false, false);
                }
            }
            else
            {
                var bwPlain = Math.Max(1, Math.Round(_barW * 0.7));
                if (bwPlain > 2 && (bwPlain % 2 == 0)) bwPlain -= 1; // nieparzysta szerokość = knot dokładnie pośrodku
                for (var i = first; i <= last; i++)
                {
                    ref readonly var k = ref _c[i];
                    var upC = k.Close >= k.Open;
                    var cx = Math.Floor(XCenter(i)) + 0.5;
                    var bw = bwPlain;
                    if (fp is not null && fp.Has(i))
                    {
                        // świeca przechodzi płynnie z zwykłej (środek slotu, 70%) do węższej obok komórek
                        var bwFp = FpBarWidth(); var cxFp = Math.Floor(FpCandleCenter(i, bwFp)) + 0.5;
                        var tt = Math.Min(1, fp.T * 1.6);   // świeca dochodzi do wąskiej wersji szybciej niż komórki — nie zasłania ich w przejściu
                        bw = Math.Round(bwPlain + (bwFp - bwPlain) * tt); if (bw > 2 && bw % 2 == 0) bw -= 1; bw = Math.Max(1, bw);
                        cx = Math.Floor(cx + (cxFp - cx) * tt) + 0.5;
                    }
                    var wctx = upC ? wu : wd;
                    wctx.BeginFigure(new Point(cx, Y(k.High, lo, hi, ph)), false, false);
                    wctx.LineTo(new Point(cx, Y(k.Low, lo, hi, ph) + 1), true, false);

                    var yo = Y(k.Open, lo, hi, ph); var yc = Y(k.Close, lo, hi, ph);
                    var top = Math.Floor(Math.Min(yo, yc)); var bot = Math.Max(Math.Floor(Math.Max(yo, yc)), top + 1);
                    var left = Math.Floor(cx - bw / 2 + 0.5);
                    if (bw <= 1)
                    {
                        // sam knot; przy wyłączonym knocie świeca = kreska 1 px w kolorze korpusu
                        if (!cs.Wick) AddRect(upC ? bu : bd, cx - 0.5, Math.Floor(Y(k.High, lo, hi, ph)), 1, Math.Max(1, Math.Floor(Y(k.Low, lo, hi, ph)) + 1 - Math.Floor(Y(k.High, lo, hi, ph))));
                        continue;
                    }
                    var h = bot - top;
                    if (cs.Body) AddRect(upC ? bu : bd, left, top, bw, h);
                    if (cs.Borders)
                    {
                        if (bw >= 3 && h >= 3) AddRect(upC ? ru : rd, left + 0.5, top + 0.5, bw - 1, h - 1);
                        else AddRect(upC ? su : sd, left, top, bw, h);
                    }
                }
            }
        }
        wickUp.Freeze(); wickDn.Freeze(); bodyUp.Freeze(); bodyDn.Freeze(); brdUp.Freeze(); brdDn.Freeze(); brdSmUp.Freeze(); brdSmDn.Freeze();
        Brush B(string? hex, string key) => OptBrush(hex, key);
        if (cs.Wick || _barW < ColumnModeBarW)
        {
            dc.DrawGeometry(null, OptPen(B(cs.UpWick, "CandleUpWickBrush"), LineKind.Solid, 1), wickUp);
            dc.DrawGeometry(null, OptPen(B(cs.DownWick, "CandleDownWickBrush"), LineKind.Solid, 1), wickDn);
        }
        dc.DrawGeometry(B(cs.UpBody, "CandleUpBodyBrush"), null, bodyUp);
        dc.DrawGeometry(B(cs.DownBody, "CandleDownBodyBrush"), null, bodyDn);
        if (cs.Borders)
        {
            var bu2 = B(cs.UpBorder, "CandleUpBorderBrush"); var bd2 = B(cs.DownBorder, "CandleDownBorderBrush");
            dc.DrawGeometry(null, OptPen(bu2, LineKind.Solid, 1), brdUp);
            dc.DrawGeometry(null, OptPen(bd2, LineKind.Solid, 1), brdDn);
            dc.DrawGeometry(bu2, null, brdSmUp);
            dc.DrawGeometry(bd2, null, brdSmDn);
        }
    }

    private static readonly VdReplay.Core.Charting.CandleStyle DefaultCandles = new();
    /// <summary>Pomiar: VDR_VECTORCANDLES=1 wyłącza bitmapę świec (porównanie z figurami).</summary>
    private static readonly bool VectorCandlesOnly = Environment.GetEnvironmentVariable("VDR_VECTORCANDLES") == "1";

    private static void AddRect(StreamGeometryContext g, double x, double y, double w, double h)
    {
        g.BeginFigure(new Point(x, y), true, true);
        g.LineTo(new Point(x + w, y), true, false);
        g.LineTo(new Point(x + w, y + h), true, false);
        g.LineTo(new Point(x, y + h), true, false);
    }

    private static Pen NewPen(Brush b) { var p = new Pen(b, 1); p.Freeze(); return p; }

    private void DrawLastPrice(DrawingContext dc, double pw, double ph, double lo, double hi)
    {
        ref readonly var k = ref _c[_n - 1];
        var y = Math.Floor(Math.Clamp(Y(k.Close, lo, hi, ph), 0, ph - 1)) + 0.5;
        dc.DrawLine(_lastPen, new Point(0, y), new Point(pw, y));
        DrawLastPriceTag(dc, pw, ph, lo, hi);
    }

    private void DrawLastPriceTag(DrawingContext dc, double pw, double ph, double lo, double hi)
    {
        ref readonly var k = ref _c[_n - 1];
        var y = Math.Floor(Math.Clamp(Y(k.Close, lo, hi, ph), 0, ph - 1)) + 0.5;
        var brush = k.Close >= k.Open ? _up : _down;
        var t = Txt(k.Close.ToString("N" + Decimals(hi - lo), Inv).Replace(',', ' '), 11, k.Close >= k.Open ? _onAccent : _text, bold: true);
        dc.DrawRectangle(brush, null, new Rect(pw + 1, y - 9, AxisW - 1, 18));
        dc.DrawText(t, new Point(pw + 8, y - t.Height / 2));
        if (_opt is { CandleCountdown: true } && CountdownText() is { } cd)
        {
            // pod ceną; przy dolnej krawędzi nad nią, żeby nie wejść w oś czasu
            var cy = y + 9 + 16 > ph ? y - 9 - 16 : y + 9;
            var ct = Txt(cd, 10, k.Close >= k.Open ? _onAccent : _text);
            dc.DrawRectangle(brush, null, new Rect(pw + 1, cy, AxisW - 1, 16));
            dc.DrawText(ct, new Point(pw + 8, cy + (16 - ct.Height) / 2));
        }
    }

    private long _ckSec = long.MinValue;
    private string? _ckText, _ckZone;
    private bool _ckH24;

    /// <summary>Zegar replayu w rogu wykresu (tło i kolory jak legenda); napis liczony raz na sekundę replayu, zmianę strefy/formatu łapie klucz.</summary>
    private void DrawClock(DrawingContext dc, double pw, double ph)
    {
        if (_opt?.Clock is not { Enabled: true } s || _engine is not { Initialized: true } en) return;
        var sec = en.CursorUs / 1_000_000;
        var zone = MarketTime.Display.Id;
        if (sec != _ckSec || _ckText is null || _ckH24 != s.Hour24 || _ckZone != zone) { _ckSec = sec; _ckH24 = s.Hour24; _ckZone = zone; _ckText = ChartClock.Format(sec, MarketTime.Display, s.Hour24); }
        var t = Txt(_ckText, s.FontSize, _soft);
        double w = t.Width + 14, h = t.Height + 6;
        const double m = 6;
        // lewy górny róg leży pod legendą (OHLC + wskaźniki), nie na niej
        var legendBottom = 48.0;
        foreach (var r in _lgRows) legendBottom = Math.Max(legendBottom, r.Row.Bottom + 4);
        var x = s.Corner is ClockCorner.TopLeft or ClockCorner.BottomLeft ? m : pw - w - m;
        var y = s.Corner switch { ClockCorner.TopLeft => legendBottom, ClockCorner.TopRight => m, _ => ph - h - m };
        if (y < 0 || x < 0 || y + h > ph) return;   // za mały wykres
        _legendBack ??= Dim(_bg, 0.9);
        dc.DrawRectangle(_legendBack, null, new Rect(x, y, w, h));
        dc.DrawText(t, new Point(x + 7, y + 3));
    }

    private CandleLocator? _cdLoc;
    private (ChartInterval Iv, SessionMode Mode, Instrument Inst) _cdKey;
    private long _cdCursorSec = long.MinValue;
    private string? _cdText;

    /// <summary>Czas do końca bieżącej świecy wg czasu replayu; napis liczony tylko, gdy zmieni się sekunda replayu, interwał, tryb albo instrument.</summary>
    private string? CountdownText()
    {
        if (_engine is not { Initialized: true } en || _inst is null) return null;
        if (Tk) return en.TickCandles is { } tc ? CandleCountdown.FormatLeft(tc.Remaining) : null;   // V/T: ile brakuje do zamknięcia świecy
        var sec = en.CursorUs / 1_000_000;
        var key = (_iv, _mode, _inst);
        if (_cdLoc is null || _cdKey != key) { _cdLoc = new CandleLocator(_iv, _mode, _inst); _cdKey = key; _cdCursorSec = long.MinValue; }
        if (sec != _cdCursorSec)
        {
            _cdCursorSec = sec;
            _cdText = CandleCountdown.Remaining(_cdLoc, sec) is { } r ? CandleCountdown.Format(r, _iv) : null;
        }
        return _cdText;
    }

    private void DrawLegend(DrawingContext dc, int idx)
    {
        var head = Txt($"{_symbol} · {_iv.Label} · {(_mode == SessionMode.Rth ? "RTH" : "ETH")}", 12, _soft, bold: true);
        ref readonly var k = ref _c[Math.Clamp(idx, 0, _n - 1)];
        var d = k.High - k.Low > 0 ? Math.Min(Decimals((k.High - k.Low) * 4), 3) : 2;
        d = Math.Max(d, 2);
        var parts = new (string cap, string val)[]
        {
            ("O", Fmt(k.Open, d)), ("H", Fmt(k.High, d)), ("L", Fmt(k.Low, d)), ("C", Fmt(k.Close, d)),
            ("V", k.Volume.ToString("N0", Inv).Replace(',', ' ')),
        };
        var x = 10.0; var y = 8 + head.Height + 3;
        var valBrush = k.Close >= k.Open ? _up : _soft;
        _legendTexts.Clear();
        foreach (var (cap, val) in parts)
        {
            var ct = Txt(cap, 11, _muted);
            _legendTexts.Add((ct, x)); x += ct.WidthIncludingTrailingWhitespace + 3;
            var vt = Txt(val, 11, cap == "V" ? _soft : valBrush);
            _legendTexts.Add((vt, x)); x += vt.Width + 12;
        }
        foreach (var (name, key, _, r) in _vwapFrame)
        {
            var v = r.At(Math.Clamp(idx, 0, _n - 1));
            if (double.IsNaN(v)) continue;
            var vt = Txt($"{name}: {Fmt(v, 2)}", 11, VaBrush(key, 1));
            _legendTexts.Add((vt, x)); x += vt.Width + 12;
        }
        // podkład pod legendą: linie VWAP/profile przechodzące górą nie przekreślają tekstu
        _legendBack ??= Dim(_bg, 0.9);
        dc.DrawRectangle(_legendBack, null, new Rect(4, 5, Math.Max(head.Width + 12, x - 4), y + head.Height - 1));
        dc.DrawText(head, new Point(10, 8));
        foreach (var (t, tx) in _legendTexts) dc.DrawText(t, new Point(tx, y));
        DrawMainIndicators(dc, idx, y + head.Height + 1);
    }

    private Brush? _legendBack;
    private readonly List<(FormattedText T, double X)> _legendTexts = [];

    private static string Fmt(double v, int d) => v.ToString("N" + d, Inv).Replace(',', ' ');

    private static int Decimals(double range) => range < 0.5 ? 3 : 2;

    private readonly Dictionary<(string, double, Brush, bool), FormattedText> _txtCache = [];
    private Typeface? _faceBold;

    /// <summary>Tekst z pamięci podręcznej: ta sama (treść, rozmiar, pędzel, pogrubienie) to ten sam obiekt (limit 1500, potem czyszczenie).</summary>
    private FormattedText Txt(string s, double size, Brush brush, bool bold = false)
    {
        var k = (s, size, brush, bold);
        if (_txtCache.TryGetValue(k, out var t)) return t;
        if (_txtCache.Count >= 1500) _txtCache.Clear();
        _faceBold ??= new Typeface(_face.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        return _txtCache[k] = new FormattedText(s, Inv, FlowDirection.LeftToRight, bold ? _faceBold : _face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    // ───────────────────────── mysz ─────────────────────────
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_n == 0) return;
        StopAnimKeepState();
        var ax = Math.Clamp(e.GetPosition(this).X, 0, PlotW);
        var factor = Math.Pow(1.18, e.Delta / 120.0);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // Ctrl + kółko: skala pionowa wokół kursora (do przybliżenia komórek footprintu bez zmiany liczby świec)
            var (first, last) = Visible();
            if (last < first) return;
            var (l0, h0) = PriceRange(first, last);
            var py = Math.Clamp(e.GetPosition(this).Y, 0, PriceH);
            var anchor = l0 + (PriceH - py) / PriceH * (h0 - l0);
            var span = (h0 - l0) / factor;
            var fracAbove = (h0 - anchor) / (h0 - l0);
            _hi = anchor + span * fracAbove; _lo = _hi - span; _auto = false;
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        var maxBar = Math.Min(MaxSlot, PlotW); // nie bardziej niż jedna świeca na całą szerokość
        var minBar = Math.Max(MinBarW, PlotW / 20000.0); // widoczne najwyżej 20 000 świec
        (_right, _barW) = ChartMath.ZoomAt(_right, _barW, PlotW, ax, factor, minBar, maxBar);
        _right = ChartMath.ClampRight(_right, _n, PlotW, _barW);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_n == 0) return;
        StopAnimKeepState();
        var p = e.GetPosition(this);
        if (LegendMouseDown(p, e)) { e.Handled = true; return; }
        if (TradeMouseDown(p, e)) { e.Handled = true; return; }
        if (DrMouseDown(p, e)) { e.Handled = true; return; }
        if (FlowMouseDown(p)) { e.Handled = true; return; }
        if (VaMouseDown(p, e)) { e.Handled = true; return; }
        if (StatsEdgeAt(p)) { _statResizing = true; _statResizeStartY = p.Y; _statResizeStartRow = StatRowH; CaptureMouse(); e.Handled = true; return; }
        var div = DividerAt(p);
        if (div >= 0) { _resizing = div; _resizeStartY = p.Y; _resizeStartH = PaneHeight(div); CaptureMouse(); e.Handled = true; return; }
        // oś podokna: przeciąganie = własna skala podokna, dwuklik = autoskala
        if (p.X >= PlotW && PaneAt(p.Y) is var pk and >= 0)
        {
            if (e.ClickCount == 2) { if (_panesDrawn[pk] is { } rid) _paneManual.Remove(rid); InvalidateBase(); e.Handled = true; return; }
            if (_paneRange[pk].Hi > _paneRange[pk].Lo && _paneOk[pk])
            {
                (_paneDragLo, _paneDragHi) = _paneRange[pk];
                _paneScaling = pk; _dragStart = p; CaptureMouse(); e.Handled = true; return;
            }
            return;
        }
        if (p.X >= PlotW && p.Y <= PriceH)
        {
            if (e.ClickCount == 2) { _auto = true; InvalidateVisual(); return; }
            var (first, last) = Visible();
            if (last < first) return;
            (_dragLo, _dragHi) = PriceRange(first, last);
            _scaling = true;
        }
        else if (p.X < PlotW && p.Y <= PlotH)
        {
            _panning = true;
            _dragRight = _right;
            _panPrice = false;
            _panPane = -1;
            if (p.Y > PriceH && PaneAt(p.Y) is var pp and >= 0 && _paneOk[pp] && _paneRange[pp].Hi > _paneRange[pp].Lo)
            { _panPane = pp; (_paneDragLo, _paneDragHi) = _paneRange[pp]; }
            if (p.Y <= PriceH)
            {
                var (f, l) = Visible();
                if (l >= f) { (_dragLo, _dragHi) = PriceRange(f, l); _panPrice = true; }
            }
        }
        else return;
        _dragStart = p;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        _mouse = p;
        if (_fixedFraction is not null) _fixedFraction = null;
        if (!_statResizing && !_panning && !_scaling && _resizing < 0 && _dragEdge < 0 && LegendMouseMove(p)) { AfterMouseMoved(); return; }
        if (!_statResizing && _resizing < 0 && _dragEdge < 0 && TradeMouseMove(p)) { AfterMouseMoved(); return; }
        if (!_statResizing && !_panning && !_scaling && _resizing < 0 && _dragEdge < 0 && DrMouseMove(p)) { AfterMouseMoved(); return; }
        if (VaMouseMove(p)) { if (_dragEdge >= 0) InvalidateBase(); else AfterMouseMoved(); return; }
        if (_statResizing) { ResizeStats(p.Y); return; }
        if (_resizing >= 0) { ResizePane(_resizing, _resizeStartH + (_resizeStartY - p.Y)); InvalidateBase(); return; }
        if (_paneScaling >= 0)
        {
            if (_panesDrawn[_paneScaling] is { } sid) _paneManual[sid] = ChartMath.ScaleRange(_paneDragLo, _paneDragHi, p.Y - _dragStart.Y);
            Cursor = Cursors.SizeNS; InvalidateBase(); return;
        }
        if (_panning && _panPane >= 0 && _panesDrawn[_panPane] is { } ppid)
        {
            // pion w podoknie: tylko gdy skala podokna już ręczna — przewijanie w poziomie (z drżeniem ręki) nie wyłącza autoskali po widocznych świecach
            var pdy = p.Y - _dragStart.Y;
            if (_paneManual.ContainsKey(ppid))
            {
                var per = (_paneDragHi - _paneDragLo) / Math.Max(1, _paneGeo[_panPane].H);
                _paneManual[ppid] = (_paneDragLo + pdy * per, _paneDragHi + pdy * per);
            }
        }
        if (_panning)
        {
            _right = ChartMath.ClampRight(_dragRight - (p.X - _dragStart.X) / _barW, _n, PlotW, _barW);
            // pion: dopiero po wyraźnym ruchu (>6 px) albo gdy skala już ręczna — zwykłe przewijanie w poziomie nie gubi autoskali
            var dy = p.Y - _dragStart.Y;
            if (_panPrice && (!_auto || Math.Abs(dy) > 6))
            {
                var per = (_dragHi - _dragLo) / PriceH;
                _lo = _dragLo + dy * per; _hi = _dragHi + dy * per;
                _auto = false;
            }
        }
        else if (_scaling)
        {
            (_lo, _hi) = ChartMath.ScaleRange(_dragLo, _dragHi, p.Y - _dragStart.Y);
            _auto = false;
        }
        Cursor = DividerAt(p) >= 0 || StatsEdgeAt(p) ? Cursors.SizeNS : p.X >= PlotW && (p.Y <= PriceH || PaneAt(p.Y) >= 0) ? Cursors.SizeNS : Cursors.Cross;
        if (_panning || _scaling) InvalidateBase(); else AfterMouseMoved();   // sam ruch kursora przerysowuje tylko warstwę nakładki
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (LegendMouseUp(e.GetPosition(this))) { e.Handled = true; return; }
        if (_statResizing) { _statResizing = false; ReleaseMouseCapture(); _vaChanged?.Invoke(); e.Handled = true; return; }
        if (TradeMouseUp()) { ReleaseMouseCapture(); e.Handled = true; return; }
        if (DrMouseUp(e.GetPosition(this))) { ReleaseMouseCapture(); e.Handled = true; return; }
        if (VaMouseUp()) { ReleaseMouseCapture(); return; }
        if (_resizing >= 0) { _resizing = -1; _paneResized?.Invoke(); }
        var picked = _panning && BarSelectUp(e.GetPosition(this));
        _panning = _scaling = false;
        _paneScaling = _panPane = -1;
        ReleaseMouseCapture();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_panning || _scaling || _resizing >= 0 || _statResizing || _paneScaling >= 0) return;
        _mouse = null;
        _lgHover = (null, -1);
        _drHover = (0, -1); _drOvVer++;
        AfterMouseMoved();
    }
}
