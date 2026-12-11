using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Charting;

/// <summary>Zapamiętany widok wykresu (poziom + skala pionowa); <see cref="Count"/> = liczba świec w chwili zapamiętania.</summary>
public readonly record struct ChartViewState(double Right, double BarW, bool Auto, double Lo, double Hi, double FollowSpan, int Count)
{
    /// <summary>Widok do przywrócenia: dokładnie zapamiętany; jeśli stał przy prawej krawędzi (ogon), jedzie za świecami dodanymi w replayu.</summary>
    public ChartViewState Restored(int nowCount) =>
        (Right >= Count - 1e-6 ? this with { Right = Right + (nowCount - Count) } : this) with { Count = nowCount };
}

/// <summary>
/// Matematyka przycisku „Footprint view”: przybliżenie, w którym komórki footprintu pokazują liczby (wysokość wiersza ≥ progu tekstu,
/// szerokość świecy na treść lewą + prawą), z kotwicą na jednej świecy i pionowym wyśrodkowaniem na jej zakresie.
/// Progi zgodne z rysowaniem komórek (CandleChart.Footprint): tekst od 8 px wiersza (pełna widoczność od 10), czcionka ≥ 6,5.
/// </summary>
public static class ClusterView
{
    /// <summary>Docelowa wysokość wiersza [px]: liczby w pełni widoczne (pełna przezroczystość od 10 px), czcionka ~9 pt.</summary>
    public const double TargetCellH = 11;
    /// <summary>Najmniejsza wysokość wiersza, do jakiej wolno poszerzyć widok, żeby zmieścić wysoką świecę: od 10 px liczby mają pełną przezroczystość (próg tekstu to 8 px).</summary>
    public const double MinTextCellH = 10;
    /// <summary>Od tej szerokości slotu komórki są w pełni widoczne (przejście świece → komórki kończy się przy 30 + 26).</summary>
    public const double MinCellsBarW = 56;

    /// <summary>Szerokość wąskiej świecy obok komórek (jak w rysowaniu): 11% slotu, 3–9 px, nieparzysta.</summary>
    public static int FpBarWidth(double barW)
    {
        var w = Math.Clamp(Math.Round(barW * 0.11), 3, 9);
        return (int)(w % 2 == 0 ? w + 1 : w);
    }

    /// <summary>Rozmiar czcionki liczb w komórce: z wysokości wiersza i szerokości połowy komórki.</summary>
    public static double CellFontSize(double cellH, double halfW, int maxChars) =>
        Math.Min(Math.Min(Math.Min(cellH - 2, cellH * 0.8), 12), (halfW - 6) / (Math.Max(maxChars, 1) * 0.56));

    /// <summary>Szerokość jednej połowy komórki (lewa/prawa treść) dla danej szerokości slotu.</summary>
    public static double HalfWidth(double barW, FpPlacement placement, bool bothSides)
    {
        var bw = FpBarWidth(barW);
        if (placement == FpPlacement.Centered) return bothSides ? barW / 2 - bw / 2.0 - 4 : barW - 4;
        var cells = barW - bw - 7;
        return bothSides ? cells / 2 - 1 : cells;
    }

    /// <summary>Najmniejsza szerokość slotu, przy której liczby o <paramref name="maxChars"/> znakach mieszczą się z czcionką wynikającą z <paramref name="cellH"/>; nie więcej niż <paramref name="maxBarW"/>.</summary>
    public static double RequiredBarW(double cellH, int maxChars, FpPlacement placement, bool bothSides, double maxBarW)
    {
        var fs = Math.Min(Math.Min(cellH - 2, cellH * 0.8), 12);
        var need = fs * Math.Max(maxChars, 1) * 0.56 + 6;
        for (var w = MinCellsBarW; w < maxBarW; w++)
            if (HalfWidth(w, placement, bothSides) >= need) return w;
        return maxBarW;
    }

    /// <summary>
    /// Rozpiętość ceny w widoku (pkt): wiersz (tick · custom step) ma mieć <see cref="TargetCellH"/> px na wysokości <paramref name="priceH"/>.
    /// Gdy zakres świecy się nie mieści, poszerza widok (do wiersza <see cref="MinTextCellH"/>), żeby świeca była cała widoczna.
    /// </summary>
    public static double PriceSpan(double tickSize, int customStep, double priceH, double candleRange)
    {
        var rowPrice = tickSize * Math.Max(customStep, 1);
        var span = priceH / TargetCellH * rowPrice;
        var wide = priceH / MinTextCellH * rowPrice;
        var need = candleRange * 1.08;
        return need > span ? Math.Min(need, wide) : span;
    }

    /// <summary>Wysokość wiersza [px] przy danej rozpiętości ceny.</summary>
    public static double CellHeight(double tickSize, int customStep, double span, double priceH) => tickSize * Math.Max(customStep, 1) / span * priceH;

    /// <summary>Prawa krawędź (indeks ułamkowy) tak, by środek świecy <paramref name="index"/> wypadł w X = <paramref name="screenX"/>.</summary>
    public static double RightFor(int index, double screenX, double plotW, double barW) => index + 0.5 + (plotW - screenX) / barW;

    /// <summary>
    /// Gdzie postawić świecę-kotwicę po zbliżeniu: dotychczasowy X (świeca pod kursorem zostaje pod kursorem), ale tak, by cały slot był w polu;
    /// ostatnia świeca (bez kursora) z zapasem na następną po prawej.
    /// </summary>
    public static double AnchorX(double currentX, double plotW, double barW, bool lastCandle)
    {
        var rightLimit = lastCandle ? plotW - barW * 0.75 : plotW - barW / 2 - 2;
        var leftLimit = barW / 2 + 2;
        if (rightLimit < leftLimit) return plotW / 2;
        return Math.Clamp(currentX, leftLimit, rightLimit);
    }

    /// <summary>Zakres ceny wyśrodkowany na świecy.</summary>
    public static (double Lo, double Hi) Center(double candleLow, double candleHigh, double span)
    {
        var mid = (candleLow + candleHigh) / 2;
        return (mid - span / 2, mid + span / 2);
    }

    /// <summary>Czy cena świecy zbliża się do krawędzi widoku (w replayu: wtedy widok jedzie za świecą).</summary>
    public static bool NeedsRecenter(double candleLow, double candleHigh, double lo, double hi)
    {
        var margin = (hi - lo) * 0.15;
        return candleHigh > hi - margin || candleLow < lo + margin;
    }
}
