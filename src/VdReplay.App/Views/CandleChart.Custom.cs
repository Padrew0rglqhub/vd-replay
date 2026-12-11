using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Custom;
using VdReplay.Core.OrderFlow;
using VdReplay.Indicators;
using WColor = System.Windows.Media.Color;

namespace VdReplay.App.Views;

/// <summary>
/// Własne wskaźniki (e6h) na wykresie: linie na cenie (SeparateWindow = false) albo we własnym podoknie, poziomy, wartości i komunikat błędu w legendzie.
/// Liczone z tych samych świec co wykres (do czasu replaya), przyrostowo (<see cref="CustomRun"/>); delta/buy/sell z minut M1 (<see cref="CandleFlow"/>).
/// </summary>
public sealed partial class CandleChart
{
    private readonly Dictionary<string, CustomRun> _cRuns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CustomOutput?> _cOut = new(StringComparer.OrdinalIgnoreCase);
    private string _cKey = "";
    private int _cGen;
    private readonly Dictionary<string, Brush> _cBrush = [];

    private bool HasPanes => _ind is not null && (_ind.Any || _ind.Custom.Count > 0 && ActivePanes().Count > 0);

    private void InitCustom()
    {
        void Changed() { _cGen++; _kLegend = null; InvalidateBase(); }
        Loaded += (_, _) => CustomHub.Changed += Changed;
        Unloaded += (_, _) => CustomHub.Changed -= Changed;
    }

    /// <summary>Zrzuty/testy: wynik własnego wskaźnika na tym wykresie (po narysowaniu klatki).</summary>
    internal (CustomOutput? Out, string? Error) CustomResult(string name) { EnsureCustom(); return (_cOut.GetValueOrDefault(name), CustomError(name)); }

    /// <summary>Komunikat do legendy: brak pliku, błąd kompilacji albo wskaźnik wyłączony po wyjątku / limicie czasu.</summary>
    private string? CustomError(string name)
    {
        var e = CustomCatalog.Current?.Find(name);
        if (e is null) return "File not found in the indicators folder";
        if (!e.Ok) return "Does not compile: " + (e.Result.Errors.FirstOrDefault()?.ToString() ?? "error");
        return _cRuns.TryGetValue(name, out var r) ? r.Error : null;
    }

    /// <summary>Przelicza własne wskaźniki, gdy zmieniły się świece, czas replaya, ustawienia albo kod (klucz klatki).</summary>
    private void EnsureCustom()
    {
        if (_ind is null || _ind.Custom.Count == 0 || _n == 0 || _inst is null) { _cOut.Clear(); return; }
        ref readonly var lastC = ref _c[_n - 1];
        var key = $"{_cGen}|{_n}|{_c[0].Time}|{lastC.Time}|{lastC.Close}|{lastC.High}|{lastC.Low}|{lastC.Volume}|{_engine?.CursorUs ?? 0}|{_iv}|{_mode}|{_inst.UiName}|{_m1.Length}";
        if (key == _cKey) return;
        _cKey = key;
        _cOut.Clear();
        var c = _c; var n = _n; var m1 = _m1; var ft = _firstTick; var iv = _iv; var mode = _mode; var inst = _inst; var eng = _engine;
        var flow = new Lazy<(double[] Buy, double[] Sell)?>(() => CandleFlow.Compute(c, n, m1, ft, iv, mode, inst, eng));
        var series = $"{inst.UiName}|{iv}|{mode}";
        foreach (var st in _ind.Custom)
        {
            var e = CustomCatalog.Current?.Find(st.Name);
            if (e is not { Ok: true }) { _cRuns.Remove(st.Name); continue; }
            if (!_cRuns.TryGetValue(st.Name, out var run) || !ReferenceEquals(run.Compiled, e.Result) || !SameInputs(run.Inputs, st.Inputs))
                _cRuns[st.Name] = run = new CustomRun(e.Result, new Dictionary<string, string>(st.Inputs));
            if (IndOff(CustomCatalog.Id(st.Name))) continue;
            _cOut[st.Name] = run.Update(c, n, series, inst.UiName, inst.TickSize, () => flow.Value);
        }
        foreach (var k in _cRuns.Keys.Where(k => !_ind.Custom.Any(x => x.Name.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList()) _cRuns.Remove(k);
    }

    private static bool SameInputs(IReadOnlyDictionary<string, string>? a, Dictionary<string, string> b) =>
        (a?.Count ?? 0) == b.Count && b.All(kv => a!.TryGetValue(kv.Key, out var v) && v == kv.Value);

    // ───────── kolory i pióra ─────────

    private Brush LineBrush(VdReplay.Indicators.Color col, string? overrideHex)
    {
        if (ProfileColor.TryParse(overrideHex, out var r, out var g, out var b)) return Cached("#" + overrideHex, WColor.FromRgb(r, g, b));
        if (col.Key == "Transparent") return Brushes.Transparent;
        if (col.Key is { } k) return Application.Current?.TryFindResource(k + "Brush") as Brush ?? _soft;
        return Cached($"{col.A}.{col.R}.{col.G}.{col.B}", WColor.FromArgb(col.A, col.R, col.G, col.B));
    }

    private Brush Cached(string key, WColor c)
    {
        if (_cBrush.TryGetValue(key, out var br)) return br;
        var nb = new SolidColorBrush(c); nb.Freeze();
        return _cBrush[key] = nb;
    }

    private static Pen LinePen(Brush b, int width, LineStyle style)
    {
        var p = new Pen(b, width) { LineJoin = PenLineJoin.Round };
        p.DashStyle = style switch { LineStyle.Dash => new DashStyle([4, 3], 0), LineStyle.Dot => new DashStyle([1, 2], 0), LineStyle.DashDot => new DashStyle([4, 2, 1, 2], 0), _ => DashStyles.Solid };
        p.Freeze();
        return p;
    }

    private (CustomIndicatorState St, CompileResult Res)? CustomInfo(string id)
    {
        var st = _ind?.CustomState(id);
        return st is not null && CustomCatalog.Current?.Find(st.Name) is { Ok: true } e ? (st, e.Result) : null;
    }

    /// <summary>Linie jednej serii w zakresie widocznych świec, w skali <paramref name="Y"/>.</summary>
    private void DrawSeries(DrawingContext dc, double[] v, int count, LineInfo li, Brush brush, Func<double, double> Y, int first, int last, double yZero)
    {
        var to = Math.Min(last, count - 1);
        if (to < first) return;
        switch (li.Style)
        {
            case LineStyle.Histogramm or LineStyle.Columns:
                {
                    var bw = li.Style == LineStyle.Columns ? Math.Max(1, Math.Round(_barW * 0.6)) : Math.Max(1, li.Width);
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                        for (var i = first; i <= to; i++)
                        {
                            if (!double.IsFinite(v[i])) continue;
                            var x = Math.Floor(XCenter(i) - bw / 2 + 0.5); var y = Y(v[i]);
                            var top = Math.Floor(Math.Min(y, yZero)); var bot = Math.Max(Math.Floor(Math.Max(y, yZero)), top + 1);
                            g.BeginFigure(new Point(x, top), true, true); g.LineTo(new Point(x + bw, top), false, false); g.LineTo(new Point(x + bw, bot), false, false); g.LineTo(new Point(x, bot), false, false);
                        }
                    geo.Freeze();
                    dc.DrawGeometry(brush, null, geo);
                    break;
                }
            case LineStyle.Points:
                {
                    var r = 1.0 + li.Width * 0.75;
                    for (var i = first; i <= to; i++) if (double.IsFinite(v[i])) dc.DrawEllipse(brush, null, new Point(XCenter(i), Y(v[i])), r, r);
                    break;
                }
            default:
                {
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        var open = false; var prevY = 0.0;
                        for (var i = Math.Max(0, first - 1); i <= Math.Min(count - 1, last + 1); i++)
                        {
                            if (!double.IsFinite(v[i])) { open = false; continue; }
                            var pt = new Point(XCenter(i), Y(v[i]));
                            if (!open) { g.BeginFigure(pt, false, false); open = true; }
                            else
                            {
                                if (li.Style == LineStyle.StepLine) g.LineTo(new Point(pt.X, prevY), true, true);
                                g.LineTo(pt, true, true);
                            }
                            prevY = pt.Y;
                        }
                    }
                    geo.Freeze();
                    dc.DrawGeometry(null, LinePen(brush, li.Width, li.Style), geo);
                    break;
                }
        }
    }

    /// <summary>Własne wskaźniki na wykresie ceny (w klipie obszaru ceny, nad świecami, pod rysunkami).</summary>
    private void DrawCustomMain(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last)
    {
        if (_ind is null || _ind.Custom.Count == 0) return;
        EnsureCustom();
        double Y(double v) => ph - (v - lo) / (hi - lo) * ph;
        foreach (var st in _ind.Custom)
        {
            var id = CustomCatalog.Id(st.Name);
            if (IndOff(id) || CustomInfo(id) is not { } ci || ci.Res.Info!.SeparateWindow || _cOut.GetValueOrDefault(st.Name) is not { } o) continue;
            var info = ci.Res.Info;
            foreach (var lv in info.Levels)
                dc.DrawLine(LinePen(LineBrush(lv.Color, null), lv.Width, lv.Style), new Point(0, Math.Floor(Y(lv.Level)) + 0.5), new Point(pw, Math.Floor(Y(lv.Level)) + 0.5));
            for (var li = 0; li < Math.Min(info.Lines.Count, o.Lines.Count); li++)
                DrawSeries(dc, o.Lines[li], o.Count, info.Lines[li], LineBrush(info.Lines[li].Color, st.Colors.ElementAtOrDefault(li)), Y, first, last, Y(0));
        }
    }

    /// <summary>Podokno własnego wskaźnika: zakres z widocznych wartości (i poziomów), linie, poziomy, etykiety osi.</summary>
    private void DrawCustomPane(DrawingContext dc, double pw, double y0, double h, string id, int k, int first, int last)
    {
        PaneGrid(dc, pw, y0, h, first, last);
        _paneRange[k] = (0, 0);
        if (IndOff(id) || h < 12) return;
        EnsureCustom();
        if (CustomInfo(id) is not { } ci || _cOut.GetValueOrDefault(ci.St.Name) is not { } o) return;
        var info = ci.Res.Info!;
        double mn = double.MaxValue, mx = double.MinValue;
        var to = Math.Min(last, o.Count - 1);
        for (var li = 0; li < Math.Min(info.Lines.Count, o.Lines.Count); li++)
        {
            var bars = info.Lines[li].Style is LineStyle.Histogramm or LineStyle.Columns;
            for (var i = first; i <= to; i++)
            {
                var v = o.Lines[li][i];
                if (!double.IsFinite(v)) continue;
                mn = Math.Min(mn, v); mx = Math.Max(mx, v);
                if (bars) { mn = Math.Min(mn, 0); mx = Math.Max(mx, 0); }
            }
        }
        if (mn > mx) { _paneRange[k] = (0, 1); return; }
        foreach (var lv in info.Levels) if (lv.Level >= mn - (mx - mn) * 0.25 && lv.Level <= mx + (mx - mn) * 0.25) { mn = Math.Min(mn, lv.Level); mx = Math.Max(mx, lv.Level); }
        var pad = Math.Max((mx - mn) * 0.08, Math.Abs(mx) * 1e-6 + 1e-9);
        double lo = mn - pad, hi = mx + pad;
        PaneManual(k, ref lo, ref hi);
        _paneRange[k] = (lo, hi); _paneOk[k] = true;
        double Y(double v) => y0 + h - (v - lo) / (hi - lo) * h;

        dc.PushClip(new RectangleGeometry(new Rect(0, y0, pw, h)));
        foreach (var lv in info.Levels)
            if (lv.Level >= lo && lv.Level <= hi) dc.DrawLine(LinePen(LineBrush(lv.Color, null), lv.Width, lv.Style), new Point(0, Math.Floor(Y(lv.Level)) + 0.5), new Point(pw, Math.Floor(Y(lv.Level)) + 0.5));
        var yz = Math.Clamp(Y(0), y0, y0 + h);
        for (var li = 0; li < Math.Min(info.Lines.Count, o.Lines.Count); li++)
            DrawSeries(dc, o.Lines[li], o.Count, info.Lines[li], LineBrush(info.Lines[li].Color, ci.St.Colors.ElementAtOrDefault(li)), Y, first, last, yz);
        dc.Pop();

        void Label(double v, double yy)
        {
            if (yy < y0 + 6 || yy > y0 + h - 6) return;
            var t = Txt(CustomNum(v, hi - lo), 10.5, _muted);
            dc.DrawText(t, new Point(pw + 8, yy - t.Height / 2));
        }
        Label(hi - pad, Y(hi - pad)); Label(lo + pad, Y(lo + pad));
    }

    /// <summary>Liczba w skali podokna własnego wskaźnika: tyle miejsc po przecinku, ile ma sens przy tej rozpiętości.</summary>
    private static string CustomNum(double v, double range)
    {
        var d = range >= 1000 ? 0 : range >= 10 ? 1 : range >= 1 ? 2 : range >= 0.01 ? 4 : 6;
        return v.ToString("N" + d, Inv).Replace(',', ' ');
    }

    /// <summary>Wartości linii świecy <paramref name="idx"/> do wiersza legendy (albo komunikat błędu na czerwono).</summary>
    private Action<Action<string, string, Brush>>? CustomLegendValues(string id, int idx, bool main) => part =>
    {
        var name = CustomCatalog.NameOf(id)!;
        EnsureCustom();
        if (CustomError(name) is { } err) { part("", err.Length > 110 ? err[..110] + "…" : err, Res("DangerBrush")); return; }
        if (CustomInfo(id) is not { } ci || _cOut.GetValueOrDefault(name) is not { } o || _n == 0) return;
        var i = Math.Clamp(idx, 0, o.Count - 1);
        var info = ci.Res.Info!;
        var dec = main && _inst is not null ? PriceDecimals(_inst.TickSize) : -1;
        for (var li = 0; li < Math.Min(info.Lines.Count, o.Lines.Count); li++)
        {
            var v = o.Lines[li][i];
            var txt = !double.IsFinite(v) ? "—" : dec >= 0 ? v.ToString("N" + dec, Inv).Replace(',', ' ') : v == Math.Round(v) ? v.ToString("N0", Inv).Replace(',', ' ') : CustomNum(v, Math.Abs(v));
            part(info.Lines.Count > 1 ? info.Lines[li].Name : "", txt, LineBrush(info.Lines[li].Color, ci.St.Colors.ElementAtOrDefault(li)));
        }
    };
}
