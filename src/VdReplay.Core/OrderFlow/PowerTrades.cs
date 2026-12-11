using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>Strefa Big trades: okno czasu i ceny, w którym przeszedł duży wolumen. BasisRatio = wolumen strefy / średni wolumen okna o tej samej długości z przedziału bazowego tuż przed strefą (0 = brak bazy).</summary>
public sealed record PowerZone(long StartUs, long EndUs, long Volume, long Buy, long Sell, double PriceLow, double PriceHigh, double BasisRatio, double Vwap = 0)
{
    /// <summary>Cena znacznika: VWAP transakcji w strefie (INFERRED), a gdy brak — środek zakresu cen.</summary>
    public double MarkerPrice => Vwap > 0 ? Vwap : (PriceLow + PriceHigh) / 2;
    /// <summary>Stosunek do bazy w procentach (100 = tyle co średni wolumen okna z przedziału bazowego).</summary>
    public double BasisPercent => BasisRatio * 100;
    public double DeltaPercent => Volume > 0 ? (Buy - Sell) * 100.0 / Volume : 0;
}

/// <summary>
/// Wykrywanie Big trades z ticków: przesuwane okno <c>IntervalSec</c>; gdy wolumen (po filtrach strony i rozmiaru transakcji) w oknie ≥ <c>TotalVolume</c>, okno jest „aktywne”;
/// strefa = to okno (od pierwszej transakcji w oknie do tej, która przekroczyła próg); po wykryciu okno zaczyna się od nowa, więc strefy nie nakładają się i w ciągłym, gęstym handlu
/// powstaje ciąg stref o wolumenie rzędu progu (a nie jedna wielka strefa na całą sesję). Strefę przycinają filtry: sesja (tylko transakcje z okna), wysokość (w tickach), |delta %| i stosunek do bazy. Tylko ticki z [from, to) — w replayu <c>to</c> = T + 1 µs, więc nic z przyszłości.
/// </summary>
public static class PowerTrades
{
    public static List<PowerZone> Detect(TickDay td, long fromUs, long toUs, PowerTradeSettings s, double tickSize, Dictionary<(long, int), double>? basisMemo = null, IReadOnlyList<(long From, long To)>? sessionWindows = null)
    {
        var sc = new Scan(td, fromUs, sessionWindows);
        Advance(sc, toUs, s, tickSize, basisMemo);
        return sc.Zones;
    }

    /// <summary>
    /// Wznawialne przeszukiwanie ticków jednej doby od zadanego początku: strefy znalezione do chwili <c>t</c> nie zależą od tego, jak daleko skanowanie dojdzie później,
    /// więc kolejne wywołania <see cref="Advance"/> z większym <c>toUs</c> (replay: kolejna klatka) dokładają tylko nowe ticki, a przesuwanie widoku nie przelicza niczego.
    /// Wynik jest identyczny z jednorazowym <see cref="Detect"/> od tego samego początku do tego samego końca.
    /// </summary>
    public sealed class Scan
    {
        public TickDay Td { get; }
        internal readonly IReadOnlyList<(long From, long To)>? Windows;
        internal int Next, L; internal long Sum;
        internal Dictionary<long, long>? PerLevel;
        /// <summary>Podpis ustawień, z którymi skan był liczony (inny podpis = skan do wyrzucenia).</summary>
        public int Sig { get; internal set; } = int.MinValue;
        public List<PowerZone> Zones { get; } = [];
        /// <summary>Liczba ticków przeskanowanych tym obiektem (testy, pomiary).</summary>
        public int Scanned { get; internal set; }

        public Scan(TickDay td, long fromUs, IReadOnlyList<(long From, long To)>? sessionWindows = null)
        {
            Td = td; Windows = sessionWindows;
            Next = L = LowerBound(td, fromUs);
        }
    }

    /// <summary>Dokłada do <paramref name="sc"/> ticki o czasie &lt; <paramref name="toUs"/>.</summary>
    public static void Advance(Scan sc, long toUs, PowerTradeSettings s, double tickSize, Dictionary<(long, int), double>? basisMemo = null)
    {
        var td = sc.Td;
        sc.Sig = s.Signature();
        var end = LowerBound(td, toUs);
        if (sc.Next >= end) return;
        var intervalUs = s.IntervalSec * 1_000_000L;
        var windows = sc.Windows;
        bool Pass(int i) => Passes(td, i, s, windows);

        var sum = sc.Sum; var l = sc.L;
        var perLevel = sc.PerLevel;
        if (s.SameLevel && perLevel is null) perLevel = sc.PerLevel = [];
        long Level(int i) => (long)Math.Round(td.Price[i] / tickSize);

        var from = sc.Next;
        for (var r = from; r < end; r++)
        {
            if (Pass(r))
            {
                sum += td.Volume[r];
                if (perLevel is not null) { var k = Level(r); perLevel[k] = perLevel.GetValueOrDefault(k) + td.Volume[r]; }
            }
            while (td.TimeUs[r] - td.TimeUs[l] > intervalUs)
            {
                if (Pass(l))
                {
                    sum -= td.Volume[l];
                    if (perLevel is not null) { var k = Level(l); perLevel[k] -= td.Volume[l]; }
                }
                l++;
            }
            var active = perLevel is null ? sum >= s.TotalVolume : (Pass(r) && perLevel[Level(r)] >= s.TotalVolume);
            if (!active) continue;
            if (Build(td, l, r, s, tickSize, basisMemo, intervalUs, windows) is { } z) sc.Zones.Add(z);
            sum = 0; perLevel?.Clear(); l = r + 1;     // kolejna strefa wymaga świeżego wolumenu
        }
        sc.Scanned += end - from;
        sc.Next = end; sc.L = l; sc.Sum = sum;
    }

    private static PowerZone? Build(TickDay td, int zs, int ze, PowerTradeSettings s, double tickSize, Dictionary<(long, int), double>? memo, long intervalUs, IReadOnlyList<(long From, long To)>? windows)
    {
        long vol = 0, buy = 0, sell = 0; double pv = 0; double lo = double.MaxValue, hi = double.MinValue; long first = 0, last = 0; var any = false;
        for (var i = zs; i <= ze; i++)
        {
            if (!Passes(td, i, s, windows)) continue;
            var v = td.Volume[i];
            var ag = td.Aggressor[i];
            if (!any) { first = td.TimeUs[i]; any = true; }
            last = td.TimeUs[i];
            vol += v; pv += td.Price[i] * v; if (ag == TickDay.AggrBuy) buy += v; else if (ag == TickDay.AggrSell) sell += v;
            if (td.Price[i] < lo) lo = td.Price[i]; if (td.Price[i] > hi) hi = td.Price[i];
        }
        if (!any) return null;
        var heightTicks = (int)Math.Round((hi - lo) / tickSize) + 1;
        if (heightTicks < s.MinZoneTicks || heightTicks > s.MaxZoneTicks) return null;
        var delta = vol > 0 ? Math.Abs(buy - sell) * 100.0 / vol : 0;
        if (delta < s.FilterDelta) return null;

        double ratio;
        var key = (first, s.Signature());
        if (memo is null || !memo.TryGetValue(key, out ratio))
        {
            var basisUs = s.BasisSec * 1_000_000L;
            int b0 = LowerBound(td, first - basisUs), b1 = LowerBound(td, first);
            long bv = 0; for (var i = b0; i < b1; i++) bv += td.Volume[i];
            var avgWindow = bv * (double)intervalUs / basisUs;
            ratio = avgWindow > 0 ? vol / avgWindow : 0;
            if (memo is not null) { if (memo.Count > 5000) memo.Clear(); memo[key] = ratio; }
        }
        if (s.FilterBasis > 0 && ratio * 100 < s.FilterBasis) return null;
        return new PowerZone(first, last, vol, buy, sell, lo, hi, ratio, vol > 0 ? pv / vol : 0);
    }

    /// <summary>Czy transakcja <paramref name="i"/> liczy się do stref: rozmiar, strona i (gdy zadana) sesja.</summary>
    private static bool Passes(TickDay td, int i, PowerTradeSettings s, IReadOnlyList<(long From, long To)>? windows)
    {
        var v = td.Volume[i];
        if (v < s.MinTrade || v > s.MaxTrade) return false;
        if (s.Side == PtSide.Buy ? td.Aggressor[i] != TickDay.AggrBuy : s.Side == PtSide.Sell && td.Aggressor[i] != TickDay.AggrSell) return false;
        if (windows is null) return true;
        var sec = td.TimeUs[i] / 1_000_000L;
        foreach (var (a, b) in windows) if (sec >= a && sec < b) return true;
        return false;
    }

    private static int LowerBound(TickDay td, long us)
    {
        int lo = 0, hi = td.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (td.TimeUs[m] < us) lo = m + 1; else hi = m; }
        return lo;
    }
}

/// <summary>Czysta logika znaczników Big trades: rozmiar, krycie, trafienie myszą, treść dymku i dźwięk nowych stref (testowalne bez WPF).</summary>
public static class PowerMarker
{
    /// <summary>Średnica znacznika [px]: liniowo od <paramref name="minPx"/> (najmniejszy wolumen widocznych stref) do <paramref name="maxPx"/> (największy); jedna strefa = środek.</summary>
    public static double Diameter(long volume, long vMin, long vMax, int minPx, int maxPx)
    {
        if (vMax <= vMin) return vMax == 0 && vMin == 0 ? minPx : (minPx + maxPx) / 2.0;
        var t = Math.Clamp((volume - vMin) / (double)(vMax - vMin), 0, 1);
        return minPx + t * (maxPx - minPx);
    }

    /// <summary>Krycie wypełnienia 0.2–0.85 wg trybu: Default stałe, By delta rośnie z |delta %|, By filtered volume z wolumenem względem największego.</summary>
    public static double Opacity(PtColoring mode, PowerZone z, long vMax) => mode switch
    {
        PtColoring.ByDelta => 0.2 + 0.65 * Math.Clamp(Math.Abs(z.DeltaPercent) / 100.0, 0, 1),
        PtColoring.ByFilteredVolume => 0.2 + 0.65 * (vMax > 0 ? Math.Clamp(z.Volume / (double)vMax, 0, 1) : 0),
        _ => 0.45,
    };

    /// <summary>Trafienie punktu w znacznik o środku (cx, cy) i średnicy <paramref name="d"/>: koło, kwadrat albo trójkąt (wierzchołkiem w górę dla kupna, w dół dla sprzedaży).</summary>
    public static bool Hit(PtDisplay mode, double cx, double cy, double d, bool up, double px, double py)
    {
        var h = Math.Max(d, 6) / 2;                // znacznik ma co najmniej 6 px, żeby dało się go trafić
        double dx = px - cx, dy = py - cy;
        switch (mode)
        {
            case PtDisplay.Circle: return dx * dx + dy * dy <= h * h;
            case PtDisplay.Square: return Math.Abs(dx) <= h && Math.Abs(dy) <= h;
            case PtDisplay.Triangle:
                if (Math.Abs(dy) > h) return false;
                var frac = up ? (dy + h) / (2 * h) : (h - dy) / (2 * h);     // 0 przy wierzchołku, 1 przy podstawie
                return Math.Abs(dx) <= frac * h;
            default: return false;
        }
    }

    /// <summary>Linie dymku: „#N” i wartości wybrane w Info content (V, BV, SV, D %, BR %).</summary>
    public static List<string> TipLines(int n, PowerZone z, PowerTradeSettings s)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var l = new List<string> { "#" + n };
        if (s.InfoVolume) l.Add("V: " + z.Volume.ToString("N0", inv).Replace(',', ' '));
        if (s.InfoBuy) l.Add("BV: " + z.Buy.ToString("N0", inv).Replace(',', ' '));
        if (s.InfoSell) l.Add("SV: " + z.Sell.ToString("N0", inv).Replace(',', ' '));
        if (s.InfoDelta) l.Add("D: " + z.DeltaPercent.ToString("+0.00;-0.00;0.00", inv) + "%");
        if (s.InfoBasis) l.Add("BR: " + z.BasisPercent.ToString("0.00", inv) + "%");
        return l;
    }

    /// <summary>Nowe strefy do zasygnalizowania dźwiękiem: tylko podczas odtwarzania i tylko te, które skończyły się po ostatnio widzianym czasie (<paramref name="seenUs"/>).</summary>
    public static List<PowerZone> NewForAlert(IEnumerable<PowerZone> zones, long seenUs, bool playing) =>
        !playing || seenUs <= 0 ? [] : zones.Where(z => z.EndUs > seenUs).ToList();
}
