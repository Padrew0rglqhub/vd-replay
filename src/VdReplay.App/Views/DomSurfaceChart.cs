using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Depth;

namespace VdReplay.App.Views;

/// <summary>
/// Wykres DOM Surface: heatmapa księgi w czasie (kolumna = przedział czasu, stan księgi na jej koniec — jak migawka ostatniego elementu
/// paczki), markery transakcji z ticków, linie bid/ask i last, słupki wolumenu, napisy w lukach, Order Book po prawej, oś ceny i czasu.
/// Raster: WriteableBitmap kolumny × wiersze (absolutne indeksy kolumn czasu i wierszy ceny) z zapasem; w każdej klatce dopisywane są tylko kolumny,
/// których stan się zmienił (zwykle bieżąca); pełne przepisanie przy zmianie skali kolorów, zoomu albo wyjściu widoku poza zapas.
/// </summary>
internal sealed class DomSurfaceChart : FrameworkElement
{
    internal const double AxisW = 64, TimeH = 20, BookColW = 80, BookHeadH = 18;
    private const int MaxBmpCols = 4096, MaxBmpRows = 2048;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly long[] TimeSteps = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200];

    private readonly DomSurfaceViewModel _vm;
    private readonly Typeface _face;
    private readonly Brush _bg, _panel, _text, _muted, _soft, _line, _buy, _sell, _accent, _control;
    private readonly Pen _linePen, _bidPen, _askPen, _lastPen, _lastUnder, _sepPen, _sepDash;
    private readonly Color _textC, _buyC, _sellC;
    private Rgba[] _palette = [];
    private string _paletteKey = "";

    // widok: null = śledzenie (prawa krawędź = czas replaya, cena wyśrodkowana przy starcie)
    private long? _rightUs;
    private double? _top;
    private string _sym = "";
    private Point? _drag;
    private (long Right, double Top) _dragFrom;
    private bool _dragAxis;
    private double _dragPx;

    // raster
    private WriteableBitmap? _bmp;
    private int[] _pix = [];
    private int[] _written = [];          // indeks migawki zapisanej w kolumnie (int.MinValue = nic)
    private long _c0, _rk0;               // pierwsza kolumna (absolutna) i wiersz u góry
    private int _nc, _rows;
    private string _rasterKey = "";
    private (double Min, double Max) _scale = (-1, -1);

    /// <summary>Pomiar: pełne przepisania rastra i dopisane kolumny.</summary>
    internal static int Rebuilds, ColumnWrites;
    internal string? Note { get; private set; }
    internal DepthBook? LastBook { get; private set; }
    internal int LastTradeColumns { get; private set; }
    internal int LastGapLabels { get; private set; }
    internal SurfaceView LastView { get; private set; }
    internal bool HasRaster => _bmp is not null;
    /// <summary>AutoCenter wyłączony przeciąganiem / strzałkami — pasek narzędzi odświeża przycisk.</summary>
    public event Action? AutoCenterChanged;

    public DomSurfaceChart(DomSurfaceViewModel vm)
    {
        _vm = vm;
        var ff = (FontFamily)(Application.Current?.TryFindResource("UiFont") ?? new FontFamily("Segoe UI"));
        _face = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _bg = B("InsetBrush"); _panel = B("PanelBrush"); _text = B("TextBrush"); _muted = B("MutedBrush"); _soft = B("TextSoftBrush"); _line = B("LineBrush");
        _buy = B("ImbBuyBrush"); _sell = B("ImbSellBrush"); _accent = B("AccentBrush"); _control = B("ControlBrush");
        _textC = C("TextColor"); _buyC = C("ImbBuyColor"); _sellC = C("ImbSellColor");
        _linePen = P(_line, 1); _bidPen = P(_buy, 1.2); _askPen = P(_sell, 1.2); _lastPen = P(_accent, 1.2); _lastUnder = P(_panel, 3);
        _sepPen = P(_panel, 3);
        _sepDash = new Pen(_soft, 1) { DashStyle = DashStyles.Dash }; _sepDash.Freeze();
        ClipToBounds = true; Focusable = true; FocusVisualStyle = null;
        Loaded += (_, _) => DepthHub.Changed += Changed;
        Unloaded += (_, _) => DepthHub.Changed -= Changed;
    }

    private void Changed() { _rasterKey = ""; InvalidateVisual(); }

    private static Brush B(string k) => (Brush)Application.Current.FindResource(k);
    private static Color C(string k) => Application.Current?.TryFindResource(k) is Color c ? c : Colors.Transparent;
    private static Pen P(Brush b, double w) { var p = new Pen(b, w); p.Freeze(); return p; }
    private static Brush Alpha(Brush b, double o) { var c = b.Clone(); c.Opacity = o; c.Freeze(); return c; }

    private FormattedText Txt(string s, Brush b, double size = 11) =>
        new(s, Inv, FlowDirection.LeftToRight, _face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private DomSurfaceSettings S => _vm.Settings;
    private Instrument Inst => _vm.Owner.Active.Instrument;

    internal double BookW => S.ShowOrderBook ? BookColW * BookCols().Count : 0;

    private List<string> BookCols()
    {
        var l = new List<string>(4);
        if (S.BookSizeCumulative) l.Add("Size/Cumulative");
        if (S.BookSize) l.Add("Size");
        if (S.BookCumulative) l.Add("Cumulative size");
        if (S.BookImbalance) l.Add("Imbalance");
        return l;
    }

    // ───────────────────────── sterowanie ─────────────────────────
    /// <summary>Włącza / wyłącza AutoCenter (przycisk paska); włączenie = śledzenie czasu i wyśrodkowanie ceny.</summary>
    public void SetAutoCenter(bool on)
    {
        if (on) { _rightUs = null; _top = null; }
        else { _rightUs ??= LastView.RightUs; _top ??= LastView.TopPrice; }
        if (S.AutoCenter != on) { S.AutoCenter = on; _vm.Touch(); }
        InvalidateVisual();
    }

    private void StopAuto()
    {
        _rightUs = LastView.RightUs; _top = LastView.TopPrice;
        if (!S.AutoCenter) return;
        S.AutoCenter = false;
        _vm.Touch();
        AutoCenterChanged?.Invoke();
    }

    private void Zoom(bool inX, bool inY, bool x, bool y)
    {
        var v = LastView;
        if (x) S.UsPerPx = DomSurfaceMath.ZoomX(S.UsPerPx, inX);
        if (y)
        {
            var mid = v.MidPrice;
            S.PxPerTick = DomSurfaceMath.ZoomY(S.PxPerTick, inY);
            if (_top is not null && v.Height > 0) _top = mid + v.Height / (S.PxPerTick / Inst.TickSize) / 2;
        }
        _rasterKey = "";
        _vm.Owner.PanelTouched();
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var zin = e.Delta > 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Zoom(zin, zin, true, true);
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) Zoom(zin, zin, false, true);
        else Zoom(zin, zin, true, false);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var v = LastView;
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add: Zoom(true, true, true, true); break;
            case Key.OemMinus or Key.Subtract: Zoom(false, false, true, true); break;
            case Key.Left or Key.Right:
                StopAuto();
                _rightUs = v.RightUs + (e.Key == Key.Left ? -1 : 1) * (long)(v.Width * v.UsPerPx / 20);
                InvalidateVisual(); break;
            case Key.Up or Key.Down:
                StopAuto();
                _top = v.TopPrice + (e.Key == Key.Up ? 1 : -1) * v.Height / v.PxPerPrice / 20;
                InvalidateVisual(); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        _drag = p; _dragFrom = (LastView.RightUs, LastView.TopPrice);
        _dragAxis = p.X >= ActualWidth - AxisW; _dragPx = S.PxPerTick;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag is not { } d || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        if (_dragAxis)
        {
            // przeciąganie osi ceny: skala Y (w górę = przybliżenie)
            S.PxPerTick = Math.Clamp(_dragPx * Math.Exp((d.Y - p.Y) / 150), DomSurfaceMath.MinPxPerTick, DomSurfaceMath.MaxPxPerTick);
            _rasterKey = "";
            InvalidateVisual();
            return;
        }
        if (Math.Abs(p.X - d.X) + Math.Abs(p.Y - d.Y) < 3 && S.AutoCenter) return;
        if (S.AutoCenter) StopAuto();
        var v = LastView;
        _rightUs = _dragFrom.Right - (long)((p.X - d.X) * v.UsPerPx);
        _top = _dragFrom.Top + (p.Y - d.Y) / v.PxPerPrice;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        ReleaseMouseCapture();
        if (_dragAxis) _vm.Owner.PanelTouched();
        e.Handled = true;
    }

    // ───────────────────────── rysowanie ─────────────────────────
    protected override void OnRender(DrawingContext dc) => Draw(dc);

    /// <summary>Koszt klatki (nagranie rysunku, bez rastrowania WPF) w ms.</summary>
    internal double BenchRender()
    {
        var dv = new DrawingVisual();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (var dc = dv.RenderOpen()) Draw(dc);
        return sw.Elapsed.TotalMilliseconds;
    }

    private void Draw(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRectangle(_bg, null, new Rect(0, 0, w, h));
        Note = null; LastBook = null; LastTradeColumns = 0; LastGapLabels = 0;
        var bookW = BookW;
        var hw = w - AxisW - bookW; var hh = h - TimeH;
        if (hw < 40 || hh < 40) return;
        var inst = Inst;
        if (inst.UiName != _sym) { _sym = inst.UiName; _top = null; if (S.AutoCenter) _rightUs = null; _rasterKey = ""; }
        var now = _vm.Owner.TimeUs;
        if (now <= 0) { Center(dc, "No replay time - open a session", hw, hh); return; }
        var sym = inst.DataName;
        var tick = inst.TickSize;
        var baseTick = S.UseCustomTick ? tick * S.CustomTicks : tick;
        var pxPerPrice = S.PxPerTick / tick;
        var store = DepthHub.Store;

        // księga w chwili replaya
        var nowDay = DepthHub.Day(sym, DepthStore.UtcDay(now));
        var nowIx = nowDay?.ValidAt(now) ?? -1;
        var book = nowIx >= 0 ? nowDay!.Book(nowIx, now, S.DomLevelsCount) : null;
        LastBook = book;

        // ticki widocznego zakresu
        var ticks = _vm.Owner.TickProvider?.Invoke(inst.UiName);
        double? lastPrice = null;
        var right = S.AutoCenter || _rightUs is null ? now + (long)(hw * 0.08 * S.UsPerPx) : _rightUs.Value;
        if (S.AutoCenter) _rightUs = null;
        var probe = new SurfaceView(hw, hh, right, S.UsPerPx, 0, pxPerPrice);
        var days = TickDays(ticks, probe.LeftUs, Math.Min(now, right));
        lastPrice = LastTrade(ticks, now);

        // cena: start = wyśrodkowanie; AutoCenter = przesunięcie, gdy bid/ask/last wyjdzie poza zakres
        if (_top is null)
        {
            var mid = book is { BestBid: { } b0, BestAsk: { } a0 } ? (b0 + a0) / 2 : lastPrice;
            if (mid is null) { Center(dc, "No price at replay time", hw, hh); return; }
            _top = mid.Value + hh / pxPerPrice / 2;
        }
        var view = new SurfaceView(hw, hh, right, S.UsPerPx, _top.Value, pxPerPrice);
        if (S.AutoCenter && DomSurfaceMath.Recenter(view, book?.BestBid, book?.BestAsk, lastPrice, S.ShowBidAskLine, S.ShowLastLine) is { } c)
        {
            view = view.CenteredOn(c);
            _top = view.TopPrice;
        }
        LastView = view;

        // dane księgi w oknie: brak pliku = napis, kolumny czasu
        var dFrom = DepthStore.UtcDay(Math.Max(0, view.LeftUs)); var dTo = DepthStore.UtcDay(Math.Min(now, view.RightUs));
        bool anyFile = false, loading = false;
        for (var d = dFrom; d <= dTo && d <= dFrom.AddDays(10); d = d.AddDays(1))
            if (store.FileFor(sym, d) is not null) { anyFile = true; if (DepthHub.Day(sym, d) is null) loading |= store.Error(sym, d) is null; }
        var colUs = DomSurfaceMath.ColumnUs(view.UsPerPx);
        var cFirst = Math.Max(0, view.LeftUs) / colUs;
        var cLast = Math.Min(now, view.RightUs) / colUs;
        var colPx = colUs / view.UsPerPx;
        var clipW = Math.Clamp(view.X(now), 0, hw);

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, hw, hh)));
        if (anyFile && S.ShowDomLevels && cLast >= cFirst)
        {
            var step = DomSurfaceMath.RowStep(baseTick, pxPerPrice);
            DrawRaster(dc, sym, view, colUs, cFirst, cLast, step, tick, now, clipW);
            if (S.ExtendPriceLevels && book is not null && clipW < hw) DrawExtend(dc, view, book, tick, clipW);
        }
        if (anyFile && S.ShowBidAskLine && cLast >= cFirst) DrawBidAsk(dc, sym, view, colUs, cFirst, cLast, now);
        if (anyFile) DrawGaps(dc, sym, view, now, dFrom, dTo);
        var cols = TradeColumns(days, colUs, view.LeftUs, Math.Min(now, view.RightUs));
        LastTradeColumns = cols.Count;
        if (S.ShowVolume && S.VolumeHeightPercent > 0) DrawVolume(dc, cols, view, colUs, colPx);
        if (S.ShowLastLine) DrawLastLine(dc, cols, view, colUs);
        if (S.ShowTrades) DrawMarkers(dc, cols, view, colUs);
        dc.Pop();

        if (!anyFile) Note = $"No depth data · {sym}";
        else if (loading) Note = "Loading depth…";
        if (Note is not null) Center(dc, Note, hw, hh);
        if (S.ShowOrderBook) DrawBook(dc, book, view, hw, bookW, hh, tick, anyFile);
        DrawPriceAxis(dc, view, hw + bookW, hh, tick, lastPrice);
        DrawTimeAxis(dc, view, hw, hh, now);
    }

    private void Center(DrawingContext dc, string s, double w, double h)
    {
        var t = Txt(s, _muted, 13);
        var p = new Point((w - t.Width) / 2, (h - t.Height) / 2);
        dc.DrawRoundedRectangle(_panel, null, new Rect(p.X - 10, p.Y - 5, t.Width + 20, t.Height + 10), 6, 6);
        dc.DrawText(t, p);
    }

    // ───────────────────────── heatmapa ─────────────────────────
    private void EnsurePalette()
    {
        Color[] cs = [C("SurfaceHeat1Color"), C("SurfaceHeat2Color"), C("SurfaceHeat3Color"), C("SurfaceHeat4Color"), C("SurfaceHeat5Color")];
        var key = string.Join(",", cs.Select(c => c.ToString(Inv))) + "|" + S.DomLevelsContrast;
        if (key == _paletteKey) return;
        _paletteKey = key;
        _palette = DomSurfaceMath.HeatPalette([.. cs.Select(c => new Rgba(c.R, c.G, c.B, 255))], S.DomLevelsContrast);
    }

    private static int Pack(byte r, byte g, byte b, int a) =>
        unchecked((int)(((uint)a << 24) | ((uint)(r * a / 255) << 16) | ((uint)(g * a / 255) << 8) | (uint)(b * a / 255)));

    private int Pixel(bool ask, double size, (double Min, double Max) sc)
    {
        switch (S.Coloring)
        {
            case Level2Coloring.Heatmap:
                var p = _palette[DomSurfaceMath.HeatIndex(size, sc.Min, sc.Max)];
                return Pack(p.R, p.G, p.B, p.A);
            case Level2Coloring.Bichrome:
                var c = ask ? _sellC : _buyC;
                return Pack(c.R, c.G, c.B, DomSurfaceMath.LevelAlpha(size, sc.Min, sc.Max, S.DomLevelsContrast));
            default:
                return Pack(_textC.R, _textC.G, _textC.B, DomSurfaceMath.LevelAlpha(size, sc.Min, sc.Max, S.DomLevelsContrast));
        }
    }

    /// <summary>Poziomy migawki i (top N na stronę) sklejone w wiersze kroku <paramref name="step"/>: (ask?, wiersz, suma).</summary>
    private static void Runs(DepthDay d, int i, int n, double step, Action<bool, long, double> f)
    {
        for (var side = 0; side < 2; side++)
        {
            int s = side == 0 ? d.Start[i] : d.AskStart[i], e = side == 0 ? d.AskStart[i] : d.Start[i + 1];
            if (n < e - s) e = s + n;
            long key = long.MinValue; double sum = 0;
            for (var k = s; k < e; k++)
            {
                var rk = DomSurfaceMath.RowKey(d.Price[k], step);
                if (rk != key) { if (key != long.MinValue) f(side == 1, key, sum); key = rk; sum = 0; }
                sum += d.Size[k];
            }
            if (key != long.MinValue) f(side == 1, key, sum);
        }
    }

    private int[] _colSnap = [];
    private DepthDay?[] _colDay = [];

    private void DrawRaster(DrawingContext dc, string sym, SurfaceView v, long colUs, long cFirst, long cLast, double step, double tick, long now, double clipW)
    {
        EnsurePalette();
        // heatmapa: wszystkie poziomy migawki; DOM levels count ogranicza Order Book
        const int n = int.MaxValue;
        var rkTop = DomSurfaceMath.RowKey(v.TopPrice + tick / 2, step);
        var rkBot = DomSurfaceMath.RowKey(v.BottomPrice - tick / 2, step);
        var key = $"{sym}|{colUs}|{step}|{S.Coloring}|{_paletteKey}|{S.Level2SizeMode}|{S.CustomLevel2MinSize}|{S.CustomLevel2MaxSize}|{S.Level2UpperCutOff}|{S.Level2LowerCutOff}|{DepthHub.Store.GetHashCode()}";
        if (key != _rasterKey || _bmp is null || cFirst < _c0 || cLast >= _c0 + _nc || rkTop > _rk0 || rkBot <= _rk0 - _rows)
        {
            var vc = (int)Math.Min(MaxBmpCols / 2, cLast - cFirst + 2 + (long)Math.Ceiling(v.Width * v.UsPerPx / colUs));
            _nc = Math.Min(MaxBmpCols, vc * 2);
            _c0 = Math.Max(0, cFirst - vc / 8);
            if (cLast >= _c0 + _nc) _c0 = cLast - _nc + 1;
            var vr = (int)(rkTop - rkBot + 1);
            _rows = Math.Min(MaxBmpRows, vr * 2);
            _rk0 = rkTop + (_rows - vr) / 2;
            if (_bmp is null || _bmp.PixelWidth != _nc || _bmp.PixelHeight != _rows) _bmp = new WriteableBitmap(_nc, _rows, 96, 96, PixelFormats.Pbgra32, null);
            if (_pix.Length != _nc * _rows) _pix = new int[_nc * _rows]; else Array.Clear(_pix);
            if (_written.Length != _nc) _written = new int[_nc];
            Array.Fill(_written, int.MinValue);
            _rasterKey = key; _scale = (-1, -1);
            _bmp.WritePixels(new Int32Rect(0, 0, _nc, _rows), _pix, _nc * 4, 0);
            Rebuilds++;
        }
        // 1) migawka każdej widocznej kolumny (stan na koniec kolumny, najpóźniej teraz) i maksimum widocznych poziomów
        var cnt = (int)(cLast - cFirst + 1);
        if (_colSnap.Length < cnt) { _colSnap = new int[cnt * 2]; _colDay = new DepthDay?[cnt * 2]; }
        double vmax = 0;
        DepthDay? day = null; var dayKey = DateOnly.MinValue;
        double lo = v.BottomPrice, hi = v.TopPrice;
        for (var c = cFirst; c <= cLast; c++)
        {
            var tEnd = Math.Min((c + 1) * colUs - 1, now);
            var dk = DepthStore.UtcDay(tEnd);
            if (dk != dayKey) { dayKey = dk; day = DepthHub.Day(sym, dk); }
            var si = day?.ValidAt(tEnd) ?? -1;
            var j = (int)(c - cFirst);
            _colSnap[j] = si; _colDay[j] = day;
            if (si < 0) continue;
            Runs(day!, si, n, step, (_, rk, sum) =>
            {
                var p = rk * step;
                if (p >= lo - step && p <= hi && sum > vmax) vmax = sum;
            });
        }
        var sc = DomSurfaceMath.SizeRange(S, vmax);
        if (sc != _scale) { _scale = sc; Array.Fill(_written, int.MinValue); }
        // 2) dopisanie kolumn ze zmienionym stanem
        int dMin = int.MaxValue, dMax = -1;
        for (var c = cFirst; c <= cLast; c++)
        {
            var j = (int)(c - cFirst); var bx = (int)(c - _c0);
            var si = _colSnap[j];
            // ostatnia kolumna trzyma stan „na teraz”: ten sam indeks migawki może jeszcze się zmienić tylko przez nową migawkę — porównanie indeksu wystarcza
            if (_written[bx] == si) continue;
            for (var r = 0; r < _rows; r++) _pix[r * _nc + bx] = 0;
            if (si >= 0)
            {
                var d = _colDay[j]!;
                Runs(d, si, n, step, (ask, rk, sum) =>
                {
                    var r = (int)(_rk0 - rk);
                    if ((uint)r < (uint)_rows) _pix[r * _nc + bx] = Pixel(ask, sum, sc);
                });
            }
            _written[bx] = si;
            dMin = Math.Min(dMin, bx); dMax = Math.Max(dMax, bx);
            ColumnWrites++;
        }
        if (dMax >= dMin) _bmp!.WritePixels(new Int32Rect(dMin, 0, dMax - dMin + 1, _rows), _pix, _nc * 4, dMin, 0);
        // 3) obraz: kolumna c = [c·colUs, (c+1)·colUs), wiersz k = ceny [k·step, (k+1)·step) wyśrodkowane na tickach
        var x0 = v.X(_c0 * colUs);
        var y0 = v.Y((_rk0 + 1) * step - tick / 2);
        var g = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(g, BitmapScalingMode.NearestNeighbor);
        using (var gc = g.Open()) gc.DrawImage(_bmp, new Rect(x0, y0, _nc * colUs / v.UsPerPx, _rows * step * v.PxPerPrice));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, clipW, v.Height)));
        dc.DrawDrawing(g);
        dc.Pop();
    }

    /// <summary>Extend DOM levels: stan „na teraz” wydłużony do prawej krawędzi + separator (3 px tła i przerywana linia).</summary>
    private void DrawExtend(DrawingContext dc, SurfaceView v, DepthBook book, double tick, double x)
    {
        var sc = _scale;
        var hpx = Math.Max(1, tick * v.PxPerPrice);
        void Lv(DepthLevel l, bool ask)
        {
            var px = Pixel(ask, l.Size, sc);
            var a = (byte)((uint)px >> 24);
            if (a == 0) return;
            // z premultiplied z powrotem na kolor
            byte Un(int shift) => (byte)Math.Min(255, ((px >> shift) & 0xFF) * 255 / a);
            var br = new SolidColorBrush(Color.FromArgb(a, Un(16), Un(8), Un(0)));
            br.Freeze();
            dc.DrawRectangle(br, null, new Rect(x, v.Y(l.Price) - hpx / 2, v.Width - x, hpx));
        }
        foreach (var l in book.Bids) Lv(l, false);
        foreach (var l in book.Asks) Lv(l, true);
        dc.DrawLine(_sepPen, new Point(x, 0), new Point(x, v.Height));
        dc.DrawLine(_sepDash, new Point(x, 0), new Point(x, v.Height));
    }

    private void DrawBidAsk(DrawingContext dc, string sym, SurfaceView v, long colUs, long cFirst, long cLast, long now)
    {
        var gb = new StreamGeometry(); var ga = new StreamGeometry();
        using (var b = gb.Open())
        using (var a = ga.Open())
        {
            bool ob = false, oa = false; DepthDay? day = null; var dk0 = DateOnly.MinValue;
            for (var c = cFirst; c <= cLast; c++)
            {
                var tEnd = Math.Min((c + 1) * colUs - 1, now);
                var dk = DepthStore.UtcDay(tEnd);
                if (dk != dk0) { dk0 = dk; day = DepthHub.Day(sym, dk); }
                var si = day?.ValidAt(tEnd) ?? -1;
                if (si < 0) { ob = oa = false; continue; }
                var x0 = v.X(c * colUs); var x1 = Math.Min(v.X((c + 1) * colUs), v.X(now));
                if (day!.AskStart[si] > day.Start[si]) Step(b, ref ob, x0, x1, v.Y(day.Price[day.Start[si]]));
                else ob = false;
                if (day.Start[si + 1] > day.AskStart[si]) Step(a, ref oa, x0, x1, v.Y(day.Price[day.AskStart[si]]));
                else oa = false;
            }
        }
        gb.Freeze(); ga.Freeze();
        dc.DrawGeometry(null, _bidPen, gb);
        dc.DrawGeometry(null, _askPen, ga);
    }

    private static void Step(StreamGeometryContext g, ref bool open, double x0, double x1, double y)
    {
        if (!open) { g.BeginFigure(new Point(x0, y), false, false); open = true; }
        else g.LineTo(new Point(x0, y), true, false);
        g.LineTo(new Point(x1, y), true, false);
    }

    /// <summary>Pionowe napisy w lukach danych księgi.</summary>
    private void DrawGaps(DrawingContext dc, string sym, SurfaceView v, long now, DateOnly from, DateOnly to)
    {
        var lim = Math.Min(now, v.RightUs);
        for (var d = from; d <= to && d <= from.AddDays(10); d = d.AddDays(1))
        {
            if (DepthHub.Store.TryGet(sym, d) is not { } day) continue;
            foreach (var (gf, gt) in day.Gaps)
            {
                if (gt < v.LeftUs || gf > lim) continue;
                var x0 = Math.Max(0, v.X(gf)); var x1 = Math.Min(v.X(Math.Min(gt, lim)), v.Width);
                var t = Txt("No data", _muted, 10);
                var cx = (x0 + x1) / 2;
                dc.PushTransform(new RotateTransform(-90, cx, v.Height / 2));
                dc.DrawText(t, new Point(cx - t.Width / 2, v.Height / 2 - t.Height / 2));
                dc.Pop();
                LastGapLabels++;
            }
        }
    }

    // ───────────────────────── transakcje ─────────────────────────
    private static List<TickDay> TickDays(Core.Replay.ITickDayProvider? p, long from, long to)
    {
        var l = new List<TickDay>(2);
        if (p is null || to < from) return l;
        for (var d = DepthStore.UtcDay(Math.Max(0, from)); d <= DepthStore.UtcDay(to); d = d.AddDays(1))
        {
            var k = d.ToString("yyyy-MM-dd", Inv);
            if (p.TryGet(k, out var td)) l.Add(td);
            else if (p.Days.Contains(k)) p.Prefetch(k);
        }
        return l;
    }

    private static double? LastTrade(Core.Replay.ITickDayProvider? p, long now)
    {
        if (p is null || !p.TryGet(DepthStore.UtcDay(now).ToString("yyyy-MM-dd", Inv), out var td) || td.Count == 0) return null;
        var i = Upper(td, now) - 1;
        return i >= 0 ? td.Price[i] : null;
    }

    /// <summary>Pierwszy tick o czasie &gt; t.</summary>
    private static int Upper(TickDay td, long t)
    {
        int lo = 0, hi = td.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (td.TimeUs[m] <= t) lo = m + 1; else hi = m; }
        return lo;
    }

    private static List<(long Col, TradeColumn T)> TradeColumns(List<TickDay> days, long colUs, long from, long to)
    {
        var res = new List<(long, TradeColumn)>();
        foreach (var td in days)
        {
            var i = Upper(td, from - 1); var end = Upper(td, to);
            while (i < end)
            {
                var c = td.TimeUs[i] / colUs;
                var ce = Upper(td, Math.Min((c + 1) * colUs - 1, to));
                var tc = DomSurfaceMath.Aggregate(td.Price, td.Volume, td.Aggressor, i, ce);
                if (tc.Size > 0) res.Add((c, tc));
                i = Math.Max(ce, i + 1);
            }
        }
        return res;
    }

    private Brush? _mBuy, _mSell, _mNone; private int _mOp = -1;

    private void DrawMarkers(DrawingContext dc, List<(long Col, TradeColumn T)> cols, SurfaceView v, long colUs)
    {
        if (cols.Count == 0) return;
        if (_mOp != S.MarkerOpacity) { _mOp = S.MarkerOpacity; var o = _mOp / 100.0; _mBuy = Alpha(_buy, o); _mSell = Alpha(_sell, o); _mNone = Alpha(_text, o); }
        double refSize = 0;
        foreach (var (_, t) in cols) refSize = Math.Max(refSize, t.Size);
        double? prev = null; var dir = 0;
        var border = new Pen(_panel, 1); border.Freeze();
        foreach (var (c, t) in cols)
        {
            var side = DomSurfaceMath.MarkerSide(S.TradeColoring, t, prev, dir);
            dir = side; prev = t.Last;
            if (t.Size < S.MinimalTradeSize) continue;
            var d = DomSurfaceMath.MarkerDiameter(t.Size, refSize, S);
            var cx = v.X(c * colUs + colUs / 2); var cy = v.Y(t.Last);
            if (cx < -d || cx > v.Width + d) continue;
            var fill = side > 0 ? _mBuy : side < 0 ? _mSell : _mNone;
            var r = d / 2;
            switch (S.MarkerShape)
            {
                case TradeMarkerShape.Rectangle: dc.DrawRectangle(fill, border, new Rect(cx - r, cy - r, d, d)); break;
                case TradeMarkerShape.Triangle:
                    var g = new StreamGeometry();
                    using (var gc = g.Open())
                    {
                        // trójkąt w stronę agresora (kupno w górę)
                        var up = side >= 0;
                        gc.BeginFigure(new Point(cx, up ? cy - r : cy + r), true, true);
                        gc.LineTo(new Point(cx + r, up ? cy + r : cy - r), true, false);
                        gc.LineTo(new Point(cx - r, up ? cy + r : cy - r), true, false);
                    }
                    g.Freeze();
                    dc.DrawGeometry(fill, border, g); break;
                default: dc.DrawEllipse(fill, border, new Point(cx, cy), r, r); break;
            }
        }
    }

    private void DrawLastLine(DrawingContext dc, List<(long Col, TradeColumn T)> cols, SurfaceView v, long colUs)
    {
        if (cols.Count == 0) return;
        var g = new StreamGeometry();
        using (var gc = g.Open())
        {
            var open = false;
            foreach (var (c, t) in cols) Step(gc, ref open, v.X(c * colUs), v.X((c + 1) * colUs), v.Y(t.Last));
        }
        g.Freeze();
        dc.DrawGeometry(null, _lastUnder, g);
        dc.DrawGeometry(null, _lastPen, g);
    }

    private Brush? _vBuy, _vSell, _vBuyHalf;

    /// <summary>Słupki wolumenu na dole (Combined / Overlay / Mirror / Delta); wąskie kolumny grupowane do szerokości ≥ Minimal volume width.</summary>
    private void DrawVolume(DrawingContext dc, List<(long Col, TradeColumn T)> cols, SurfaceView v, long colUs, double colPx)
    {
        if (cols.Count == 0) return;
        _vBuy ??= Alpha(_buy, 0.75); _vSell ??= Alpha(_sell, 0.75); _vBuyHalf ??= Alpha(_buy, 150 / 255.0 * 0.75);
        var n = colPx >= S.MinAggregatedVolumeWidth ? 1 : (int)Math.Ceiling(S.MinAggregatedVolumeWidth / colPx);
        var groups = new List<(long G, long Buy, long Sell, long Size)>();
        foreach (var (c, t) in cols)
        {
            var gk = c / n;
            if (groups.Count > 0 && groups[^1].G == gk) { var x = groups[^1]; groups[^1] = (gk, x.Buy + t.Buy, x.Sell + t.Sell, x.Size + t.Size); }
            else groups.Add((gk, t.Buy, t.Sell, t.Size));
        }
        var band = v.Height * S.VolumeHeightPercent / 100.0;
        var bottom = v.Height;
        double max = 0;
        foreach (var gr in groups)
            max = Math.Max(max, S.VolumeMode switch { SurfaceVolumeMode.Mirror => Math.Max(gr.Buy, gr.Sell), SurfaceVolumeMode.Delta => Math.Abs(gr.Buy - gr.Sell), _ => gr.Size });
        if (max <= 0) return;
        var bw = Math.Max(1, colPx * n - 1);
        foreach (var gr in groups)
        {
            var x = v.X(gr.G * n * colUs);
            if (x > v.Width || x + bw < 0) continue;
            switch (S.VolumeMode)
            {
                case SurfaceVolumeMode.Overlay:
                    Bar(dc, _vSell!, x, bw, bottom, gr.Sell / max * band);
                    Bar(dc, _vBuyHalf!, x, bw, bottom, gr.Buy / max * band);
                    break;
                case SurfaceVolumeMode.Mirror:
                    var mid = bottom - band / 2;
                    Bar(dc, _vBuy!, x, bw, mid, gr.Buy / max * band / 2);
                    dc.DrawRectangle(_vSell, null, new Rect(x, mid, bw, gr.Sell / max * band / 2));
                    break;
                case SurfaceVolumeMode.Delta:
                    var dlt = gr.Buy - gr.Sell;
                    Bar(dc, dlt >= 0 ? _vBuy! : _vSell!, x, bw, bottom, Math.Abs(dlt) / max * band);
                    break;
                default:
                    var hTot = gr.Size / max * band;
                    var hSell = gr.Size > 0 ? hTot * gr.Sell / gr.Size : 0;
                    var hBuy = gr.Size > 0 ? hTot * gr.Buy / gr.Size : 0;
                    var hNone = hTot - hSell - hBuy;
                    Bar(dc, _vSell!, x, bw, bottom, hSell);
                    Bar(dc, _vBuy!, x, bw, bottom - hSell, hBuy);
                    if (hNone > 0.5) Bar(dc, _muted, x, bw, bottom - hSell - hBuy, hNone);
                    break;
            }
        }
    }

    private static void Bar(DrawingContext dc, Brush b, double x, double w, double baseY, double h)
    {
        if (h <= 0) return;
        dc.DrawRectangle(b, null, new Rect(x, baseY - h, w, h));
    }

    // ───────────────────────── Order Book ─────────────────────────
    private Brush? _bBuy, _bSell, _bBuyCum, _bSellCum;

    private void DrawBook(DrawingContext dc, DepthBook? book, SurfaceView v, double x0, double w, double h, double tick, bool anyFile)
    {
        dc.DrawRectangle(_panel, null, new Rect(x0, 0, w, h));
        dc.DrawLine(_linePen, new Point(x0 + 0.5, 0), new Point(x0 + 0.5, h));
        var cols = BookCols();
        if (cols.Count == 0) return;
        _bBuy ??= Alpha(_buy, 0.55); _bSell ??= Alpha(_sell, 0.55); _bBuyCum ??= Alpha(_buy, 100 / 255.0); _bSellCum ??= Alpha(_sell, 100 / 255.0);
        if (book is null)
        {
            var t = Txt(anyFile ? "No book at replay time" : "No order book data", _muted, 10.5);
            dc.PushClip(new RectangleGeometry(new Rect(x0, 0, w, h)));
            dc.DrawText(t, new Point(x0 + Math.Max(4, (w - t.Width) / 2), h / 2 - t.Height / 2));
            dc.Pop();
            return;
        }
        var nb = book.Bids.Length; var na = book.Asks.Length;
        var cumB = new long[nb]; var cumA = new long[na];
        long sB = 0, sA = 0; double maxSize = 1;
        for (var i = 0; i < nb; i++) { sB += book.Bids[i].Size; cumB[i] = sB; maxSize = Math.Max(maxSize, book.Bids[i].Size); }
        for (var i = 0; i < na; i++) { sA += book.Asks[i].Size; cumA[i] = sA; maxSize = Math.Max(maxSize, book.Asks[i].Size); }
        double maxCum = Math.Max(1, Math.Max(sB, sA));
        var rowH = Math.Max(1, tick * v.PxPerPrice);
        var text = rowH >= 11;
        dc.PushClip(new RectangleGeometry(new Rect(x0, BookHeadH, w, h - BookHeadH)));
        for (var side = 0; side < 2; side++)
        {
            var lv = side == 0 ? book.Bids : book.Asks; var cum = side == 0 ? cumB : cumA;
            var other = side == 0 ? cumA : cumB;
            var bar = side == 0 ? _bBuy! : _bSell!; var barCum = side == 0 ? _bBuyCum! : _bSellCum!;
            for (var i = 0; i < lv.Length; i++)
            {
                var y = v.Y(lv[i].Price) - rowH / 2;
                if (y > h || y + rowH < 0) continue;
                var bh = Math.Max(1, rowH - (rowH > 4 ? 2 : 0)); var by = y + (rowH - bh) / 2;
                for (var k = 0; k < cols.Count; k++)
                {
                    var cx = x0 + k * BookColW; var cw = BookColW - 4;
                    string? label = null;
                    switch (cols[k])
                    {
                        case "Size/Cumulative":
                            dc.DrawRectangle(barCum, null, new Rect(cx + 2, by, cw * cum[i] / maxCum, bh));
                            dc.DrawRectangle(bar, null, new Rect(cx + 2, by, cw * lv[i].Size / maxSize, bh));
                            label = lv[i].Size.ToString(Inv);
                            break;
                        case "Size":
                            dc.DrawRectangle(bar, null, new Rect(cx + 2, by, cw * lv[i].Size / maxSize, bh));
                            label = lv[i].Size.ToString(Inv);
                            break;
                        case "Cumulative size":
                            dc.DrawRectangle(barCum, null, new Rect(cx + 2, by, cw * cum[i] / maxCum, bh));
                            label = cum[i].ToString(Inv);
                            break;
                        default:
                            // imbalance poziomu i: skumulowane bid vs ask do i-tego poziomu po obu stronach
                            var j = Math.Min(i, other.Length - 1);
                            var imb = j < 0 ? 0 : side == 0 ? DomSurfaceMath.Imbalance(cum[i], other[j]) : DomSurfaceMath.Imbalance(other[j], cum[i]);
                            var half = cw / 2; var len = half * Math.Abs(imb) / 100;
                            dc.DrawRectangle(imb >= 0 ? _bBuyCum! : _bSellCum!, null, new Rect(imb >= 0 ? cx + 2 + half : cx + 2 + half - len, by, len, bh));
                            label = (imb >= 0 ? "+" : "") + imb.ToString("0", Inv) + "%";
                            break;
                    }
                    if (text && label is not null)
                    {
                        var t = Txt(label, _text, 10.5);
                        dc.DrawText(t, new Point(cx + cw - t.Width, y + (rowH - t.Height) / 2));
                    }
                }
            }
        }
        dc.Pop();
        // nagłówek: kolumny i suma bid/ask
        dc.DrawRectangle(_panel, null, new Rect(x0, 0, w, BookHeadH));
        for (var k = 0; k < cols.Count; k++)
        {
            var t = Txt(cols[k], _muted, 9.5);
            dc.PushClip(new RectangleGeometry(new Rect(x0 + k * BookColW, 0, BookColW, BookHeadH)));
            dc.DrawText(t, new Point(x0 + k * BookColW + 4, (BookHeadH - t.Height) / 2));
            dc.Pop();
            if (k > 0) dc.DrawLine(_linePen, new Point(x0 + k * BookColW + 0.5, 0), new Point(x0 + k * BookColW + 0.5, h));
        }
        dc.DrawLine(_linePen, new Point(x0, BookHeadH - 0.5), new Point(x0 + w, BookHeadH - 0.5));
        if (S.ShowTotalBidAsk)
        {
            dc.DrawRectangle(_panel, null, new Rect(x0 + 1, h - 18, w - 1, 18));
            var tb = Txt("Bid " + sB.ToString("#,0", Inv), _buy, 10.5); var ta = Txt("Ask " + sA.ToString("#,0", Inv), _sell, 10.5);
            dc.DrawText(tb, new Point(x0 + 4, h - 16));
            dc.DrawText(ta, new Point(x0 + w - ta.Width - 4, h - 16));
        }
    }

    // ───────────────────────── osie ─────────────────────────
    private void DrawPriceAxis(DrawingContext dc, SurfaceView v, double x0, double h, double tick, double? last)
    {
        dc.DrawRectangle(_bg, null, new Rect(x0, 0, AxisW, h + TimeH));
        dc.DrawLine(_linePen, new Point(x0 + 0.5, 0), new Point(x0 + 0.5, h));
        var dec = Core.Trading.Sizing.Decimals(tick);
        var k = 1;
        while (k * tick * v.PxPerPrice < 36 && k < 1 << 24) k = k switch { 1 => 2, 2 => 4, 4 => 8, 8 => 10, 10 => 20, 20 => 40, 40 => 100, _ => k * 2 };
        var st = k * tick;
        for (var p = Math.Floor(v.BottomPrice / st) * st; p <= v.TopPrice; p += st)
        {
            var y = v.Y(p);
            if (y < 6 || y > h - 6) continue;
            var t = Txt(p.ToString("F" + dec, Inv), _soft, 10.5);
            dc.DrawText(t, new Point(x0 + 6, y - t.Height / 2));
        }
        if (last is { } lp && v.Y(lp) is var ly && ly >= 0 && ly <= h)
        {
            var t = Txt(lp.ToString("F" + dec, Inv), (Brush)Application.Current.FindResource("OnAccentBrush"), 10.5);
            dc.DrawRectangle(_accent, null, new Rect(x0 + 1, ly - 8, AxisW - 2, 16));
            dc.DrawText(t, new Point(x0 + 6, ly - t.Height / 2));
        }
    }

    private void DrawTimeAxis(DrawingContext dc, SurfaceView v, double w, double h, long now)
    {
        dc.DrawRectangle(_bg, null, new Rect(0, h, w, TimeH));
        dc.DrawLine(_linePen, new Point(0, h + 0.5), new Point(w, h + 0.5));
        var stepS = TimeSteps.FirstOrDefault(s => s * 1e6 / v.UsPerPx >= 90, TimeSteps[^1]);
        var stUs = stepS * 1_000_000L;
        var fmt = stepS < 60 ? "HH:mm:ss" : "HH:mm";
        for (var t = (Math.Max(0, v.LeftUs) / stUs + 1) * stUs; t <= v.RightUs; t += stUs)
        {
            var x = v.X(t);
            var tt = Txt(Core.Replay.PlTime.ToLocal(t).ToString(fmt, Inv), t > now ? _muted : _soft, 10.5);
            dc.DrawLine(_linePen, new Point(x, h), new Point(x, h + 3));
            dc.DrawText(tt, new Point(x - tt.Width / 2, h + 3));
        }
    }
}
