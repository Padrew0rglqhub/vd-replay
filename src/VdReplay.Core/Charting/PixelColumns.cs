namespace VdReplay.Core.Charting;

/// <summary>Jedna kolumna pikseli oddalonego wykresu: świece first..last zebrane w jedną kreskę (open pierwszej, close ostatniej, min/max) i największy wolumen kolumny.</summary>
public readonly record struct PixelColumn(int Col, int First, int Last, double Open, double High, double Low, double Close, long MaxVolume)
{
    public bool Up => Close >= Open;
}

/// <summary>
/// Agregacja świec do kolumn pikseli, gdy świeca ma mniej niż ~2 px: zamiast tysięcy figur (po jednej na świecę) jedna figura na kolumnę ekranu —
/// koszt nagrania i rastrowania rośnie z szerokością okna, nie z liczbą widocznych świec.
/// </summary>
public static class PixelColumns
{
    /// <summary>Kolumna (piksel) środka świecy i przy osi ułożonej jak w wykresie: x = plotW − (right − (i + 0,5)) · barW.</summary>
    public static int ColumnOf(int i, double right, double barW, double plotW) => (int)Math.Floor(plotW - (right - (i + 0.5)) * barW);

    public static void Aggregate(Candle[] c, int first, int last, double right, double barW, double plotW, List<PixelColumn> into)
    {
        into.Clear();
        var i = first;
        while (i <= last)
        {
            var col = ColumnOf(i, right, barW, plotW);
            ref readonly var k0 = ref c[i];
            double hh = k0.High, ll = k0.Low, cl = k0.Close; var mv = k0.Volume;
            var j = i + 1;
            while (j <= last && ColumnOf(j, right, barW, plotW) == col)
            {
                ref readonly var k = ref c[j];
                if (k.High > hh) hh = k.High;
                if (k.Low < ll) ll = k.Low;
                if (k.Volume > mv) mv = k.Volume;
                cl = k.Close; j++;
            }
            into.Add(new PixelColumn(col, i, j - 1, k0.Open, hh, ll, cl, mv));
            i = j;
        }
    }
}
