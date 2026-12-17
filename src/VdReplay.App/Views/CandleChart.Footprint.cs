using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App.Views;

/// <summary>Footprint (Cluster) na wykresie: komórki z poziomów ceny, POC, Value Area, imbalance po skosie, strefy stacked. Rysowane tylko dla widocznych świec.</summary>
public sealed partial class CandleChart
{
    /// <summary>Stan jednej klatki footprintu: współczynnik przejścia świece ↔ komórki, dane świec (z zapasem na lewo dla stref stacked) i ich analiza.</summary>
    internal sealed class FpFrame
    {
        public double T, CellH;
        public required FootprintSettings S;
        public required FootprintBar?[] Bars; public required FpAnalysis?[] An; public int First;
        public List<StackedZone> Zones = [];
        public bool Pending;
        public readonly Dictionary<FpField, double> Max = [];
        public readonly List<(string Text, double Size, int AlphaQ, int Tone, double X, double Y)> Texts = [];
        public readonly List<Rect> Pocs = [];
        public readonly List<Rect> VaLines = [];
        public bool Has(int i) => i >= First && i < First + Bars.Length && Bars[i - First] is not null;
        public FootprintBar? Bar(int i) => i >= First && i < First + Bars.Length ? Bars[i - First] : null;
        public FpAnalysis? Analysis(int i) => i >= First && i < First + Bars.Length ? An[i - First] : null;
    }

    private const int Kinds = 9, Buckets = 13;
    // kolejność = kolejność rysowania: korpus świecy pod komórkami, komórki, imbalance, POC na wierzchu
    private const int KZoneUp = 0, KZoneDn = 1, KAsk = 2, KBid = 3, KNeutral = 4, KImbBuy = 5, KImbSell = 6, KStack = 7, KPoc = 8;
    // ton tekstu komórki
    private const int ToneText = 0, ToneBuy = 1, ToneSell = 2, TonePoc = 3, ToneZero = 4;
    private const int StackedLookback = 250;

    private FootprintFeed? _feed;
    private FootprintSettings? _fps;
    private ReplayEngine? _engine;
    private Instrument? _inst;
    /// <summary>Źródło order flow świec V/T (builder silnika replaya albo podglądu); null na wykresie czasowym.</summary>
    internal Func<TickCandleBuilder?>? VtBuilder { get; set; }
    private TickCandleBuilder? Vt => Tk && VtBuilder?.Invoke() is { } b && b.Interval == _iv ? b : null;
    private int _fpSig;
    private readonly Dictionary<FootprintBar, FpAnalysis> _anCache = new(ReferenceEqualityComparer.Instance);
    private Brush?[]? _fpBrushes;
    private Brush? _zoneBuy, _zoneSell, _zoneBuyEdge, _zoneSellEdge, _vaLineBrush;
    private Pen? _pocPen;
    private readonly Brush?[] _textBrushes = new Brush?[5 * 5];
    
    /// <summary>Pomiary/zrzuty: rysuj komórki także wtedy, gdy są za małe na tekst (bez przejścia do zwykłych świec).</summary>
    internal bool ForceCells { get; set; }

    /// <summary>Źródło footprintu wykresu (null albo wyłączony CLUSTER = zwykłe świece). Silnik tylko w replayu.</summary>
    public void SetFootprint(FootprintFeed? feed, FootprintSettings? settings, ReplayEngine? engine, Instrument? inst)
    {
        if (!ReferenceEquals(feed, _feed))
        {
            if (_feed is not null) { _feed.Updated -= OnFeedUpdated; _feed.Store.TicksReady -= OnTicksReady; }
            _feed = feed;
            if (_feed is not null) { _feed.Updated += OnFeedUpdated; _feed.Store.TicksReady += OnTicksReady; }
            _anCache.Clear();
        }
        _fps = settings; _engine = engine; _inst = inst;
        if (_cvSaved is { } cv && !(feed is not null && settings is { Enabled: true })) { _animActive = false; ExitClusterView(cv, false); }   // CLUSTER wyłączony: wróć do widoku sprzed przybliżenia
        InvalidateBase();
    }

    private void OnFeedUpdated() => Dispatcher.BeginInvoke(new Action(InvalidateBase), System.Windows.Threading.DispatcherPriority.Background);

    /// <summary>Największa szerokość slotu świecy: z footprintem szersza (komórki z liczbami potrzebują miejsca).</summary>
    private double MaxSlot => _feed is not null && _fps is { Enabled: true } ? MaxFootprintBarW : MaxBarW;

    private static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    private double FpBarWidth() => ClusterView.FpBarWidth(_barW);

    /// <summary>Środek świecy obok komórek (Bar placement).</summary>
    private double FpCandleCenter(int i, double bw)
    {
        var slotL = XCenter(i) - _barW / 2;
        return (_fps?.BarPlacement ?? FpPlacement.Left) switch
        {
            FpPlacement.Right => slotL + _barW - 2 - bw / 2,
            FpPlacement.Centered => slotL + _barW / 2,
            _ => slotL + 2 + bw / 2,
        };
    }

    private int Signature(FootprintSettings s) =>
        HashCode.Combine(HashCode.Combine(s.ImbalanceOn, s.SkipZero, s.Imb1On, s.Imb2On, s.Imb3On, s.Imb1, s.Imb2, s.Imb3), s.FilteredValue, s.PocOn, s.VaOn, s.VaPercent, s.StackedOn, s.StackedCount);

    /// <summary>Zrzuty/testy: ostatnia klatka footprintu czeka jeszcze na dzień ticków liczony w tle.</summary>
    internal bool FootprintPending { get; private set; }

    private FpFrame? PrepareFootprint(int first, int last, double lo, double hi, double pw, double ph)
    {
        FootprintPending = false;
        if (_feed is null || _fps is not { Enabled: true } s || _inst is null || hi <= lo || !_inst.HasTradeData || Tk && Vt is null) return null;   // kwotowania: bez agresora nie ma komórek kupno/sprzedaż
        var cellH = _inst.TickSize * s.CustomStep / (hi - lo) * ph;
        double t;
        if (ForceCells) t = 1;
        else if (!s.ConvertToCandles) t = _barW >= 14 ? 1 : 0;
        else t = Math.Min(Smooth((_barW - 30) / 26), Smooth((cellH - 2.5) / 2));   // komórki jako mapa od ~3 px, liczby dopiero gdy się mieszczą
        if (t < 0.02) return null;

        var sig = Signature(s);
        if (sig != _fpSig) { _fpSig = sig; _anCache.Clear(); }
        if (_anCache.Count > 4000) _anCache.Clear();

        // History: komórki tylko dla świec od granicy (starsze = zwykłe świece, żadnych ticków tego narzędzia); stacked też nie sięga za granicę
        var hIdx = HistIndex(s.History);
        if (last < hIdx) return null;
        first = Math.Max(first, hIdx);
        var from = s is { StackedOn: true, ImbalanceOn: true } ? Math.Max(hIdx, first - StackedLookback) : first;
        var bars = _feed.Get(_c, _n, from, last, _iv, _mode, s.CustomStep, _engine, out var pending, Vt);
        FootprintPending = pending;
        var an = new FpAnalysis?[bars.Length];
        for (var k = 0; k < bars.Length; k++)
        {
            var b = bars[k];
            if (b is null) continue;
            if (!_anCache.TryGetValue(b, out var a)) _anCache[b] = a = FootprintAnalysis.Analyze(b, s);
            an[k] = a;
        }
        var fp = new FpFrame { T = t, CellH = cellH, S = s, Bars = bars, An = an, First = from, Pending = pending };
        if (s.StackedOn && s.ImbalanceOn)
            fp.Zones = FootprintAnalysis.StackedZones(_c, from, bars, an, s, _inst.TickSize);
        if (s.MaxMode == 1)
            foreach (var f in new[] { s.Left, s.Right, FpField.Volume }.Distinct())
            {
                double mx = 0;
                for (var i = first; i <= last; i++)
                    if (fp.Bar(i) is { } b) mx = Math.Max(mx, FieldMax(b, f));
                fp.Max[f] = mx;
            }
        return fp;
    }

    private static double FieldMax(FootprintBar b, FpField f)
    {
        double mx = 0;
        foreach (var l in b.Levels) { var v = Math.Abs(FpValue.Of(f, l)); if (v > mx) mx = v; }
        return mx;
    }

    // ───────────────────────── pędzle ─────────────────────────
    private Brush FpBrush(int kind, int bucket)
    {
        _fpBrushes ??= new Brush?[Kinds * Buckets];
        var idx = kind * Buckets + bucket;
        if (_fpBrushes[idx] is { } b) return b;
        Brush baseBrush; double op;
        var r = bucket / 12.0;
        switch (kind)
        {
            // tło komórki = intensywność wartości: przygaszona skala (najwyżej ~45% krycia), nigdy pełne nasycenie
            case KAsk: baseBrush = Res("FpAskBrush"); op = 0.04 + 0.54 * r; break;
            case KBid: baseBrush = Res("FpBidBrush"); op = 0.04 + 0.54 * r; break;
            case KNeutral: baseBrush = _muted; op = 0.03 + 0.34 * r; break;
            // imbalance: kolor niesie TEKST, tło tylko delikatne (wyższy próg = trochę mocniej)
            case KImbBuy: baseBrush = Res("ImbBuyBrush"); op = bucket switch { 1 => 0.20, 2 => 0.26, _ => 0.32 }; break;
            case KImbSell: baseBrush = Res("ImbSellBrush"); op = bucket switch { 1 => 0.20, 2 => 0.26, _ => 0.32 }; break;
            case KPoc: baseBrush = Res("PocBrush"); op = 0.20; break;
            case KStack: baseBrush = _muted; op = 0.1; break;
            case KZoneUp: baseBrush = _up; op = 0.07; break;
            default: baseBrush = _down; op = 0.09; break;
        }
        return _fpBrushes[idx] = Dim(baseBrush, op);
    }

    private void EnsureFpTools()
    {
        if (_pocPen is not null) return;
        _zoneBuy = Dim(Res("ImbBuyBrush"), 0.05); _zoneSell = Dim(Res("ImbSellBrush"), 0.05);
        _zoneBuyEdge = Dim(Res("ImbBuyBrush"), 0.6); _zoneSellEdge = Dim(Res("ImbSellBrush"), 0.6);
        _vaLineBrush = Dim(Res("VaBrush"), 0.55);
        _pocPen = new Pen(Dim(Res("PocBrush"), 0.9), 1); _pocPen.Freeze();
    }

    /// <summary>Pędzel tekstu komórki: ton (zwykły / imbalance kupna / sprzedaży / POC / zero) × przezroczystość (0..4).</summary>
    private Brush TextBrushFor(int tone, int alphaQ)
    {
        var q = Math.Clamp(alphaQ, 0, 4);
        var idx = tone * 5 + q;
        if (_textBrushes[idx] is { } b) return b;
        var (key, op) = tone switch
        {
            ToneBuy => ("ImbBuyBrush", 1.0), ToneSell => ("ImbSellBrush", 1.0), TonePoc => ("TextBrush", 1.0),
            ToneZero => ("MutedBrush", 0.45), _ => ("TextSoftBrush", 0.88),
        };
        return _textBrushes[idx] = Dim(Res(key), op * q / 4.0);
    }

    // Tekst komórek: GlyphRun zamiast FormattedText (kilkanaście razy szybszy — komórek jest tysiące na klatkę)
    private GlyphTypeface? _gt;
    private bool _gtTried;
    private readonly Dictionary<string, (ushort[] Glyphs, double[] Adv, double Width)> _glyphCache = [];

    private bool GlyphsReady()
    {
        if (!_gtTried) { _gtTried = true; _face.TryGetGlyphTypeface(out _gt); }
        return _gt is not null;
    }

    private (ushort[] Glyphs, double[] Adv, double Width) GlyphInfo(string s)
    {
        if (_glyphCache.TryGetValue(s, out var v)) return v;
        var map = _gt!.CharacterToGlyphMap;
        var g = new ushort[s.Length]; var adv = new double[s.Length]; double w = 0;
        for (var i = 0; i < s.Length; i++)
        {
            g[i] = map.TryGetValue(s[i], out var gi) ? gi : (map.TryGetValue('?', out var q) ? q : (ushort)0);
            adv[i] = _gt.AdvanceWidths[g[i]];
            w += adv[i];
        }
        return _glyphCache[s] = (g, adv, w);
    }

    /// <summary>Wszystkie napisy klatki w kilku GlyphRun (po jednym na rozmiar i przezroczystość): każdy znak ma własne przesunięcie od początku układu.</summary>
    private void DrawAllGlyphs(DrawingContext dc, List<(string Text, double Size, int AlphaQ, int Tone, double X, double Y)> texts)
    {
        if (texts.Count == 0 || !GlyphsReady()) return;
        var dpi = (float)VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var grp in texts.GroupBy(t => (t.Size, t.AlphaQ, t.Tone)))
        {
            var glyphs = new List<ushort>(); var adv = new List<double>(); var offs = new List<Point>();
            foreach (var t in grp)
            {
                var (g, a, _) = GlyphInfo(t.Text);
                var x = t.X;
                for (var i = 0; i < g.Length; i++)
                {
                    glyphs.Add(g[i]); adv.Add(0);
                    offs.Add(new Point(x, -t.Y));   // v dodatnie = w górę, początek układu w (0,0)
                    x += a[i] * grp.Key.Size;
                }
            }
            var run = new GlyphRun(_gt, 0, false, grp.Key.Size, dpi, glyphs, new Point(0, 0), adv, offs, null, null, null, null, null);
            dc.DrawGlyphRun(TextBrushFor(grp.Key.Tone, grp.Key.AlphaQ), run);
        }
    }

    private double TextWidth(string s, double size) => GlyphsReady() ? GlyphInfo(s).Width * size : s.Length * size * 0.58;

    private void DrawGlyphs(DrawingContext dc, string s, double size, int alphaQ, double x, double baseline)
    {
        if (!GlyphsReady()) return;
        var (g, adv, _) = GlyphInfo(s);
        var scaled = new double[adv.Length];
        for (var i = 0; i < adv.Length; i++) scaled[i] = adv[i] * size;
        var run = new GlyphRun(_gt, 0, false, size, (float)VisualTreeHelper.GetDpi(this).PixelsPerDip, g, new Point(x, baseline), scaled, null, null, null, null, null, null);
        dc.DrawGlyphRun(TextBrushFor(ToneText, alphaQ), run);
    }

    // ───────────────────────── rysowanie ─────────────────────────
    private sealed class Batch
    {
        private readonly StreamGeometry?[] _g = new StreamGeometry?[Kinds * Buckets];
        private readonly StreamGeometryContext?[] _c = new StreamGeometryContext?[Kinds * Buckets];
        // prostokąt czekający na zapis: sąsiednie wiersze tej samej barwy (cienkie, bez przerwy) sklejane w jeden
        private readonly (double X, double Y, double W, double H)?[] _p = new (double, double, double, double)?[Kinds * Buckets];

        public void Rect(int kind, int bucket, double x, double y, double w, double h)
        {
            var i = kind * Buckets + bucket;
            if (_p[i] is { } q && q.X == x && q.W == w)
            {
                if (y + h == q.Y) { _p[i] = (x, y, w, q.H + h); return; }
                if (q.Y + q.H == y) { _p[i] = (x, q.Y, w, q.H + h); return; }
            }
            if (_p[i] is { } old) Write(i, old.X, old.Y, old.W, old.H);
            _p[i] = (x, y, w, h);
        }

        private void Write(int i, double x, double y, double w, double h)
        {
            if (_c[i] is null) { _g[i] = new StreamGeometry(); _c[i] = _g[i]!.Open(); }
            var c = _c[i]!;
            c.BeginFigure(new Point(x, y), true, true);
            c.LineTo(new Point(x + w, y), false, false);
            c.LineTo(new Point(x + w, y + h), false, false);
            c.LineTo(new Point(x, y + h), false, false);
        }

        public void Flush(DrawingContext dc, Func<int, int, Brush> brush)
        {
            for (var k = 0; k < Kinds; k++)
                for (var b = 0; b < Buckets; b++)
                {
                    var i = k * Buckets + b;
                    if (_p[i] is { } q) { Write(i, q.X, q.Y, q.W, q.H); _p[i] = null; }
                    if (_c[i] is null) continue;
                    _c[i]!.Close(); _g[i]!.Freeze();
                    dc.DrawGeometry(brush(k, b), null, _g[i]);
                }
        }
    }

    private static bool IsBidAsk(FootprintSettings s) => (s.LeftOn && s.Left == FpField.BidAsk) || (s.RightOn && s.Right == FpField.BidAsk);

    /// <summary>Zakresy poziome komórek świecy: lewa i prawa połowa (jedna, gdy włączona tylko jedna strona).</summary>
    private void CellRegions(int i, FootprintSettings s, out double lx0, out double lx1, out double rx0, out double rx1, out double ax0, out double ax1)
    {
        var slotL = XCenter(i) - _barW / 2; var bw = FpBarWidth();
        double x0 = slotL + 2, x1 = slotL + _barW - 2, gap = 2;
        double cc = slotL + _barW / 2;
        switch (s.BarPlacement)
        {
            case FpPlacement.Left: x0 += bw + 3; break;
            case FpPlacement.Right: x1 -= bw + 3; break;
        }
        ax0 = x0; ax1 = x1;
        if (s.BarPlacement == FpPlacement.Centered)
        {
            lx0 = slotL + 2; lx1 = cc - bw / 2 - gap; rx0 = cc + bw / 2 + gap; rx1 = slotL + _barW - 2;
            ax0 = lx0; ax1 = rx1;
        }
        else { var mid = Math.Round((x0 + x1) / 2); lx0 = x0; lx1 = mid - 1; rx0 = mid; rx1 = x1; }   // 1 px tła między stronami
    }

    private void DrawFootprintBack(DrawingContext dc, FpFrame fp, double pw, double ph, double lo, double hi, int first, int last)
    {
        EnsureFpTools();
        var s = fp.S; var tick = _inst!.TickSize;
        dc.PushOpacity(fp.T);

        // strefy stacked imbalance: od komórek świecy, w której powstały, do świecy, która je przecięła (żywe: do prawej krawędzi);
        // ledwie widoczne wypełnienie + cienkie krawędzie, żeby nie wyglądały jak pas przez wykres
        foreach (var z in fp.Zones)
        {
            CellRegions(z.Candle, s, out _, out _, out _, out _, out var zx0, out var zx1);
            var xl = Math.Round(zx0); var xo = Math.Round(zx1);
            var xr = z.Alive ? pw : Math.Round(XCenter(z.EndCandle) - _barW / 2);
            if (xr < 0 || xl > pw) continue;
            var top = Math.Round(Math.Max(0, Y(z.PriceHigh + tick / 2, lo, hi, ph))); var bot = Math.Round(Math.Min(ph, Y(z.PriceLow - tick / 2, lo, hi, ph)));
            if (bot < 0 || top > ph || xr <= xl) continue;
            var hgt = Math.Max(1, bot - top);
            // przedłużenie w prawo (do przecięcia): samo ledwie widoczne wypełnienie, bez krawędzi
            if (xr > xo) dc.DrawRectangle(z.Buy ? _zoneBuy : _zoneSell, null, new Rect(Math.Max(0, xo), top, Math.Min(pw, xr) - Math.Max(0, xo), hgt));
            // w świecy, w której powstała: obrys przy krawędzi komórek
            var edge = z.Buy ? _zoneBuyEdge : _zoneSellEdge;
            if (xo > 0 && xl < pw)
            {
                dc.DrawRectangle(edge, null, new Rect(xl, top, xo - xl, 1));
                if (hgt > 2) dc.DrawRectangle(edge, null, new Rect(xl, top + hgt - 1, xo - xl, 1));
            }
        }

        var batch = new Batch();
        // liczby: dopiero gdy komórka ma ≥ 8 px, pojawiają się płynnie do 10 px (wcześniej sama mapa kolorów)
        var textOn = fp.CellH >= 8;
        var alphaQ = ForceCells ? 4 : (int)Math.Round(Smooth((fp.CellH - 8) / 2) * 4);
        var bidAsk = IsBidAsk(s);
        var both = s.LeftOn && s.RightOn && !bidAsk;
        // Bid × Ask wolumenu: wiersz kolorowany jak „po delcie” — barwa = kto przeważył na poziomie, jasność = wolumen poziomu
        var rowMode = both && s.Left is FpField.SellVolume or FpField.BuyVolume && s.Right is FpField.SellVolume or FpField.BuyVolume;

        for (var i = first; i <= last; i++)
        {
            if (fp.Bar(i) is not { } f || f.Levels.Length == 0) continue;
            var an = fp.Analysis(i)!;
            CellRegions(i, s, out var lx0, out var lx1, out var rx0, out var rx1, out var ax0, out var ax1);
            var cellsW = ax1 - ax0;
            if (cellsW < 4) continue;

            // candle zone: ledwie widoczny korpus świecy (open–close) pod komórkami
            if (s.CandleZone)
            {
                ref readonly var k = ref _c[i];
                var yo = Y(k.Open, lo, hi, ph); var yc = Y(k.Close, lo, hi, ph);
                var top = Math.Floor(Math.Min(yo, yc)); var bot = Math.Max(Math.Floor(Math.Max(yo, yc)), top + 1);
                batch.Rect(k.Close >= k.Open ? KZoneUp : KZoneDn, 1, ax0, top, ax1 - ax0, bot - top);
            }

            // Value Area: cienka linia z boku komórek (nie wypełnienie)
            if (s.VaOn && an.VaLowPos >= 0)
            {
                var top = Math.Round(Y((f.Levels[an.VaHighPos].Idx + f.Step) * tick - tick / 2, lo, hi, ph));
                var bot = Math.Round(Y(f.Levels[an.VaLowPos].Idx * tick - tick / 2, lo, hi, ph));
                if (bot > 0 && top < ph)
                {
                    var edgeX = s.BarPlacement == FpPlacement.Right ? ax0 - 2 : ax1 + 1;
                    fp.VaLines.Add(new Rect(edgeX, top, 1, Math.Max(1, bot - top - 1)));
                }
            }

            // wartości komórek: skala koloru względem maksimum świecy albo widoku
            var fl = s.Left; var fr = s.Right;
            double maxL = s.MaxMode == 1 ? fp.Max.GetValueOrDefault(fl) : FieldMax(f, fl);
            double maxR = s.MaxMode == 1 ? fp.Max.GetValueOrDefault(fr) : FieldMax(f, fr);
            var maxV = s.MaxMode == 1 ? fp.Max.GetValueOrDefault(FpField.Volume) : FieldMax(f, FpField.Volume);
            if (bidAsk) { var bm = s.MaxMode == 1 ? fp.Max.GetValueOrDefault(FpField.BidAsk) : FieldMax(f, FpField.BidAsk); maxL = maxR = bm; }

            // rozmiar tekstu dla świecy: z wysokości komórki (z oddechem) i szerokości połowy
            var halfW = both ? Math.Min(lx1 - lx0, rx1 - rx0) : cellsW;
            var maxChars = 1;
            if (textOn)
                maxChars = bidAsk ? 2 * Digits(FieldMax(f, FpField.BidAsk)) + 3
                    : Math.Max(s.LeftOn ? Digits(FieldMax(f, fl)) + (fl is FpField.Delta or FpField.DeltaPercent ? 1 : 0) : 0, s.RightOn ? Digits(FieldMax(f, fr)) + (fr is FpField.Delta or FpField.DeltaPercent ? 1 : 0) : 0);
            var fs = ClusterView.CellFontSize(fp.CellH, halfW, maxChars);
            var drawText = textOn && fs >= 6.5 && alphaQ > 0;
            if (drawText) fs = Math.Round(fs * 2) / 2;

            for (var p = 0; p < f.Levels.Length; p++)
            {
                ref readonly var l = ref f.Levels[p];
                var bottomP = l.Idx * tick - tick / 2; var topP = bottomP + f.Step * tick;
                var yt = Y(topP, lo, hi, ph); var yb = Y(bottomP, lo, hi, ph);
                if (yb < 0 || yt > ph) continue;
                var top = Math.Round(yt); var bot = Math.Round(yb);
                var h = Math.Max(1, bot - top); var rh = h >= 9 ? h - 1 : h;   // 1 px tła między poziomami (gdy jest miejsce)
                var sellTier = an.SellTier[p]; var buyTier = an.BuyTier[p];
                var poc = s.PocOn && p == an.PocPos;

                if (bidAsk)
                {
                    var mid = Math.Round((ax0 + ax1) / 2);
                    Cell(batch, KBid, sellTier, l.Sell, maxL, ax0, top, mid - ax0 - 1, rh, imbKind: KImbSell);
                    Cell(batch, KAsk, buyTier, l.Buy, maxR, mid, top, ax1 - mid, rh, imbKind: KImbBuy);
                    if (drawText) AddText(fp, $"{l.Sell} x {l.Buy}", ax0, ax1, top, rh, fs, alphaQ, poc ? TonePoc : ToneText);
                }
                else
                {
                    var rowKind = -1;
                    if (rowMode && l.Volume > 0)
                        rowKind = Math.Abs(l.Delta) < 0.12 * l.Volume ? KNeutral : l.Delta > 0 ? KAsk : KBid;   // poziom zrównoważony = szary
                    if (rowKind >= 0 && !drawText && sellTier == 0 && buyTier == 0)
                        Cell(batch, rowKind, 0, l.Volume, maxV, ax0, top, ax1 - ax0, rh, KImbBuy);   // sama mapa (bez liczb): jeden pasek na wiersz — sąsiednie się sklejają
                    else
                    {
                        if (s.LeftOn) DrawHalf(fp, batch, fl, l, sellTier, buyTier, maxL, lx0, both ? lx1 : ax1, top, rh, fs, drawText, alphaQ, poc, rowKind, maxV);
                        if (s.RightOn) DrawHalf(fp, batch, fr, l, sellTier, buyTier, maxR, both ? rx0 : ax0, both ? rx1 : ax1, top, rh, fs, drawText, alphaQ, poc, rowKind, maxV);
                    }
                }
                if (poc)
                {
                    // POC: ciepłe tło całego wiersza + ramka (rysowana nad tekstem)
                    batch.Rect(KPoc, 1, ax0, top, ax1 - ax0, rh);
                    fp.Pocs.Add(new Rect(ax0 + 0.5, top + 0.5, Math.Max(1, ax1 - ax0 - 1), Math.Max(1, rh - 1)));
                }
            }
        }
        batch.Flush(dc, FpBrush);
        dc.Pop();
    }

    private static int Digits(double v) => v < 10 ? 1 : (int)Math.Floor(Math.Log10(v)) + 1;

    private void Cell(Batch b, int kind, byte tier, double value, double max, double x, double y, double w, double h, int imbKind)
    {
        if (w <= 0) return;
        if (tier > 0) { b.Rect(imbKind, tier, x, y, w, h); return; }
        if (value == 0 || max <= 0) return;
        var r = Math.Min(1, Math.Abs(value) / max);
        b.Rect(kind, 1 + (int)(Math.Pow(r, 1.15) * 11.99), x, y, w, h);   // >1: grube poziomy wyraźnie jaśniejsze od tła
    }

    /// <summary>Jedna połowa komórki (albo cała, gdy włączona tylko jedna strona): tło wg intensywności, tekst wyśrodkowany, imbalance = kolor tekstu.</summary>
    private void DrawHalf(FpFrame fp, Batch batch, FpField fld, in FpLevel l, byte sellTier, byte buyTier, double max,
                          double x0, double x1, double top, double rh, double fs, bool drawText, int alphaQ, bool poc, int rowKind, double rowMax)
    {
        double v = FpValue.Of(fld, l);
        int kind; byte tier = 0; var imb = KImbBuy;
        switch (fld)
        {
            case FpField.SellVolume: kind = KBid; tier = sellTier; imb = KImbSell; break;
            case FpField.BuyVolume: kind = KAsk; tier = buyTier; imb = KImbBuy; break;
            case FpField.SellTrades: kind = KBid; break;
            case FpField.BuyTrades: kind = KAsk; break;
            case FpField.Delta: case FpField.DeltaPercent: kind = v > 0 ? KAsk : v < 0 ? KBid : KNeutral; break;
            default: kind = KNeutral; break;
        }
        if (rowKind >= 0) Cell(batch, rowKind, tier, l.Volume, rowMax, x0, top, x1 - x0, rh, imb);
        else Cell(batch, kind, tier, v, max, x0, top, x1 - x0, rh, imb);
        if (drawText && (v != 0 || fld is FpField.BuyVolume or FpField.SellVolume or FpField.Volume))
        {
            var tone = tier > 0 ? (imb == KImbSell ? ToneSell : ToneBuy) : poc ? TonePoc : v == 0 ? ToneZero : ToneText;
            AddText(fp, FpValue.Text(fld, l), x0, x1, top, rh, fs, alphaQ, tone);
        }
    }

    private void AddText(FpFrame fp, string txt, double x0, double x1, double top, double h, double fs, int alphaQ, int tone)
    {
        var w = TextWidth(txt, fs);
        if (w > x1 - x0 - 2) return;
        fp.Texts.Add((txt, fs, alphaQ, tone, Math.Round((x0 + x1) / 2 - w / 2), Math.Round(top + h / 2 + fs * 0.35)));
    }

    private void DrawFootprintFront(DrawingContext dc, FpFrame fp, double pw, double ph, double lo, double hi)
    {
        dc.PushOpacity(fp.T);
        DrawAllGlyphs(dc, fp.Texts);
        foreach (var r in fp.VaLines) dc.DrawRectangle(_vaLineBrush, null, r);
        foreach (var r in fp.Pocs) dc.DrawRectangle(null, _pocPen, r);
        dc.Pop();
        if (fp.Pending)
        {
            var t = Txt("Calculating footprint…", 11, _muted);
            dc.DrawText(t, new Point(10, 46));
        }
    }
}
