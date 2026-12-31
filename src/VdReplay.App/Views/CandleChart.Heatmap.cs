using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.Core.Depth;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Heatmapa księgi (e7d) pod świecami. Raster w „przestrzeni danych”: kolumna = wycinek czasu świecy (S wycinków na świecę, zależnie od szerokości),
/// wiersz = pas cen (1 px ≈ 1 wiersz, k ticków na wiersz, k = potęga 2). Raster (najwyżej 1536 × 1536) liczony raz dla zakresu z zapasem (ekran w lewo i w prawo,
/// ćwierć zakresu ceny w górę i w dół) do WriteableBitmap i rysowany jako obraz — przewijanie i zoom w obrębie zapasu nie liczą nic od nowa. W odtwarzaniu dolicza się tylko
/// kolumny od pierwszej niedomkniętej do bieżącego czasu (zwykle 1–2). Przyszłość (po czasie replaya) zostaje przezroczysta.
/// </summary>
public sealed partial class CandleChart
{
    private const int HmMaxCols = 1536, HmMaxRows = 1536;

    private sealed record HmKey(string Sym, string Iv, Core.Charting.SessionMode Mode, Core.Charting.Candle[] Buf, long TimeA, int A, int NC, int S,
        double RowTop, double Step, int Rows, string Settings, DepthStore Store);

    private HmKey? _hmKey;
    private WriteableBitmap? _hmBmp;
    private float[] _hmVal = [];      // kolumnowo: [col * rows + row]
    private byte[] _hmAsk = [];       // 1 = przeważa ask
    private int[] _hmPix = [];
    private int _hmFinal;             // pierwsza kolumna (względna), która nie jest domknięta
    private long _hmNow = long.MinValue;
    private float _hmRef;
    private uint[] _hmLutC = [], _hmLutB = [], _hmLutA = [];
    private string? _hmNote;
    /// <summary>Pomiar: pełne przeliczenia rastra i dorysowania kolumn.</summary>
    internal static int HeatBuilds, HeatUpdates;
    internal string? HeatNote => _hmNote;
    internal bool HeatHasImage => _hmBmp is not null;
    /// <summary>Pamięć rastra tego wykresu (wartości, strony, piksele, bitmapa) w bajtach.</summary>
    internal long HeatBytes => _hmVal.Length * 9L + (_hmBmp is null ? 0 : (long)_hmBmp.PixelWidth * _hmBmp.PixelHeight * 4);

    private bool ShowHeat => _ind is { Heatmap: true } && !IndOff(IndicatorRegistry.Heatmap) && _inst is not null;

    private void InitHeat()
    {
        Loaded += (_, _) => DepthHub.Changed += OnDepthChanged;
        Unloaded += (_, _) => DepthHub.Changed -= OnDepthChanged;
    }

    private void OnDepthChanged() { if (ShowHeat) { _hmKey = null; InvalidateBase(); } }

    private void DrawHeatmap(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last)
    {
        _hmNote = null;
        if (!ShowHeat) { if (_hmBmp is not null) { _hmBmp = null; _hmKey = null; _hmVal = []; _hmAsk = []; _hmPix = []; } return; }
        var sym = _inst!.DataName;
        var store = DepthHub.Store;
        var tick = _inst.TickSize;
        var now = _engine?.CursorUs ?? long.MaxValue;
        var ivUs = (long)_iv.Minutes * 60_000_000L;

        // dni widocznego zakresu: brak plików = adnotacja, bez liczenia
        var dFirst = DepthStore.UtcDay(_c[first].Time * 1_000_000L);
        var dLast = DepthStore.UtcDay(Math.Min(now, _c[last].Time * 1_000_000L + ivUs - 1));
        var anyFile = false; var loading = false;
        for (var d = dFirst; d <= dLast && d <= dFirst.AddDays(40); d = d.AddDays(1))
            if (store.FileFor(sym, d) is not null) { anyFile = true; if (store.TryGet(sym, d) is null && !DepthHub.Sync) loading |= store.IsLoading(sym, d) || store.Error(sym, d) is null; }
        if (!anyFile) { _hmNote = $"No depth data · {sym}"; _hmBmp = null; _hmKey = null; return; }

        var hs = _ind!.Heat;
        var s = 1; while (s * 2 <= _barW / 3 && s < 64) s *= 2;   // wycinek ≥ 3 px
        var k = 1; var pxPrice = (hi - lo) / Math.Max(1, ph); while (k * tick < pxPrice && k < 4096) k *= 2;
        var step = k * tick;

        var key = _hmKey;
        var need = key is null || key.Sym != sym || key.Iv != _iv.Label || key.Mode != _mode || !ReferenceEquals(key.Buf, _c) || key.S != s || key.Step != step
            || key.Settings != hs.Key() || !ReferenceEquals(key.Store, store) || first < key.A || last >= key.A + key.NC || key.A >= _n || _c[key.A].Time != key.TimeA
            || hi > key.RowTop + step / 2 || lo < key.RowTop - (key.Rows - 0.5) * step || now < _hmNow;
        if (need)
        {
            var vis = last - first + 1;
            var pad = vis;
            while ((vis + 2 * pad) * s > HmMaxCols && pad > 0) pad = Math.Max(0, pad / 2 - 1);
            while (vis * s > HmMaxCols && s > 1) s /= 2;
            var a = Math.Max(0, first - pad);
            var nc = Math.Max(1, Math.Min(vis + 2 * pad, HmMaxCols / s));
            var span = Math.Max(hi - lo, tick * 4);
            int rows;
            while (true)
            {
                rows = (int)Math.Ceiling(span * 1.5 / step) + 1;
                if (rows <= HmMaxRows) break;
                k *= 2; step = k * tick;
            }
            var mTop = Math.Ceiling((hi + span / 4) / tick);
            var rowTop = mTop * tick + tick / 2 - step / 2;
            key = new HmKey(sym, _iv.Label, _mode, _c, _c[a].Time, a, nc, s, rowTop, step, rows, hs.Key() + HeatColorKey(), store);
            BuildHeat(key, hs, now, ivUs);
            HeatBuilds++;
        }
        else if (now != _hmNow || _hmFinal < Math.Min(key!.NC, _n - key.A) * key.S)
        {
            UpdateHeat(key!, hs, now, ivUs);
            HeatUpdates++;
        }
        _hmNow = now;
        if (loading) _hmNote = "Loading depth…";
        if (_hmBmp is null) return;

        var x0 = XCenter(key!.A) - _barW / 2;
        var y0 = Y(key.RowTop + key.Step / 2, lo, hi, ph);
        var y1 = Y(key.RowTop - (key.Rows - 0.5) * key.Step, lo, hi, ph);
        var g = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(g, BitmapScalingMode.NearestNeighbor);
        using (var gc = g.Open()) gc.DrawImage(_hmBmp, new Rect(x0, y0, key.NC * _barW, Math.Max(1, y1 - y0)));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, pw, ph)));
        dc.DrawDrawing(g);
        dc.Pop();
    }

    private void DrawHeatNote(DrawingContext dc, double ph)
    {
        var y = ph - 6;
        if (_hmNote is not null)
        {
            var t = Txt(_hmNote, 11, _muted);
            y -= t.Height;
            dc.DrawText(t, new Point(8, y));
            y -= 2;
        }
        if (OrderFlowNote is { } q)
        {
            var t = Txt(q, 11, _muted);
            dc.DrawText(t, new Point(8, y - t.Height));
        }
    }

    /// <summary>Napis przy kwotowaniach (bid/ask bez agresora): footprint, delta, CVD i power trades są wyłączone — jest włączone któreś z nich.</summary>
    internal const string QuotesNote = "No trade data · quotes feed (bid/ask, no aggressor)";
    internal string? OrderFlowNote => _inst is { HasTradeData: false } && (_fps is { Enabled: true } || _ind is { Delta: true } or { Cvd: true } || _va?.PowerOn == true || _va?.Bubbles.Enabled == true || _ind is { NeedsLevels: true })
        ? QuotesNote + " — footprint, delta, CVD and power trades are off" : null;

    private void BuildHeat(HmKey key, HeatmapSettings hs, long now, long ivUs)
    {
        _hmKey = key;
        var w = key.NC * key.S; var n = w * key.Rows;
        if (_hmVal.Length != n) { _hmVal = new float[n]; _hmAsk = new byte[n]; _hmPix = new int[n]; } else { Array.Clear(_hmVal); Array.Clear(_hmAsk); }
        BuildLuts(hs);
        _hmFinal = 0;
        FillColumns(key, 0, now, ivUs);
        _hmRef = hs.Scale == HeatScale.Manual ? hs.ManualMax : DepthRaster.Percentile(_hmVal, hs.Percentile);
        if (_hmBmp is null || _hmBmp.PixelWidth != w || _hmBmp.PixelHeight != key.Rows) _hmBmp = new WriteableBitmap(w, key.Rows, 96, 96, PixelFormats.Pbgra32, null);
        WriteCols(key, hs, 0, w);
    }

    private void UpdateHeat(HmKey key, HeatmapSettings hs, long now, long ivUs)
    {
        var from = _hmFinal;
        var to = FillColumns(key, from, now, ivUs);
        if (hs.Scale == HeatScale.Auto && _hmRef <= 0) { _hmRef = DepthRaster.Percentile(_hmVal, hs.Percentile); from = 0; to = key.NC * key.S; }
        if (to > from && _hmBmp is not null) WriteCols(key, hs, from, to);
    }

    /// <summary>Liczy kolumny od <paramref name="fromCol"/> do bieżącego czasu; zwraca kolumnę za ostatnią policzoną. Ustawia <see cref="_hmFinal"/>.</summary>
    private int FillColumns(HmKey key, int fromCol, long now, long ivUs)
    {
        var rows = key.Rows; var S = key.S;
        Span<float> bid = rows <= 4096 ? stackalloc float[rows] : new float[rows];
        Span<float> ask = rows <= 4096 ? stackalloc float[rows] : new float[rows];
        var end = fromCol; var finalSet = false;
        var lastCandle = Math.Min(key.A + key.NC, _n) - 1;
        for (var i = key.A + fromCol / S; i <= lastCandle; i++)
        {
            var t0 = _c[i].Time * 1_000_000L;
            var tEnd = t0 + ivUs;
            if (i + 1 < _n) tEnd = Math.Min(tEnd, _c[i + 1].Time * 1_000_000L);
            if (tEnd <= t0) tEnd = t0 + ivUs;
            var j0 = i == key.A + fromCol / S ? fromCol % S : 0;
            for (var j = j0; j < S; j++)
            {
                var cs = t0 + (tEnd - t0) * j / S; var ce = t0 + (tEnd - t0) * (j + 1) / S;
                if (cs >= now) goto done;
                var col = (i - key.A) * S + j;
                var ceNow = Math.Min(ce, now);
                var day = DepthHub.Day(key.Sym, DepthStore.UtcDay(cs));
                var baseIx = col * rows;
                var vals = _hmVal.AsSpan(baseIx, rows); var sides = _hmAsk.AsSpan(baseIx, rows);
                vals.Clear(); sides.Clear();
                var pending = day is null && key.Store.FileFor(key.Sym, DepthStore.UtcDay(cs)) is not null && key.Store.Error(key.Sym, DepthStore.UtcDay(cs)) is null;
                if (day is not null)
                {
                    bid.Clear(); ask.Clear();
                    if (DepthRaster.Column(day, cs, ceNow, key.RowTop, key.Step, rows, bid, ask) > 0)
                        for (var r = 0; r < rows; r++)
                        {
                            var v = bid[r] + ask[r];
                            if (v <= 0) continue;
                            vals[r] = v; sides[r] = ask[r] > bid[r] ? (byte)1 : (byte)0;
                        }
                }
                end = col + 1;
                if (!finalSet && (ce > now || pending)) { _hmFinal = col; finalSet = true; }
            }
        }
    done:
        if (!finalSet) _hmFinal = end;
        return end;
    }

    private void WriteCols(HmKey key, HeatmapSettings hs, int from, int to)
    {
        var rows = key.Rows; var w = to - from;
        if (w <= 0) return;
        var refV = _hmRef > 0 ? _hmRef : 1f;
        var min = hs.MinSize;
        var sep = hs.Sides == HeatSides.Separate;
        var pix = w == key.NC * key.S ? _hmPix : new int[w * rows];
        for (var c = 0; c < w; c++)
        {
            var baseIx = (from + c) * rows;
            for (var r = 0; r < rows; r++)
            {
                var v = _hmVal[baseIx + r];
                uint px = 0;
                if (v > 0 && v >= min)
                {
                    var ix = (int)Math.Min(255, v / refV * 255);
                    px = sep ? (_hmAsk[baseIx + r] == 1 ? _hmLutA[ix] : _hmLutB[ix]) : _hmLutC[ix];
                }
                pix[r * w + c] = unchecked((int)px);
            }
        }
        _hmBmp!.WritePixels(new Int32Rect(from, 0, w, rows), pix, w * 4, 0);
    }

    /// <summary>Tablice kolorów (premultiplied BGRA) z motywu: gradient DepthLow → Mid1 → Mid2 → High oraz Bid / Ask, krycie wg ustawień.</summary>
    private string HeatColorKey() => _ind is null ? "" : string.Concat(_ind.Colors.Where(kv => kv.Key.StartsWith("heatmap.", StringComparison.Ordinal)).OrderBy(kv => kv.Key).Select(kv => "|" + kv.Key + kv.Value));

    private void BuildLuts(HeatmapSettings hs)
    {
        Color C(string slot, string k) => _ind?.ColorOf(slot) is { } hex && ProfileColor.TryParse(hex, out var r, out var g, out var b) ? Color.FromRgb(r, g, b)
            : Application.Current?.TryFindResource(k) is Color c ? c : Colors.Transparent;
        Color[] stops = [C("heatmap.low", "DepthLowColor"), C("heatmap.mid1", "DepthMid1Color"), C("heatmap.mid2", "DepthMid2Color"), C("heatmap.high", "DepthHighColor")];
        var bidC = C("heatmap.bid", "DepthBidColor"); var askC = C("heatmap.ask", "DepthAskColor");
        var op = hs.Opacity / 100.0;
        _hmLutC = new uint[256]; _hmLutB = new uint[256]; _hmLutA = new uint[256];
        for (var i = 0; i < 256; i++)
        {
            var n = i / 255.0;
            var pos = n * (stops.Length - 1); var si = Math.Min(stops.Length - 2, (int)pos); var f = pos - si;
            var a = stops[si]; var b = stops[si + 1];
            double R = a.R + (b.R - a.R) * f, G = a.G + (b.G - a.G) * f, B = a.B + (b.B - a.B) * f;
            _hmLutC[i] = Pack(R, G, B, op * (0.35 + 0.65 * n));
            var al = op * (0.12 + 0.88 * Math.Sqrt(n));
            _hmLutB[i] = Pack(bidC.R, bidC.G, bidC.B, al);
            _hmLutA[i] = Pack(askC.R, askC.G, askC.B, al);
        }
    }

    private static uint Pack(double r, double g, double b, double alpha)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        var A = (uint)Math.Round(alpha * 255);
        uint P(double v) => (uint)Math.Round(Math.Clamp(v, 0, 255) * alpha);
        return (A << 24) | (P(r) << 16) | (P(g) << 8) | P(b);
    }
}
