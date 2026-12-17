using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>Strefa Big trades (<c>Rth</c> = jej pierwsza transakcja była w części RTH dnia, inaczej ETH): okno czasu i ceny, w którym przeszedł duży wolumen. BasisRatio = wolumen strefy / cały wolumen z przedziału bazowego kończącego się na strefie (strefa wchodzi do bazy, więc ≤ 1; 0 = brak bazy).</summary>
public sealed record PowerZone(long StartUs, long EndUs, long Volume, long Buy, long Sell, double PriceLow, double PriceHigh, double BasisRatio, double Vwap = 0, bool Rth = false)
{
    /// <summary>Cena znacznika: VWAP transakcji w strefie (INFERRED), a gdy brak — środek zakresu cen.</summary>
    public double MarkerPrice => Vwap > 0 ? Vwap : (PriceLow + PriceHigh) / 2;
    /// <summary>Stosunek do bazy w procentach (100 = strefa to cały wolumen przedziału bazowego).</summary>
    public double BasisPercent => BasisRatio * 100;
    public double DeltaPercent => Volume > 0 ? (Buy - Sell) * 100.0 / Volume : 0;
}

/// <summary>
/// Wykrywanie Big trades z ticków. Strefa startuje od pierwszej transakcji (po filtrze rozmiaru), ma stałe okno <c>IntervalSec</c> liczone od tej transakcji i zbiera tylko transakcje
/// z pasma cen wokół ceny startowej (±połowa Max zone height). Strefa jest oceniana dopiero, gdy nadejdzie transakcja z czasem poza oknem: musi mieć wolumen ≥ <c>TotalVolume</c>,
/// wysokość ≥ Min zone height (w tickach), |delta %| ≥ Filter by Delta i stosunek do bazy ≥ Filter by Basis ratio. Zaliczona strefa jest zapisana, a nowa startuje od transakcji, która ją zamknęła;
/// odrzucona jest porzucana, a kolejne transakcje z ostatniego okna startują od nowa jako kandydaci. Dzięki temu w gęstym handlu powstaje jedna strefa na okno (z całym wolumenem okna),
/// a nie ciąg stref o wolumenie równym progowi. Strona i sesja odcinają transakcje całkowicie. Tylko ticki z [from, to) — w replayu <c>to</c> = T + 1 µs, więc nic z przyszłości.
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
    /// Wykrywanie z podziałem dnia na część ETH (ustawienia <paramref name="sEth"/>) i RTH (<paramref name="sRth"/>): <paramref name="rthParts"/> to okna RTH [From, To) w sekundach, rosnąco (<see cref="VaSessions.Windows"/>);
    /// wszystko poza nimi jest ETH. Strefa należy do części swojej pierwszej transakcji; na granicy części stan okna zaczyna się od nowa.
    /// </summary>
    public static List<PowerZone> Detect(TickDay td, long fromUs, long toUs, PowerTradeSettings sEth, PowerTradeSettings sRth, IReadOnlyList<(long From, long To)> rthParts, double tickSize, Dictionary<(long, int), double>? basisMemo = null)
    {
        var sc = new Scan(td, fromUs, null, rthParts);
        Advance(sc, toUs, sEth, tickSize, basisMemo, sRth);
        return sc.Zones;
    }

    /// <summary>Podpis ustawień obu części i wyłączeń części — inny podpis = skan do wyrzucenia.</summary>
    public static int SigOf(PowerTradeSettings sEth, PowerTradeSettings? sRth = null, bool ethOff = false, bool rthOff = false) =>
        HashCode.Combine(sEth.Signature(), sRth?.Signature() ?? 0, ethOff, rthOff);

    /// <summary>
    /// Wznawialne przeszukiwanie ticków jednej doby od zadanego początku: strefy znalezione do chwili <c>t</c> nie zależą od tego, jak daleko skanowanie dojdzie później,
    /// więc kolejne wywołania <see cref="Advance"/> z większym <c>toUs</c> (replay: kolejna klatka) dokładają tylko nowe ticki, a przesuwanie widoku nie przelicza niczego.
    /// Wynik jest identyczny z jednorazowym <see cref="Detect"/> od tego samego początku do tego samego końca.
    /// </summary>
    public sealed class Scan
    {
        public TickDay Td { get; }
        internal readonly IReadOnlyList<(long From, long To)>? Windows;
        /// <summary>Okna RTH [From, To) w sekundach (rosnąco); null = brak podziału na części (cały skan to część ETH). Wszystko poza oknami to część ETH.</summary>
        public IReadOnlyList<(long From, long To)>? RthParts { get; }
        /// <summary>Okna sesji instancji (ustawienie Session) dla części RTH; null = bez ograniczenia. Dla części ETH służy <see cref="Windows"/>.</summary>
        internal IReadOnlyList<(long From, long To)>? WindowsRth;
        /// <summary>Część wyłączona (jej instancja nie jest włączona albo część nie występuje na wykresie): jej transakcje nie tworzą stref.</summary>
        public bool EthOff { get; init; }
        public bool RthOff { get; init; }
        internal int PartIdx, CurPart = -1;
        internal IReadOnlyList<(long From, long To)>? CurWindows => CurPart == 1 ? WindowsRth : Windows;
        internal int Next;
        /// <summary>Strefa w budowie (kandydat): indeks pierwszej transakcji, czas startu, ostatnia dodana transakcja i sumy.</summary>
        internal bool Open; internal int ZStart, ZEnd; internal long ZLeftUs, ZRightUs, ZVol, ZBuy, ZSell; internal double ZPv, ZLo, ZHi, ZBandLo, ZBandHi;
        /// <summary>Podpis ustawień, z którymi skan był liczony (inny podpis = skan do wyrzucenia).</summary>
        public int Sig { get; internal set; } = int.MinValue;
        public List<PowerZone> Zones { get; } = [];
        /// <summary>Liczba ticków przeskanowanych tym obiektem (testy, pomiary).</summary>
        public int Scanned { get; internal set; }

        public Scan(TickDay td, long fromUs, IReadOnlyList<(long From, long To)>? sessionWindows = null, IReadOnlyList<(long From, long To)>? rthParts = null, IReadOnlyList<(long From, long To)>? sessionWindowsRth = null)
        {
            Td = td; Windows = sessionWindows; RthParts = rthParts; WindowsRth = sessionWindowsRth ?? (rthParts is null ? null : sessionWindows);
            Next = LowerBound(td, fromUs);
        }
    }

    /// <summary>Dokłada do <paramref name="sc"/> ticki o czasie &lt; <paramref name="toUs"/>.</summary>
    public static void Advance(Scan sc, long toUs, PowerTradeSettings s, double tickSize, Dictionary<(long, int), double>? basisMemo = null, PowerTradeSettings? sRth = null)
    {
        var td = sc.Td;
        sc.Sig = SigOf(s, sRth, sc.EthOff, sc.RthOff);
        var end = LowerBound(td, toUs);
        if (sc.Next >= end) return;
        var from = sc.Next;
        var sR = sRth ?? s;
        var parts = sc.RthParts;
        for (var r = from; r < end; r++)
        {
            var part = parts is null ? 0 : PartOf(sc, parts, td.TimeUs[r]);
            if (part != sc.CurPart)
            {
                // granica części: otwarta strefa kończy się tu (oceniana ustawieniami swojej części), nowa część zaczyna od czystego stanu
                if (sc.Open) { Evaluate(sc, sc.CurPart == 1 ? sR : s, tickSize, basisMemo); sc.Open = false; }
                sc.CurPart = part;
            }
            if (part == 1 ? sc.RthOff : sc.EthOff) continue;
            var ps = part == 1 ? sR : s;
            if (InScope(td, r, ps, sc.CurWindows)) Feed(sc, r, ps, tickSize, basisMemo);
        }
        sc.Scanned += end - from;
        sc.Next = end;
    }

    /// <summary>Część dnia transakcji o czasie <paramref name="us"/>: 1 = RTH (w którymś z okien), 0 = ETH. Wskaźnik okna tylko rośnie (ticki są rosnąco), więc bez alokacji i bez wyszukiwania.</summary>
    private static int PartOf(Scan sc, IReadOnlyList<(long From, long To)> parts, long us)
    {
        var sec = us / 1_000_000L; var j = sc.PartIdx;
        while (j < parts.Count && sec >= parts[j].To) j++;
        sc.PartIdx = j;
        return j < parts.Count && sec >= parts[j].From ? 1 : 0;
    }

    /// <summary>Podaje strefie transakcję <paramref name="i"/> (już po filtrze strony i sesji): ocenia zamykane okno, potem zakłada nową strefę albo dolicza do otwartej.</summary>
    private static void Feed(Scan sc, int i, PowerTradeSettings s, double tickSize, Dictionary<(long, int), double>? memo)
    {
        var td = sc.Td;
        var intervalUs = s.IntervalSec * 1_000_000L;
        if (sc.Open && td.TimeUs[i] >= sc.ZLeftUs + intervalUs)
        {
            var ok = Evaluate(sc, s, tickSize, memo);
            var start = sc.ZStart;
            sc.Open = false;
            if (!ok)
            {
                // odrzucona strefa: kolejne transakcje z ostatniego okna zaczynają od nowa (każda może założyć własną strefę); i też jest w tym zakresie
                for (var k = start + 1; k <= i; k++)
                    if (td.TimeUs[k] + intervalUs >= td.TimeUs[i] && InScope(td, k, s, sc.CurWindows)) Feed(sc, k, s, tickSize, memo);
                return;
            }
        }
        var v = td.Volume[i];
        if (v < s.MinTrade || v > s.MaxTrade) return;
        var p = td.Price[i];
        if (!sc.Open)
        {
            var half = tickSize * Math.Ceiling(s.MaxZoneTicks / 2.0);
            sc.Open = true; sc.ZStart = i; sc.ZLeftUs = td.TimeUs[i];
            sc.ZVol = sc.ZBuy = sc.ZSell = 0; sc.ZPv = 0; sc.ZLo = double.MaxValue; sc.ZHi = double.MinValue;
            sc.ZBandHi = p + half; sc.ZBandLo = p - half;
        }
        var eps = tickSize * 1e-6;
        if (p > sc.ZBandHi + eps || p < sc.ZBandLo - eps) return;
        if (s.SameLevel && sc.ZHi > double.MinValue && Math.Abs(p - sc.ZHi) > eps) return;
        sc.ZVol += v; sc.ZPv += p * v;
        if (td.Aggressor[i] == TickDay.AggrBuy) sc.ZBuy += v; else if (td.Aggressor[i] == TickDay.AggrSell) sc.ZSell += v;
        if (p < sc.ZLo) sc.ZLo = p; if (p > sc.ZHi) sc.ZHi = p;
        sc.ZRightUs = td.TimeUs[i]; sc.ZEnd = i;
    }

    /// <summary>Czy otwarta strefa spełnia filtry (wolumen, wysokość, delta, baza); gdy tak, dopisuje ją do <see cref="Scan.Zones"/>.</summary>
    private static bool Evaluate(Scan sc, PowerTradeSettings s, double tickSize, Dictionary<(long, int), double>? memo)
    {
        var td = sc.Td;
        if (sc.ZVol < s.TotalVolume) return false;
        if ((sc.ZHi - sc.ZLo) / tickSize + 1e-9 < s.MinZoneTicks) return false;
        if (Math.Abs(sc.ZBuy - sc.ZSell) * 100.0 / sc.ZVol < s.FilterDelta) return false;

        // baza: wolumen wszystkich transakcji (po filtrze strony i sesji) z przedziału bazowego kończącego się na ostatniej transakcji strefy; strefa liczy się do niego, więc ratio ≤ 100 %
        double ratio;
        var key = (sc.ZLeftUs, s.Signature());
        if (memo is null || !memo.TryGetValue(key, out ratio))
        {
            var from = td.TimeUs[sc.ZEnd] - s.BasisSec * 1_000_000L;
            long bv = 0;
            for (var k = sc.ZEnd; k >= 0 && td.TimeUs[k] >= from; k--)
                if (InScope(td, k, s, sc.CurWindows)) bv += td.Volume[k];
            ratio = bv > 0 ? Math.Round(sc.ZVol * 100.0 / bv, 2) / 100 : 0;
            if (memo is not null) { if (memo.Count > 5000) memo.Clear(); memo[key] = ratio; }
        }
        if (ratio * 100 < s.FilterBasis) return false;
        sc.Zones.Add(new PowerZone(sc.ZLeftUs, sc.ZRightUs, sc.ZVol, sc.ZBuy, sc.ZSell, sc.ZLo, sc.ZHi, ratio, sc.ZPv / sc.ZVol, sc.CurPart == 1));
        return true;
    }

    /// <summary>Czy transakcja <paramref name="i"/> w ogóle uczestniczy (strona i, gdy zadana, sesja); filtr rozmiaru dotyczy tylko budowy strefy.</summary>
    private static bool InScope(TickDay td, int i, PowerTradeSettings s, IReadOnlyList<(long From, long To)>? windows)
    {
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
