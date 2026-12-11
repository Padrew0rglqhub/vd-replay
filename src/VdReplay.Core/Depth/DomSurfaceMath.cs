namespace VdReplay.Core.Depth;

/// <summary>Kolor RGBA (bez WPF) — paleta heatmapy DOM Surface.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A);

/// <summary>
/// Widok DOM Surface: obszar heatmapy szerokości <see cref="Width"/> i wysokości <see cref="Height"/> px; prawa krawędź = czas <see cref="RightUs"/>,
/// <see cref="UsPerPx"/> µs rynku na piksel; górna krawędź = cena <see cref="TopPrice"/>, <see cref="PxPerPrice"/> px na jednostkę ceny.
/// </summary>
public readonly record struct SurfaceView(double Width, double Height, long RightUs, double UsPerPx, double TopPrice, double PxPerPrice)
{
    public double X(long tUs) => Width - (RightUs - tUs) / UsPerPx;
    public long T(double x) => RightUs - (long)Math.Round((Width - x) * UsPerPx);
    public double Y(double price) => (TopPrice - price) * PxPerPrice;
    public double P(double y) => TopPrice - y / PxPerPrice;
    public long LeftUs => T(0);
    public double BottomPrice => P(Height);
    public double MidPrice => TopPrice - Height / PxPerPrice / 2;
    /// <summary>Ten sam widok z ceną <paramref name="mid"/> na środku wysokości.</summary>
    public SurfaceView CenteredOn(double mid) => this with { TopPrice = mid + Height / PxPerPrice / 2 };
}

/// <summary>Zagregowane transakcje jednej kolumny: Last = średnia ważona wolumenem, sumy kupna/sprzedaży.</summary>
public readonly record struct TradeColumn(double Last, long Size, long Buy, long Sell)
{
    /// <summary>1 = przeważa kupno, -1 = sprzedaż, 0 = remis / brak flagi.</summary>
    public int Side => Buy > Sell ? 1 : Sell > Buy ? -1 : 0;
}

/// <summary>Reguły rysowania DOM Surface z dekompilacji wzorzec (§3b.3.3–3b.3.4), bez WPF — testowalne.</summary>
public static class DomSurfaceMath
{
    public const double DefaultUsPerPx = 500_000, MinUsPerPx = 5_000, MaxUsPerPx = 60_000_000;
    public const double MinPxPerTick = 0.05, MaxPxPerTick = 60, DefaultPxPerTick = 2;
    /// <summary>Paleta Heatmap: 4 segmenty × 101 kroków (HeatmapColorSet1..4).</summary>
    public const int HeatSteps = 101, HeatPaletteSize = 4 * HeatSteps;
    public const int MaxPaletteAlpha = 180;
    /// <summary>Szerokości kolumn czasu (µs): kolumna = stan księgi na jej koniec + transakcje w niej.</summary>
    public static readonly long[] ColumnSteps =
        [100_000, 250_000, 500_000, 1_000_000, 2_000_000, 5_000_000, 10_000_000, 15_000_000, 30_000_000, 60_000_000, 120_000_000, 300_000_000, 600_000_000, 900_000_000, 1_800_000_000, 3_600_000_000];

    /// <summary>Najkrótsza kolumna szeroka na co najmniej <paramref name="minPx"/> px przy danej skali.</summary>
    public static long ColumnUs(double usPerPx, double minPx = 2)
    {
        foreach (var s in ColumnSteps) if (s / usPerPx >= minPx) return s;
        return ColumnSteps[^1];
    }

    /// <summary>Wiersz rastra = k ticków (k potęga 2, wiersz ≥ 1 px); <paramref name="baseTick"/> = tick symbolu albo custom tick.</summary>
    public static double RowStep(double baseTick, double pxPerPrice)
    {
        var k = 1;
        while (baseTick * k * pxPerPrice < 1 && k < 1 << 20) k *= 2;
        return baseTick * k;
    }

    /// <summary>Indeks wiersza (absolutny) ceny przy kroku <paramref name="step"/>: wiersz k obejmuje ceny [k·step, (k+1)·step).</summary>
    public static long RowKey(double price, double step) => (long)Math.Floor(price / step + 1e-6);

    /// <summary>Upper cut-off 80–100 % → 5–100 % maksimum.</summary>
    public static double NormalizedUpperCutOff(int upper) => Math.Clamp((upper - 80) * 5, 5, 100);

    /// <summary>Zakres skali rozmiaru (min′, max′): Auto = z maksimum widocznych poziomów i cut-offów, Custom = wartości usera.</summary>
    public static (double Min, double Max) SizeRange(DomSurfaceSettings s, double visibleMax)
    {
        if (s.Level2SizeMode == SurfaceSizeMode.Custom) return (s.CustomLevel2MinSize, s.CustomLevel2MaxSize);
        return (visibleMax * s.Level2LowerCutOff / 100.0, visibleMax * NormalizedUpperCutOff(s.Level2UpperCutOff) / 100.0);
    }

    /// <summary>Alfa poziomu o rozmiarze <paramref name="size"/> w trybie Monochrome / Bichrome (z kontrastem, który przyciemnia słabe poziomy).</summary>
    public static int LevelAlpha(double size, double min, double max, int contrast)
    {
        int a;
        if (max == min) a = 255;
        else a = Math.Clamp((int)(1 + 254 * (size - min) / (max - min)), 1, 255);
        var c = Math.Max(contrast, 1);
        var thr = (100 - c) / 100.0;
        var r = max > 0 ? size / max : 0;
        if (thr > 0 && r <= thr)
        {
            var k = 5 - 4 * r / thr + 1;
            a = Math.Max(1, (int)(a / k));
        }
        return a;
    }

    /// <summary>Indeks w palecie Heatmap (0..<see cref="HeatPaletteSize"/>−1).</summary>
    public static int HeatIndex(double size, double min, double max)
    {
        if (max <= min) return size >= max ? HeatPaletteSize - 1 : 0;
        return (int)(Math.Clamp((size - min) / (max - min), 0, 1) * (HeatPaletteSize - 1));
    }

    /// <summary>Alfa palety Heatmap: round(kontrast/100 · 255), najwyżej 180.</summary>
    public static byte PaletteAlpha(int contrast) => (byte)Math.Min(MaxPaletteAlpha, (int)Math.Round(Math.Clamp(contrast, 1, 100) / 100.0 * 255));

    /// <summary>Paleta Heatmap: 4 segmenty (1→2, 2→3, 3→4, 4→5) po 101 kroków, krok i = c_a + (i/100)(c_b − c_a), alfa wg kontrastu.</summary>
    public static Rgba[] HeatPalette(IReadOnlyList<Rgba> colors5, int contrast)
    {
        if (colors5.Count != 5) throw new ArgumentException("Heatmap palette needs 5 colors", nameof(colors5));
        var alpha = PaletteAlpha(contrast);
        var p = new Rgba[HeatPaletteSize];
        for (var seg = 0; seg < 4; seg++)
        {
            var a = colors5[seg]; var b = colors5[seg + 1];
            for (var i = 0; i < HeatSteps; i++)
            {
                var f = i / 100.0;
                p[seg * HeatSteps + i] = new Rgba(Lerp(a.R, b.R, f), Lerp(a.G, b.G, f), Lerp(a.B, b.B, f), alpha);
            }
        }
        return p;
    }

    private static byte Lerp(byte a, byte b, double f) => (byte)Math.Round(a + f * (b - a));

    /// <summary>
    /// Średnica markera transakcji (px): Depends = round(size / ref · max), Fixed = FixedSize / 2; potem co najmniej 5 i najwyżej <see cref="DomSurfaceSettings.MarkerMaxSize"/>.
    /// <paramref name="autoRef"/> = maksimum wielkości z widocznych kolumn (tryb Auto).
    /// </summary>
    public static double MarkerDiameter(double size, double autoRef, DomSurfaceSettings s)
    {
        double d;
        if (s.MarkerSizing == TradeMarkerSizing.Fixed) d = s.MarkerFixedSize / 2.0;
        else
        {
            var r = s.TradesSizeMode == SurfaceSizeMode.Custom && s.CustomTradeSize > 0 ? s.CustomTradeSize : autoRef;
            d = r > 0 ? Math.Round(size / r * s.MarkerMaxSize) : 5;
        }
        return Math.Min(Math.Max(5, d), s.MarkerMaxSize);
    }

    /// <summary>
    /// AutoCenter: gdy obserwowana cena (bid/ask przy Show Bid/Ask line, last przy Show last line; gdy obie linie wyłączone — last) wyjdzie poza
    /// widoczny zakres, nowy środek = ta cena; null = bez zmiany.
    /// </summary>
    public static double? Recenter(SurfaceView v, double? bid, double? ask, double? last, bool watchBidAsk, bool watchLast)
    {
        double lo = v.BottomPrice, hi = v.TopPrice;
        bool Out(double? p) => p is { } x && (x < lo || x > hi);
        if (watchBidAsk && bid is { } b && ask is { } a && (Out(b) || Out(a))) return (b + a) / 2;
        if ((watchLast || !watchBidAsk) && Out(last)) return last;
        return null;
    }

    /// <summary>Zoom X: krok × 1,25 (in = mniej µs na piksel), z granicami.</summary>
    public static double ZoomX(double usPerPx, bool zoomIn) => Math.Clamp(zoomIn ? usPerPx / 1.25 : usPerPx * 1.25, MinUsPerPx, MaxUsPerPx);
    public static double ZoomY(double pxPerTick, bool zoomIn) => Math.Clamp(zoomIn ? pxPerTick * 1.25 : pxPerTick / 1.25, MinPxPerTick, MaxPxPerTick);

    /// <summary>
    /// Transakcje w [<paramref name="from"/>, <paramref name="to"/>) tablic ticka: Last = średnia ważona wolumenem, kupno/sprzedaż wg agresora (1 = kupno, 2 = sprzedaż).
    /// </summary>
    public static TradeColumn Aggregate(ReadOnlySpan<double> price, ReadOnlySpan<long> volume, ReadOnlySpan<byte> aggressor, int from, int to)
    {
        double pv = 0; long n = 0, buy = 0, sell = 0;
        for (var i = from; i < to; i++)
        {
            var v = volume[i];
            if (v <= 0) continue;
            pv += price[i] * v; n += v;
            if (aggressor[i] == 1) buy += v; else if (aggressor[i] == 2) sell += v;
        }
        return n == 0 ? default : new TradeColumn(pv / n, n, buy, sell);
    }

    /// <summary>Strona markera wg schematu: agresor kolumny albo kierunek względem poprzedniego Last (remis = poprzedni kierunek).</summary>
    public static int MarkerSide(TradeColoring scheme, TradeColumn c, double? prevLast, int prevDir)
    {
        if (scheme != TradeColoring.TickDirection) return c.Side;
        if (prevLast is not { } p) return prevDir;
        return c.Last > p ? 1 : c.Last < p ? -1 : prevDir;
    }

    /// <summary>Imbalance poziomu i (od najlepszej ceny): (Σbid − Σask) / (Σbid + Σask) · 100 dla skumulowanych rozmiarów do poziomu i włącznie.</summary>
    public static double Imbalance(long cumBid, long cumAsk) => cumBid + cumAsk == 0 ? 0 : (cumBid - cumAsk) * 100.0 / (cumBid + cumAsk);
}
