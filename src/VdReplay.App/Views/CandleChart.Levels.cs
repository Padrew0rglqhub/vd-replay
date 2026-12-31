using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>Poziomy ceny: DAY/WEEK/MONTH/PREVIOUS … OPEN/HIGH/MIDDLE/LOW/CLOSE liczone z M1 (w replayu tylko do T).</summary>
public sealed partial class CandleChart
{
    // ───────────────────────── poziomy ceny ─────────────────────────
    private (M1Bar[] M1, long Cut, LevelsSession By, string Inst, int Mask)? _lvKey;
    private LevelSet? _lvClosed;
    private Brush? _lvBack;

    /// <summary>Poziomy do pokazania: minuty zamknięte przed kursorem replaya (cache na minutę) + otwarta minuta z ticków. Poza replayem — całe M1 wykresu. Nigdy nic po T.</summary>
    internal LevelSet? CurrentLevels(ChartOptions o)
    {
        if (_inst is null || _m1.Length == 0) return null;
        var periods = new List<LevelPeriod>();
        foreach (var d in PriceLevelDefs.All) if (o.Level(d).Enabled && !periods.Contains(d.Period)) periods.Add(d.Period);
        if (periods.Count == 0) return null;
        var mask = periods.Aggregate(0, (a, p) => a | 1 << (int)p);
        var cut = _engine is { Initialized: true } e ? Math.Max(0, e.CursorUs) / 1_000_000L / 60 * 60 : long.MaxValue;
        var key = (_m1, cut, o.LevelsBy, _inst.UiName, mask);
        if (_lvKey is not { } k || !ReferenceEquals(k.M1, _m1) || k.Cut != cut || k.By != o.LevelsBy || k.Inst != _inst.UiName || k.Mask != mask)
        {
            _lvClosed = PriceLevels.Compute(_m1, cut, o.LevelsBy, _inst, periods);
            _lvKey = key;
        }
        return PriceLevels.WithPartial(_lvClosed!, _engine is { Initialized: true } en ? en.Partial : null, o.LevelsBy, _inst);
    }

    private static int PriceDecimals(double tick)
    {
        var d = 0;
        while (d < 4 && Math.Abs(tick * Math.Pow(10, d) - Math.Round(tick * Math.Pow(10, d))) > 1e-9) d++;
        return d;
    }

    /// <summary>Linie i/albo etykiety poziomów. W trybie „w tle” linie idą pod świece, a etykiety osobnym przebiegiem nad nie (żeby były czytelne); układ etykiet jest ten sam w obu przebiegach.</summary>
    private void DrawPriceLevels(DrawingContext dc, double pw, double ph, double lo, double hi, bool lines = true, bool labels = true)
    {
        if (_opt is not { AnyLevel: true } o || _inst is null || _n == 0 || CurrentLevels(o) is not { } set) return;
        var dec = PriceDecimals(_inst.TickSize);
        _lvBack ??= Dim(_bg, 0.8);
        var taken = new List<Rect>();
        foreach (var d in PriceLevelDefs.All)
        {
            var s = o.Level(d);
            if (!s.Enabled || !set.TryGet(d, out var price, out var startSec)) continue;
            var y0 = Y(price, lo, hi, ph);
            if (y0 < -1 || y0 > ph + 1) continue;
            var y = Floor05(y0);
            // linia od początku bieżącego okresu (pierwsza świeca, która go zawiera) do prawej krawędzi pola wykresu
            int a = 0, b = _n;
            while (a < b) { var mid = (a + b) >>> 1; if (_c[mid].Time + (Tk ? 1 : SpanSec) > startSec) b = mid; else a = mid + 1; }
            var x0 = Math.Max(0, Floor05(XCenter(Math.Min(a, _n - 1)) - _barW / 2));
            if (a >= _n || x0 >= pw) continue;
            var brush = OptBrush(s.Color, d.DefaultColorKey);
            if (lines)
            {
                var pen = OptPen(brush, s.Style, s.Width);
                if (_flowPanel.Width > 0 && y >= _flowPanel.Top && y <= _flowPanel.Bottom && x0 < _flowPanel.Right)      // linia nie przecina panelu Flow map
                {
                    if (x0 < _flowPanel.X) dc.DrawLine(pen, new Point(x0, y), new Point(_flowPanel.X, y));
                    if (_flowPanel.Right < pw) dc.DrawLine(pen, new Point(_flowPanel.Right, y), new Point(pw, y));
                }
                else dc.DrawLine(pen, new Point(x0, y), new Point(pw, y));
            }
            var value = price.ToString("N" + dec, Inv).Replace(',', ' ');
            var custom = s.CustomText.Length > 0 ? s.CustomText : d.Title;
            var text = s.Format switch
            {
                LevelLabelFormat.Label => d.Title,
                LevelLabelFormat.Custom => custom,
                LevelLabelFormat.CustomAndValue => custom + " " + value,
                _ => d.Title + " " + value,
            };
            var t = Txt(text, 10.5, brush);
            var stripW = FlowStripW(pw);
            var r = new Rect(pw - stripW - t.Width - (stripW > 0 ? 14 : 8), d.LabelBelow ? y + 2 : y - t.Height - 2, t.Width + 6, t.Height);   // przy pasku Flow map zostaje odstęp od jego nagłówka
            if (_flowPanel.Width > 0 && r.IntersectsWith(_flowPanel)) r.X = _flowPanel.X - r.Width - 8;                                     // i panel trenera / miernika
            for (var n = 0; n < 12 && taken.Any(x => x.IntersectsWith(r)); n++) r.Y += d.LabelBelow ? t.Height : -t.Height;   // etykiety jednej ceny układają się obok siebie
            taken.Add(r);
            if (!labels) continue;
            dc.DrawRectangle(_lvBack, null, r);
            dc.DrawText(t, new Point(r.X + 3, r.Y));
        }
    }
}
