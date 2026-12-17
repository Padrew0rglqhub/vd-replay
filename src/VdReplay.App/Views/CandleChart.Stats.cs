using System.Windows;
using System.Windows.Media;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>Time statistics: wiersze pod świecami (jedna kolumna tabeli = jedna świeca), nazwa wiersza po prawej, w osi ceny. Dane z tego samego źródła co footprint (w replayu do T).</summary>
public sealed partial class CandleChart
{
    /// <summary>Wysokość wiersza tabeli (ustawienie użytkownika, przeciąganie górnej krawędzi).</summary>
    private double StatRowH => Math.Clamp(_va?.TimeStats.RowHeight ?? TimeStatsSettings.DefaultRowHeight, TimeStatsSettings.MinRowHeight, TimeStatsSettings.MaxRowHeight);
    /// <summary>Największa czcionka liczb przy obecnej wysokości wiersza (16 px → 10 px jak dotąd).</summary>
    private double StatMaxFont => Math.Round(StatRowH * 0.625 * 2) / 2;

    /// <summary>Górna krawędź tabeli pod punktem (chwyt jak rozdzielacz podokna).</summary>
    private bool StatsEdgeAt(Point p) => StatsH > 0 && Math.Abs(p.Y - (PriceH + 0.5)) <= DividerGrip;

    private bool _statResizing;
    private double _statResizeStartY, _statResizeStartRow;

    private void ResizeStats(double mouseY)
    {
        var rows = Math.Max(1, _va!.TimeStats.Visible.Count);
        var totalStart = rows * _statResizeStartRow;
        _va.TimeStats.RowHeight = Math.Clamp(Math.Round((totalStart + (_statResizeStartY - mouseY)) / rows), TimeStatsSettings.MinRowHeight, TimeStatsSettings.MaxRowHeight);
        InvalidateBase();
    }
    private PaneDataCvd? _statCvd;
    private string _statCvdKey = "";

    private sealed record PaneDataCvd(int From, CvdBar[] C);

    /// <summary>Wysokość paska statystyk (0 = wyłączony); cena zachowuje co najmniej 130 px.</summary>
    private double StatsH
    {
        get
        {
            if (_va?.TimeStats is not { Enabled: true } t || t.Columns.Count == 0 || _feed is null || Tk && Vt is null) return 0;
            return Math.Min(t.Visible.Count * StatRowH + 1, Math.Max(0, ActualHeight - TimeAxisH - 130));
        }
    }

    private void DrawGlyphsBrush(DrawingContext dc, string s, double size, Brush b, double x, double baseline)
    {
        if (!GlyphsReady()) return;
        var (g, adv, _) = GlyphInfo(s);
        var scaled = new double[adv.Length];
        for (var i = 0; i < adv.Length; i++) scaled[i] = adv[i] * size;
        dc.DrawGlyphRun(b, new GlyphRun(_gt, 0, false, size, (float)VisualTreeHelper.GetDpi(this).PixelsPerDip, g, new Point(x, baseline), scaled, null, null, null, null, null, null));
    }

    private void DrawTimeStats(DrawingContext dc, double pw, double ph, int first, int last)
    {
        if (_va?.TimeStats is not { Enabled: true } t || t.Columns.Count == 0 || _feed is null || _inst is null) return;
        var h = StatsH; if (h <= 0) return;
        var step = _fps is { Enabled: true } ? _fps.CustomStep : 1;
        // History: komórki tylko dla świec od granicy (starsze kolumny puste)
        first = Math.Max(first, HistIndex(t.History));
        var pend = false; FootprintBar?[] bars = [];
        if (last >= first) bars = _feed.Get(_c, _n, first, last, _iv, _mode, step, _engine, out pend, Vt);
        if (pend) _vaPending = true;
        CvdBar[]? cvd = null; var cvdFrom = first;
        if (t.Has(StatCol.CumulativeDelta) && (_m1.Length > 0 || Tk && Vt is not null))
        {
            var key = $"{first}|{last}|{_n}|{_engine?.CursorUs ?? 0}|{_iv}|{_mode}|{_m1.Length}|{Vt?.Count ?? 0}";
            if (key != _statCvdKey)
            {
                var (_, c) = Vt is { } vtc ? DeltaSeries.ComputeTick(_c, first, last, vtc, _inst, CvdReset.TradingDay)
                                           : DeltaSeries.Compute(_c, first, last, _m1, _firstTick, _iv, _mode, _inst, CvdReset.TradingDay, _engine);
                _statCvd = new PaneDataCvd(first, c); _statCvdKey = key;
            }
            cvd = _statCvd?.C; cvdFrom = _statCvd?.From ?? first;
        }

        dc.DrawLine(_linePen, new Point(0, ph + 0.5), new Point(pw + AxisW, ph + 0.5));
        dc.PushClip(new RectangleGeometry(new Rect(0, ph + 1, pw, h - 1)));
        var cols = t.Visible;
        var nb = last - first + 1;
        // wartości i teksty liczone raz na klatkę (do wyboru czcionki i do rysowania)
        nb = Math.Max(nb, 0);
        var vals = new double[cols.Count * nb]; var strs = _barW >= 22 ? new string?[cols.Count * nb] : null;
        double widest = 0;
        for (var r = 0; r < cols.Count; r++)
            for (var i = first; i <= last; i++)
            {
                if (bars[i - first] is not { } b0) continue;
                var v = vals[r * nb + i - first] = Val(cols[r], b0, i);
                if (strs is null) continue;
                var s = strs[r * nb + i - first] = TimeStatsCalc.Text(cols[r], v);
                widest = Math.Max(widest, TextWidth(s, 10));
            }
        // jedna czcionka dla całej tabeli: 10 px, mniejsza tylko gdy najszersza liczba się nie mieści
        var maxF = StatMaxFont;
        var fsz = widest > 0 ? Math.Clamp(Math.Floor((_barW - 6) / widest * 10 * 2) / 2, Math.Min(8, maxF), maxF) : maxF;
        var zebra = VaBrushOf("TextSoftBrush", 0.025); var negText = VaBrushOf("DangerBrush", 0.9); var plainText = VaBrushOf("TextSoftBrush", 0.85);
        // oddalenie: tła komórek w pikselach (jedna bitmapa zamiast prostokąta na każdą świecę w każdym wierszu)
        var cellPx = _barW < BitmapCandleBarW && !VectorCandlesOnly && _statPx.Begin(this, 0, ph + 1, pw, h - 1) ? _statPx : null;
        var askC = ((SolidColorBrush)Res("FpAskBrush")).Color; var bidC = ((SolidColorBrush)Res("FpBidBrush")).Color;
        for (var r = 0; r < cols.Count; r++)
        {
            var col = cols[r]; var y = ph + 1 + r * StatRowH;
            if (y + StatRowH > ph + h + 0.5) break;
            if (r > 0) dc.DrawLine(_gridPen, new Point(0, y), new Point(pw, y));
            if (r % 2 == 1) dc.DrawRectangle(zebra, null, new Rect(0, y + 1, pw, StatRowH - 1));   // delikatna zebra
            var signed = TimeStatsCalc.IsSigned(col);
            // tło (ChartBarStatisticRenderer): skala z najmniejszej i największej wartości wiersza wśród WIDOCZNYCH świec;
            // bez znaku: min = bez koloru, max = pełny; ze znakiem: plusy 0..max (zielono), minusy 0..min (czerwono), osobno; pełny = 50 % krycia koloru motywu
            const double FullOpacity = 0.5;
            var tintKey = TimeStatsCalc.IsTradeCount(col) ? "StatTradesBrush" : "StatVolumeBrush";
            var tintC = ((SolidColorBrush)Res(tintKey)).Color;
            double min = double.MaxValue, max = double.MinValue;
            for (var i = first; i <= last; i++)
                if (bars[i - first] is not null) { var vv = vals[r * nb + i - first]; if (vv < min) min = vv; if (vv > max) max = vv; }
            for (var i = first; i <= last; i++)
            {
                if (bars[i - first] is null) continue;
                var v = vals[r * nb + i - first];
                var x0 = XCenter(i) - _barW / 2;
                var brush = signed ? (v > 0 ? _up : v < 0 ? negText : _muted) : plainText;
                if (max > min)
                {
                    double f; string key; Color c;
                    if (!signed) { f = (v - min) / (max - min); key = tintKey; c = tintC; }
                    else if (v > 0 && max > 0) { f = v / max; key = "FpAskBrush"; c = askC; }
                    else if (v < 0 && min < 0) { f = v / min; key = "FpBidBrush"; c = bidC; }
                    else { f = 0; key = ""; c = default; }
                    var q = Math.Round(FullOpacity * Math.Clamp(f, 0, 1), 2);
                    if (q > 0)
                    {
                        if (cellPx is not null) cellPx.Fill(Math.Round(x0) + 1, y + 1, Math.Max(1, Math.Round(_barW) - 1), StatRowH - 2, PixelCanvas.Pbgra(c, q));
                        else dc.DrawRectangle(VaBrushOf(key, q), null, new Rect(Math.Round(x0) + 1, y + 1, Math.Max(1, Math.Round(_barW) - 1), StatRowH - 2));
                    }
                }
                if (strs?[r * nb + i - first] is not { } s) continue;
                var tw = TextWidth(s, fsz);
                if (tw > _barW - 3) continue;
                DrawGlyphsBrush(dc, s, fsz, brush, Math.Round(x0 + (_barW - tw) / 2), Math.Round(y + StatRowH / 2 + fsz * 0.36));
            }
        }
        cellPx?.Draw(dc);
        dc.Pop();
        for (var r = 0; r < cols.Count; r++)
        {
            var y = ph + 1 + r * StatRowH;
            if (y + StatRowH > ph + h + 0.5) break;
            var nt = Txt(TimeStatsCalc.Name(cols[r]), Math.Min(maxF, 14), _muted);
            dc.DrawText(nt, new Point(pw + 8, y + (StatRowH - nt.Height) / 2));
        }

        double Val(StatCol col, VdReplay.Core.OrderFlow.FootprintBar b, int i)
        {
            long cum = 0;
            if (col == StatCol.CumulativeDelta && cvd is not null && i - cvdFrom >= 0 && i - cvdFrom < cvd.Length) cum = cvd[i - cvdFrom].Close;
            return TimeStatsCalc.Value(col, b, cum);
        }
    }

    private (int From, int N, long Max) _volMax = (-1, -1, 0);

    /// <summary>Największy wolumen świecy w [from, n) — raz na (początek, liczbę świec), nie co klatkę (przy 1 mln świec skan co klatkę był wyraźnym kosztem).</summary>
    private long FullVolumeMax(int from)
    {
        if (_volMax.From == from && _volMax.N == _n) return _volMax.Max;
        long mx = 0;
        for (var i = from; i < _n; i++) if (_c[i].Volume > mx) mx = _c[i].Volume;
        _volMax = (from, _n, mx);
        return mx;
    }

    private Brush VaBrushOf(string key, double q) => VaBrush(key, q);
    private readonly PixelCanvas _statPx = new();

    /// <summary>Time histogram: słupek na świecę u dołu wykresu, wysokość pasa = HeightPercent obszaru ceny.</summary>
    private void DrawTimeHistogram(DrawingContext dc, TimeHistSettings t, double pw, double ph, int first, int last)
    {
        // History: słupki tylko od granicy; starsze świece mają zwykłe słupki wolumenu (jeśli włączone)
        var hIdx = HistIndex(t.History);
        if (hIdx > first && ShowVolume) DrawVolume(dc, pw, ph, first, Math.Min(last, hIdx - 1));
        first = Math.Max(first, hIdx);
        if (last < first) return;
        var band = ph * t.HeightPercent / 100.0;
        FootprintBar?[]? bars = null;
        if (t.Field != VaField.Volume && _feed is not null)
        {
            bars = _feed.Get(_c, _n, first, last, _iv, _mode, _fps is { Enabled: true } ? _fps.CustomStep : 1, _engine, out var pend, Vt);
            if (pend) _vaPending = true;
        }
        double V(int i)
        {
            if (t.Field == VaField.Volume) return _c[i].Volume;
            if (bars is null || bars[i - first] is not { } b) return 0;
            return t.Field switch { VaField.BuyVolume => b.Buy, VaField.SellVolume => b.Sell, VaField.Delta => b.Delta, VaField.Trades => b.Trades, _ => b.Volume };
        }
        double max = 1;
        if (t.Field == VaField.Volume && t.FullHistory) max = Math.Max(max, FullVolumeMax(hIdx));
        else for (var i = first; i <= last; i++) max = Math.Max(max, Math.Abs(V(i)));
        var bw = Math.Max(1, Math.Round(_barW * 0.62));
        var up = new StreamGeometry(); var dn = new StreamGeometry();
        using (var cu = up.Open()) using (var cd = dn.Open())
            for (var i = first; i <= last; i++)
            {
                var v = V(i); var a = Math.Abs(v);
                if (a <= 0) continue;
                var bh = Math.Max(1, a / max * band);
                var x = Math.Round(XCenter(i) - bw / 2);
                var positive = t.Field switch { VaField.Delta => v > 0, VaField.SellVolume => false, VaField.BuyVolume => true, _ => _c[i].Close >= _c[i].Open };
                var ctx = positive ? cu : cd;
                ctx.BeginFigure(new Point(x, ph), true, true);
                ctx.LineTo(new Point(x, ph - bh), false, false); ctx.LineTo(new Point(x + bw, ph - bh), false, false); ctx.LineTo(new Point(x + bw, ph), false, false);
            }
        up.Freeze(); dn.Freeze();
        // delta / strony: przygaszona zieleń i czerwień jak w komórkach footprintu; wolumen: jak słupki wolumenu
        var sided = t.Field is VaField.Delta or VaField.BuyVolume or VaField.SellVolume;
        dc.DrawGeometry(sided ? VaBrushOf("FpAskBrush", 0.42) : _upDim, null, up);
        dc.DrawGeometry(sided ? VaBrushOf("FpBidBrush", 0.42) : _downDim, null, dn);
        dc.DrawRectangle(VaBrushOf("LineBrush", 1), null, new Rect(0, Math.Round(ph - band), pw, 1));   // granica pasa histogramu
    }
}
