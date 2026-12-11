namespace VdReplay.Core.Depth;

/// <summary>
/// Liczenie komórek heatmapy (bez WPF, testowalne): kolumna = przedział czasu [t0, t1), wiersz = pas cen o wysokości <c>step</c>
/// (środek wiersza 0 = <c>rowTop</c>, kolejne w dół). Wartość = średni rozmiar w przedziale: suma po migawkach przedziału
/// (bez migawek w luce) podzielona przez ich liczbę; poziom nieobecny w migawce liczy się jako 0. Kilka ticków w jednym wierszu = suma.
/// Przedział węższy niż odstęp migawek bierze stan z połowy przedziału (z regułą luki i 3 s trzymania).
/// </summary>
public static class DepthRaster
{
    /// <summary>Wypełnia kolumnę (bid i ask osobno, tablice długości <paramref name="rows"/>, wyzerowane przez wołającego). Zwraca liczbę użytych migawek (0 = pusto).</summary>
    public static int Column(DepthDay d, long t0, long t1, double rowTop, double step, int rows, Span<float> bid, Span<float> ask)
    {
        if (t1 <= t0 || rows <= 0 || step <= 0) return 0;
        var a = d.LowerBound(t0); var b = d.LowerBound(t1);
        var used = 0;
        var top = rowTop + step / 2;
        for (var i = a; i < b; i++)
        {
            if (d.InGap(d.Times[i])) continue;
            Add(d, i, top, step, rows, bid, ask);
            used++;
        }
        if (used == 0)
        {
            var i = d.ValidAt(t0 + (t1 - t0) / 2);
            if (i < 0) return 0;
            Add(d, i, top, step, rows, bid, ask);
            return 1;
        }
        if (used > 1)
        {
            var inv = 1f / used;
            for (var r = 0; r < rows; r++) { bid[r] *= inv; ask[r] *= inv; }
        }
        return used;
    }

    private static void Add(DepthDay d, int i, double top, double step, int rows, Span<float> bid, Span<float> ask)
    {
        int s = d.Start[i], m = d.AskStart[i], e = d.Start[i + 1];
        for (var k = s; k < e; k++)
        {
            var r = (int)Math.Floor((top - d.Price[k]) / step);
            if ((uint)r >= (uint)rows) continue;
            if (k < m) bid[r] += d.Size[k]; else ask[r] += d.Size[k];
        }
    }

    /// <summary>Percentyl <paramref name="p"/> (0–100) wartości dodatnich (równomierna próbka do ~40 tys.); 0 = brak wartości.</summary>
    public static float Percentile(ReadOnlySpan<float> values, double p)
    {
        var n = 0;
        foreach (var v in values) if (v > 0) n++;
        if (n == 0) return 0;
        var stride = Math.Max(1, n / 40_000);
        var sample = new float[(n + stride - 1) / stride];
        int j = 0, c = 0;
        foreach (var v in values)
        {
            if (v <= 0) continue;
            if (c++ % stride == 0 && j < sample.Length) sample[j++] = v;
        }
        Array.Sort(sample, 0, j);
        var idx = (int)Math.Clamp(Math.Round(p / 100.0 * (j - 1)), 0, j - 1);
        return sample[idx];
    }
}
