using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VdReplay.App.Views.Dashboard;

/// <summary>Kolory i pióra wykresów dashboardu — wyłącznie z palety motywu (Accent = zysk, Loss = strata).</summary>
internal static class Ink
{
    public static Brush B(string key) => (Brush)Application.Current.FindResource(key);
    public static Color C(string key) => (Color)Application.Current.FindResource(key);
    public static Brush Profit => B("AccentBrush");
    public static Brush Loss => B("LossBrush");
    public static Brush Text => B("TextBrush");
    public static Brush Soft => B("TextSoftBrush");
    public static Brush Muted => B("MutedBrush");
    public static Brush Line => B("LineBrush");
    public static Brush LineStrong => B("LineStrongBrush");
    public static Brush Of(double v) => v < 0 ? Loss : Profit;

    /// <summary>Ten sam kolor z kryciem (tła dni kalendarza, pola pod linią).</summary>
    public static Brush Alpha(string colorKey, double opacity)
    {
        var b = new SolidColorBrush(C(colorKey)) { Opacity = opacity };
        b.Freeze();
        return b;
    }

    public static FormattedText Txt(Visual v, string s, double size, Brush b, bool bold = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface((FontFamily)Application.Current.FindResource("UiFont"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, b, VisualTreeHelper.GetDpi(v).PixelsPerDip);
}

/// <summary>Pierścień udziału (0..1) z napisem w środku; <see cref="Inner"/> = drugi, wewnętrzny pierścień (podwójny pierścień WR).</summary>
internal sealed class RingChart : FrameworkElement
{
    public double Value { get; set; }
    public double? Inner { get; set; }
    public Brush Fill { get; set; } = Ink.Profit;
    public Brush Track { get; set; } = Ink.Alpha("LossColor", 0.25);
    public Brush InnerFill { get; set; } = Ink.Loss;
    public string Center { get; set; } = "";
    public string Sub { get; set; } = "";
    public double Thickness { get; set; } = 12;
    public double CenterSize { get; set; } = 22;

    protected override void OnRender(DrawingContext dc)
    {
        var d = Math.Min(ActualWidth, ActualHeight);
        if (d <= 2 * Thickness) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = d / 2 - Thickness / 2;
        Arc(dc, c, r, 1, Track);
        Arc(dc, c, r, Value, Fill);
        if (Inner is { } iv)
        {
            var r2 = r - Thickness * 1.6;
            Arc(dc, c, r2, 1, Ink.Alpha("LineStrongColor", 0.9));
            Arc(dc, c, r2, iv, InnerFill);
        }
        if (Center.Length > 0)
        {
            var t = Ink.Txt(this, Center, CenterSize, Ink.Text, true);
            var s = Sub.Length > 0 ? Ink.Txt(this, Sub, 10.5, Ink.Muted) : null;
            var h = t.Height + (s?.Height ?? 0);
            dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - h / 2));
            if (s is not null) dc.DrawText(s, new Point(c.X - s.Width / 2, c.Y - h / 2 + t.Height));
        }
    }

    private void Arc(DrawingContext dc, Point c, double r, double frac, Brush b)
    {
        frac = Math.Clamp(double.IsFinite(frac) ? frac : 0, 0, 1);
        if (frac <= 0) return;
        var pen = new Pen(b, Thickness) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        if (frac >= 0.9999) { dc.DrawEllipse(null, pen, c, r, r); return; }
        var a0 = -Math.PI / 2; var a1 = a0 + frac * 2 * Math.PI;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0)), false, false);
            ctx.ArcTo(new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1)), new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}

/// <summary>Słupki: dodatnie w kolorze zysku, ujemne straty (albo wszystkie zysku przy <see cref="Signed"/> = false); podpisy pod osią.</summary>
internal sealed class BarChart : FrameworkElement
{
    public IReadOnlyList<double> Values { get; set; } = [];
    public IReadOnlyList<string> Labels { get; set; } = [];
    public bool Signed { get; set; } = true;
    public double BarFill { get; set; } = 0.62;
    public Func<int, string>? Tip { get; set; }

    public BarChart() { MinHeight = 120; ToolTipService.SetInitialShowDelay(this, 150); }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Tip is null || Values.Count == 0) return;
        var i = (int)(e.GetPosition(this).X / (ActualWidth / Values.Count));
        if (i >= 0 && i < Values.Count) ToolTip = Tip(i);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var n = Values.Count;
        if (n == 0 || ActualWidth < 10) return;
        const double labelH = 18;
        var h = ActualHeight - labelH - 4;
        var max = Math.Max(1e-9, Values.Max(v => Math.Max(0, v)));
        var min = Signed ? Math.Min(0, Values.Min()) : 0;
        var span = Math.Max(1e-9, max - min);
        var zero = 4 + h * (max / span);
        var slot = ActualWidth / n;
        dc.DrawLine(new Pen(Ink.Line, 1), new Point(0, Math.Round(zero) + 0.5), new Point(ActualWidth, Math.Round(zero) + 0.5));
        for (var i = 0; i < n; i++)
        {
            var v = Values[i];
            var bw = Math.Max(2, slot * BarFill);
            var x = i * slot + (slot - bw) / 2;
            var bh = Math.Abs(v) / span * h;
            if (v != 0 && bh < 2) bh = 2;
            var y = v >= 0 ? zero - bh : zero;
            if (v != 0) dc.DrawRoundedRectangle(Signed ? Ink.Of(v) : Ink.Profit, null, new Rect(x, y, bw, bh), 2, 2);
            if (i < Labels.Count && Labels[i].Length > 0)
            {
                var t = Ink.Txt(this, Labels[i], 10, Ink.Muted);
                if (t.Width < slot + 8 || i % 2 == 0) dc.DrawText(t, new Point(i * slot + slot / 2 - t.Width / 2, ActualHeight - labelH + 3));
            }
        }
    }
}

/// <summary>Linia z polem pod spodem (equity, P/L w czasie); siatka przerywana; kolor wg znaku ostatniej wartości.</summary>
internal sealed class AreaChart : FrameworkElement
{
    public IReadOnlyList<double> Values { get; set; } = [];
    public bool Grid { get; set; } = true;
    public double Pad { get; set; } = 4;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 4 || h < 4) return;
        if (Grid)
        {
            var gp = new Pen(Ink.Line, 1) { DashStyle = new DashStyle([3, 4], 0) };
            for (var k = 1; k <= 3; k++) { var y = Math.Round(h * k / 4) + 0.5; dc.DrawLine(gp, new Point(0, y), new Point(w, y)); }
        }
        var n = Values.Count;
        if (n < 2) return;
        var max = Values.Max(); var min = Values.Min();
        if (max - min < 1e-9) { max += 1; min -= 1; }
        double X(int i) => (double)i / (n - 1) * w;
        double Y(double v) => Pad + (max - v) / (max - min) * (h - 2 * Pad);
        var line = new StreamGeometry(); var area = new StreamGeometry();
        using (var c = line.Open()) { c.BeginFigure(new Point(X(0), Y(Values[0])), false, false); for (var i = 1; i < n; i++) c.LineTo(new Point(X(i), Y(Values[i])), true, true); }
        using (var c = area.Open())
        {
            c.BeginFigure(new Point(0, h), true, true);
            for (var i = 0; i < n; i++) c.LineTo(new Point(X(i), Y(Values[i])), true, true);
            c.LineTo(new Point(w, h), true, true);
        }
        var key = Values[^1] < 0 ? "LossColor" : "AccentColor";
        dc.DrawGeometry(Ink.Alpha(key, 0.16), null, area);
        dc.DrawGeometry(null, new Pen(Ink.B(key == "LossColor" ? "LossBrush" : "AccentBrush"), 1.8) { LineJoin = PenLineJoin.Round }, line);
    }
}

/// <summary>Mini-equity w wierszu listy sesji (bez pola i siatki).</summary>
internal sealed class Sparkline : FrameworkElement
{
    public IReadOnlyList<double> Values { get; set; } = [];

    protected override void OnRender(DrawingContext dc)
    {
        var n = Values.Count; var w = ActualWidth; var h = ActualHeight;
        if (n < 2 || w < 4) { dc.DrawLine(new Pen(Ink.LineStrong, 1), new Point(0, h / 2), new Point(w, h / 2)); return; }
        var max = Values.Max(); var min = Values.Min();
        if (max - min < 1e-9) { max += 1; min -= 1; }
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, 2 + (max - Values[0]) / (max - min) * (h - 4)), false, false);
            for (var i = 1; i < n; i++) c.LineTo(new Point((double)i / (n - 1) * w, 2 + (max - Values[i]) / (max - min) * (h - 4)), true, true);
        }
        dc.DrawGeometry(null, new Pen(Ink.Of(Values[^1]), 1.4) { LineJoin = PenLineJoin.Round }, g);
    }
}

/// <summary>Radar (romb dla 4 osi): wartości 0..1 na osiach; siatka 3 pierścieni, punkty na wierzchołkach.</summary>
internal sealed class RadarChart : FrameworkElement
{
    public IReadOnlyList<string> Axes { get; set; } = [];
    public IReadOnlyList<double> Values { get; set; } = [];
    public Func<int, string>? Caption { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        var n = Axes.Count;
        if (n < 3) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = Math.Min(ActualWidth / 2 - 70, ActualHeight / 2 - 30);
        if (r < 10) return;
        Point P(int i, double f) { var a = -Math.PI / 2 + i * 2 * Math.PI / n; return new Point(c.X + r * f * Math.Cos(a), c.Y + r * f * Math.Sin(a)); }
        var grid = new Pen(Ink.Line, 1);
        for (var k = 1; k <= 3; k++) Poly(dc, Enumerable.Range(0, n).Select(i => P(i, k / 3.0)).ToList(), null, grid);
        var pts = Enumerable.Range(0, n).Select(i => P(i, Math.Clamp(i < Values.Count && double.IsFinite(Values[i]) ? Values[i] : 0, 0, 1))).ToList();
        Poly(dc, pts, Ink.Alpha("AccentColor", 0.18), new Pen(Ink.Profit, 1.6) { LineJoin = PenLineJoin.Round });
        foreach (var p in pts) dc.DrawEllipse(Ink.Profit, null, p, 3.2, 3.2);
        for (var i = 0; i < n; i++)
        {
            var lbl = Caption is null ? Axes[i] : Axes[i] + "\n" + Caption(i);
            var t = Ink.Txt(this, lbl, 10.5, Ink.Soft);
            t.TextAlignment = TextAlignment.Center;
            var p = P(i, 1.18);
            dc.DrawText(t, new Point(p.X, p.Y - t.Height / 2 + (i == 0 ? -6 : i == n / 2 ? 6 : 0)));
        }
    }

    private static void Poly(DrawingContext dc, List<Point> p, Brush? fill, Pen pen)
    {
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(p[0], fill is not null, true); for (var i = 1; i < p.Count; i++) c.LineTo(p[i], true, true); }
        dc.DrawGeometry(fill, pen, g);
    }
}

/// <summary>Mini-kalendarz dni (kwadraty wg wyniku dnia, kolumnami tygodnie): zielony = zysk, czerwony = strata, szary = dzień bez trade'u.</summary>
internal sealed class DayStrip : FrameworkElement
{
    public IReadOnlyList<double?> Days { get; set; } = [];
    public int Rows { get; set; } = 3;

    protected override void OnRender(DrawingContext dc)
    {
        var n = Days.Count;
        if (n == 0 || ActualWidth < 10) return;
        var cols = (int)Math.Ceiling(n / (double)Rows);
        const double gap = 4;
        var cw = (ActualWidth - gap * (cols - 1)) / cols;
        var ch = Math.Min(cw * 0.8, (ActualHeight - gap * (Rows - 1)) / Rows);
        var empty = Ink.B("ControlBrush");
        for (var i = 0; i < n; i++)
        {
            var row = i % Rows; var col = i / Rows;
            var v = Days[i];
            var b = v is null ? empty : v < 0 ? Ink.Alpha("LossColor", 0.75) : Ink.Alpha("AccentColor", 0.75);
            dc.DrawRoundedRectangle(b, null, new Rect(col * (cw + gap), row * (ch + gap), cw, ch), 2, 2);
        }
    }
}

/// <summary>Poziomy pasek udziału (trade'y wg symbolu, buy/sell): <see cref="Fraction"/> w kolorze <see cref="Fill"/>, reszta <see cref="Rest"/>.</summary>
internal sealed class ShareBar : FrameworkElement
{
    public double Fraction { get; set; }
    public Brush Fill { get; set; } = Ink.Profit;
    public Brush Rest { get; set; } = Ink.B("ControlBrush");

    public ShareBar() { Height = 10; }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRoundedRectangle(Rest, null, new Rect(0, 0, w, h), h / 2, h / 2);
        var f = Math.Clamp(double.IsFinite(Fraction) ? Fraction : 0, 0, 1);
        if (f > 0) dc.DrawRoundedRectangle(Fill, null, new Rect(0, 0, Math.Max(h, w * f), h), h / 2, h / 2);
    }
}
