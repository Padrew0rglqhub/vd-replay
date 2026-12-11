using VdReplay.Core.Charting;

namespace VdReplay.Core.OrderFlow;

/// <summary>Wynik analizy jednej świecy: POC, Value Area i imbalance po skosie (poziomy numerowane jak <see cref="FootprintBar.Levels"/>).</summary>
public sealed class FpAnalysis
{
    public int PocPos = -1;
    public int VaLowPos = -1, VaHighPos = -1;
    /// <summary>Dla każdego poziomu: 0 = brak, 1..3 = numer progu imbalance, który zaznaczył poziom (sprzedaż na niższym poziomie pary, kupno na wyższym).</summary>
    public byte[] SellTier = [], BuyTier = [];
}

/// <summary>Strefa stacked imbalance: ≥ N kolejnych poziomów tego samego typu. Żyje od świecy <see cref="Candle"/> do pierwszej późniejszej świecy, której zakres ją przetnie.</summary>
public readonly record struct StackedZone(int Candle, int EndCandle, double PriceLow, double PriceHigh, bool Buy)
{
    /// <summary>EndCandle = -1: strefa żyje do końca danych.</summary>
    public bool Alive => EndCandle < 0;
}

public static class FpValue
{
    public static double Of(FpField f, in FpLevel l) => f switch
    {
        FpField.Volume => l.Volume,
        FpField.BuyVolume => l.Buy,
        FpField.SellVolume => l.Sell,
        FpField.Delta => l.Buy - l.Sell,
        FpField.Trades => l.Trades,
        FpField.BuyTrades => l.BuyTrades,
        FpField.SellTrades => l.SellTrades,
        FpField.BidAsk => Math.Max(l.Buy, l.Sell),
        FpField.DeltaPercent => l.Volume == 0 ? 0 : (l.Buy - l.Sell) * 100.0 / l.Volume,
        FpField.MaxOneTrade => l.MaxOne,
        FpField.AverageSize => l.Trades == 0 ? 0 : l.Volume / (double)l.Trades,
        _ => 0,
    };

    public static string Text(FpField f, in FpLevel l) => f switch
    {
        FpField.BidAsk => $"{l.Sell} x {l.Buy}",
        FpField.DeltaPercent => Math.Round(Of(f, l)).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%",
        FpField.AverageSize => Of(f, l).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
        _ => IntText((long)Of(f, l)),
    };

    private static readonly string[] Small = Enumerable.Range(0, 10000).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    /// <summary>Liczba jako tekst; małe wartości z tablicy (komórek jest tysiące na klatkę — bez alokacji).</summary>
    public static string IntText(long v) => v >= 0 && v < Small.Length ? Small[v] : v.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public static class FootprintAnalysis
{
    /// <summary>POC: poziom o największym wolumenie; remis → niższy poziom (poziomy rosnąco, bierzemy pierwszy z maksimum). -1 gdy brak poziomów.</summary>
    public static int Poc(FootprintBar f)
    {
        var best = -1; var bv = int.MinValue;
        for (var i = 0; i < f.Levels.Length; i++) if (f.Levels[i].Volume > bv) { bv = f.Levels[i].Volume; best = i; }
        return best;
    }

    /// <summary>
    /// Value Area: start od POC; w każdym kroku porównujemy JEDEN poziom poniżej i JEDEN powyżej obecnego zakresu i dołączamy
    /// większy (remis → dolny) aż suma osiągnie <paramref name="percent"/>% wolumenu świecy. Zwraca pozycje [low, high] w <see cref="FootprintBar.Levels"/>.
    /// </summary>
    public static (int Low, int High) ValueArea(FootprintBar f, int poc, int percent)
    {
        if (poc < 0) return (-1, -1);
        long total = 0;
        foreach (var l in f.Levels) total += l.Volume;
        int lo = poc, hi = poc;
        long sum = f.Levels[poc].Volume;
        while (sum * 100 < total * percent && (lo > 0 || hi < f.Levels.Length - 1))
        {
            var below = lo > 0 ? f.Levels[lo - 1].Volume : -1;
            var above = hi < f.Levels.Length - 1 ? f.Levels[hi + 1].Volume : -1;
            if (below >= above) { lo--; sum += f.Levels[lo].Volume; }   // remis → dolny
            else { hi++; sum += f.Levels[hi].Volume; }
        }
        return (lo, hi);
    }

    /// <summary>
    /// Imbalance po skosie: para sąsiednich poziomów (niższy i, wyższy i+1, odstęp = jeden krok): SELL niższego vs BUY wyższego.
    /// Sprzedażowy na niższym, gdy Sell(i) ≠ 0 i (Buy(i+1) = 0 lub Sell/Buy ≥ próg); kupnowy na wyższym, gdy Buy(i+1) ≠ 0 i (Sell(i) = 0 lub Buy/Sell ≥ próg).
    /// Progi sprawdzane od najwyższego — wygrywa pierwszy włączony pasujący. Para pomijana, gdy obie wartości &lt; FilteredValue albo SkipZero i któraś = 0.
    /// </summary>
    public static (byte[] Sell, byte[] Buy) Imbalance(FootprintBar f, FootprintSettings s)
    {
        var n = f.Levels.Length;
        var sell = new byte[n]; var buy = new byte[n];
        var tiers = s.ImbalanceTiers;
        if (tiers.Length == 0) return (sell, buy);
        for (var i = 0; i + 1 < n; i++)
        {
            ref readonly var lo = ref f.Levels[i]; ref readonly var up = ref f.Levels[i + 1];
            if (up.Idx - lo.Idx != f.Step) continue;
            long sl = lo.Sell, bu = up.Buy;
            if (sl < s.FilteredValue && bu < s.FilteredValue) continue;
            if (s.SkipZero && (sl == 0 || bu == 0)) continue;
            if (sl != 0)
            {
                foreach (var (level, pct) in tiers)
                    if (bu == 0 || sl * 100 >= bu * pct) { sell[i] = (byte)level; break; }
            }
            if (bu != 0)
            {
                foreach (var (level, pct) in tiers)
                    if (sl == 0 || bu * 100 >= sl * pct) { buy[i + 1] = (byte)level; break; }
            }
        }
        return (sell, buy);
    }

    public static FpAnalysis Analyze(FootprintBar f, FootprintSettings s)
    {
        var a = new FpAnalysis();
        if (f.Levels.Length == 0) return a;
        if (s.PocOn || s.VaOn)
        {
            a.PocPos = Poc(f);
            if (s.VaOn) (a.VaLowPos, a.VaHighPos) = ValueArea(f, a.PocPos, s.VaPercent);
        }
        if (s.ImbalanceOn) (a.SellTier, a.BuyTier) = Imbalance(f, s);
        else { a.SellTier = new byte[f.Levels.Length]; a.BuyTier = new byte[f.Levels.Length]; }
        return a;
    }

    /// <summary>
    /// Strefy stacked imbalance dla świec <paramref name="c"/>[firstIdx + k] (<paramref name="fps"/>[k], <paramref name="an"/>[k] — null = brak footprintu).
    /// Strefa = ≥ <c>StackedCount</c> kolejnych poziomów tego samego typu; żyje do pierwszej późniejszej świecy, której [Low, High] ją przecina.
    /// </summary>
    public static List<StackedZone> StackedZones(Candle[] c, int firstIdx, FootprintBar?[] fps, FpAnalysis?[] an, FootprintSettings s, double tickSize)
    {
        var zones = new List<StackedZone>();
        if (!s.StackedOn || !s.ImbalanceOn) return zones;
        for (var k = 0; k < fps.Length; k++)
        {
            var f = fps[k]; var a = an[k];
            if (f is null || a is null) continue;
            AddRuns(zones, f, a.BuyTier, buy: true, firstIdx + k, s.StackedCount, tickSize);
            AddRuns(zones, f, a.SellTier, buy: false, firstIdx + k, s.StackedCount, tickSize);
        }
        for (var z = 0; z < zones.Count; z++)
        {
            var zone = zones[z];
            var end = -1;
            for (var j = zone.Candle + 1; j < firstIdx + fps.Length && j < c.Length; j++)
                if (c[j].Low <= zone.PriceHigh && c[j].High >= zone.PriceLow) { end = j; break; }
            zones[z] = zone with { EndCandle = end };
        }
        return zones;
    }

    private static void AddRuns(List<StackedZone> zones, FootprintBar f, byte[] tier, bool buy, int candle, int minCount, double tick)
    {
        var i = 0;
        while (i < tier.Length)
        {
            if (tier[i] == 0) { i++; continue; }
            var j = i;
            while (j + 1 < tier.Length && tier[j + 1] != 0 && f.Levels[j + 1].Idx - f.Levels[j].Idx == f.Step) j++;
            if (j - i + 1 >= minCount)
            {
                var lo = f.Levels[i].Idx * tick - tick / 2;   // komórka poziomu obejmuje [cena − pół ticka, cena − pół ticka + krok]
                var hi = f.Levels[j].Idx * tick - tick / 2 + f.Step * tick;
                zones.Add(new StackedZone(candle, -1, lo, hi, buy));
            }
            i = j + 1;
        }
    }
}
