namespace VdReplay.Core.Charting;

/// <summary>Czysta matematyka wykresu (bez WPF): skok osi ceny, krok etykiet czasu, zoom z kotwicą, autoskala.</summary>
public static class ChartMath
{
    /// <summary>„Ładny” krok osi (1, 2, 2.5, 5 × 10^k) dający około <paramref name="targetTicks"/> linii na zakresie.</summary>
    public static double NiceStep(double range, int targetTicks)
    {
        if (!(range > 0) || targetTicks < 1) return 1;
        var raw = range / targetTicks;
        var pow = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var f = raw / pow;
        var nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
        return nice * pow;
    }

    /// <summary>Wartości linii siatki w (lo, hi), wielokrotności kroku.</summary>
    public static IEnumerable<double> PriceTicks(double lo, double hi, int targetTicks)
    {
        var step = NiceStep(hi - lo, targetTicks);
        var first = Math.Ceiling(lo / step) * step;
        for (var v = first; v <= hi + step * 1e-9; v += step)
            yield return Math.Round(v / step) * step;
    }

    /// <summary>Co ile świec stawiać etykietę czasu, by odstęp był nie mniejszy niż <paramref name="minPx"/>.</summary>
    public static int TimeLabelStep(double barWidthPx, double minPx)
    {
        if (!(barWidthPx > 0)) return 1;
        var need = minPx / barWidthPx;
        int[] steps = [1, 2, 3, 5, 10, 15, 20, 30, 50, 100, 200, 300, 500, 1000, 2000, 5000, 10000, 20000, 50000, 100000];
        foreach (var s in steps) if (s >= need) return s;
        return steps[^1];
    }

    /// <summary>
    /// Zoom w poziomie: świeca pod kursorem (<paramref name="anchorX"/>) zostaje w tym samym miejscu.
    /// right = indeks (ułamkowy) przy prawej krawędzi pola, barW = szerokość slotu świecy w px.
    /// </summary>
    public static (double right, double barW) ZoomAt(double right, double barW, double plotW, double anchorX, double factor, double minBarW, double maxBarW)
    {
        var nb = Math.Clamp(barW * factor, minBarW, maxBarW);
        var anchorIdx = right - (plotW - anchorX) / barW;
        return (anchorIdx + (plotW - anchorX) / nb, nb);
    }

    /// <summary>Ogranicza przesuw: na ekranie musi zostać część danych, a po prawej wolno zostawić puste miejsce.</summary>
    public static double ClampRight(double right, int count, double plotW, double barW)
    {
        var visible = plotW / barW;
        var min = Math.Min(visible * 0.3, count);
        var max = count + visible * 0.5;
        return Math.Clamp(right, min, max);
    }

    /// <summary>Indeks przy prawej krawędzi dla „do ostatniego baru”: ostatnia świeca z marginesem <paramref name="slots"/> pustych miejsc jak przy starcie (przy dużym zoomie margines przycina <see cref="ClampRight"/>); zoom (<paramref name="barW"/>) bez zmian.</summary>
    public static double RightForLast(int count, int slots, double plotW, double barW) => ClampRight(count + slots, count, plotW, barW);

    /// <summary>Zakres ceny (lo, hi) tak, by dane zajmowały 1 - bottomPad - topPad wysokości pola.</summary>
    public static (double lo, double hi) AutoScale(double dataMin, double dataMax, double topPad, double bottomPad)
    {
        var range = dataMax - dataMin;
        if (!(range > 0)) { range = Math.Max(Math.Abs(dataMax) * 1e-4, 1e-6); dataMin -= range / 2; dataMax += range / 2; }
        var total = range / (1 - topPad - bottomPad);
        return (dataMin - bottomPad * total, dataMax + topPad * total);
    }

    /// <summary>Skala pionowa przeciąganiem osi ceny: zakres rośnie/maleje wokół środka. dy &lt; 0 (w górę) = przybliżenie.</summary>
    public static (double lo, double hi) ScaleRange(double lo, double hi, double dyPx)
    {
        var mid = (lo + hi) / 2;
        var half = (hi - lo) / 2 * Math.Exp(dyPx * 0.006);
        half = Math.Max(half, 1e-9);
        return (mid - half, mid + half);
    }

    /// <summary>Indeks pierwszej świecy o Time &gt;= t (binarnie).</summary>
    public static int LowerBound(Candle[] c, long t)
    {
        int lo = 0, hi = c.Length;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (c[m].Time < t) lo = m + 1; else hi = m; }
        return lo;
    }
}
