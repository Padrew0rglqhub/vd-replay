using System.Windows;
using System.Windows.Media;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Oddalony wykres: świece malowane w pikselach do jednej bitmapy zamiast tysięcy figur. Pomiar 11.12 (okno 3440 px): sam zapis figur ~1 ms,
/// ale wątek renderujący WPF potrzebował ~33 ms na klatkę przy ≥ 2 000 świec; bez świec 16,7 ms. Bitmapa = jeden obraz do skopiowania.
/// Wygląd jak w wersji wektorowej: współrzędne już są wyrównane do pikseli (korpus, obramowanie 1 px, knot 1 px).
/// </summary>
public sealed partial class CandleChart
{
    /// <summary>Od tej szerokości świecy (px) w dół świece idą przez bitmapę; szersze = figury (mało świec, wektor wygląda tak samo).</summary>
    private static readonly double BitmapCandleBarW = double.TryParse(Environment.GetEnvironmentVariable("VDR_BMPBARW"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 6;

    private readonly PixelCanvas _candlePx = new(), _volumePx = new();
    private readonly Dictionary<string, PixelCanvas> _panePx = [];

    private bool DrawCandlesBitmap(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last)
    {
        if (!_candlePx.Begin(this, 0, 0, pw, ph)) return true;
        var cs = _opt?.Candles ?? DefaultCandles;
        int C(string? hex, string key) => PixelCanvas.Pbgra(OptBrush(hex, key));
        int upBody = C(cs.UpBody, "CandleUpBodyBrush"), dnBody = C(cs.DownBody, "CandleDownBodyBrush");
        int upBrd = C(cs.UpBorder, "CandleUpBorderBrush"), dnBrd = C(cs.DownBorder, "CandleDownBorderBrush");
        int upWick = C(cs.UpWick, "CandleUpWickBrush"), dnWick = C(cs.DownWick, "CandleDownWickBrush");
        var px = _candlePx;
        void Fill(double x, double y, double w, double h, int col) => px.Fill(x, y, w, h, col);

        if (_barW < ColumnModeBarW)
        {
            foreach (var col in Columns(first, last, pw))
            {
                var top = Math.Floor(Y(col.High, lo, hi, ph)); var bot = Math.Max(Math.Floor(Y(col.Low, lo, hi, ph)) + 1, top + 1);
                Fill(col.Col, top, 1, bot - top, col.Up ? upBody : dnBody);
            }
        }
        else
        {
            var bw = Math.Max(1, Math.Round(_barW * 0.7));
            if (bw > 2 && bw % 2 == 0) bw -= 1;
            for (var i = first; i <= last; i++)
            {
                ref readonly var k = ref _c[i];
                var upC = k.Close >= k.Open;
                var cxPix = Math.Floor(XCenter(i));   // kolumna knota (wektorowo linia w cx + 0,5)
                var yh = Math.Round(Y(k.High, lo, hi, ph)); var yl = Math.Round(Y(k.Low, lo, hi, ph) + 1);   // jak linia 1 px bez wygładzania
                if (cs.Wick || bw <= 1) Fill(cxPix, yh, 1, Math.Max(1, yl - yh), cs.Wick ? (upC ? upWick : dnWick) : (upC ? upBody : dnBody));
                if (bw <= 1) continue;
                var yo = Y(k.Open, lo, hi, ph); var yc = Y(k.Close, lo, hi, ph);
                var top = Math.Floor(Math.Min(yo, yc)); var bot = Math.Max(Math.Floor(Math.Max(yo, yc)), top + 1);
                var left = Math.Floor(cxPix + 0.5 - bw / 2 + 0.5);
                var h = bot - top;
                if (cs.Body) Fill(left, top, bw, h, upC ? upBody : dnBody);
                if (cs.Borders)
                {
                    var b = upC ? upBrd : dnBrd;
                    if (bw >= 3 && h >= 3)
                    {
                        Fill(left, top, bw, 1, b); Fill(left, bot - 1, bw, 1, b);
                        Fill(left, top, 1, h, b); Fill(left + bw - 1, top, 1, h, b);
                    }
                    else Fill(left, top, bw, h, b);
                }
            }
        }

        px.Draw(dc);
        return true;
    }

    /// <summary>Słupki wolumenu w pikselach (pas na dole wykresu); kolumny jak w wersji wektorowej.</summary>
    private void DrawVolumeBitmap(DrawingContext dc, double pw, double ph, int first, int last, long vmax, double maxH)
    {
        var band = Math.Ceiling(maxH) + 1;
        if (!_volumePx.Begin(this, 0, ph - band, pw, band)) return;
        int up = PixelCanvas.Pbgra(IndBrush("volume.up", "AccentBrush", 0.38)), dn = PixelCanvas.Pbgra(IndBrush("volume.down", "DownBrush", 0.38));
        if (_barW < ColumnModeBarW)
        {
            foreach (var col in Columns(first, last, pw))
            {
                if (col.MaxVolume <= 0) continue;
                var bh = Math.Max(1, col.MaxVolume / (double)vmax * maxH);
                _volumePx.Fill(col.Col, ph - bh, 1, bh, col.Up ? up : dn);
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
                _volumePx.Fill(Math.Round(XCenter(i) - bw / 2), ph - bh, bw, bh, k.Close >= k.Open ? up : dn);
            }
        }
        _volumePx.Draw(dc);
    }

    /// <summary>Warstwa pikseli podokna (Delta / CVD) — osobna na każde podokno.</summary>
    private PixelCanvas PanePixels(string id) => _panePx.TryGetValue(id, out var p) ? p : _panePx[id] = new PixelCanvas();
}
