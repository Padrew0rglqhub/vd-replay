using System.Text.Json.Serialization;

namespace VdReplay.Core.OrderFlow;

/// <summary>Co pokazuje komórka footprintu (lista pól jak „Data type” w Volume Analysis; tylko pola liczone z poziomu ceny).</summary>
public enum FpField
{
    Volume, BuyVolume, SellVolume, Delta, Trades, BuyTrades, SellTrades, BidAsk, DeltaPercent, MaxOneTrade, AverageSize,
}

/// <summary>Gdzie stoi świeca względem komórek (Bar placement): po lewej, po prawej, na środku (świeca „w środku” klastra).</summary>
public enum FpPlacement { Left, Centered, Right }

/// <summary>
/// Ustawienia footprintu jednego wykresu (domyślne u Kacpra: Footprint #1 = Sell (Bid) | Buy (Ask), POC, Value Area 70%,
/// imbalance po skosie 300%, stacked od 3 poziomów). Zapisywane w sesji/układzie; <see cref="Enabled"/> = przycisk CLUSTER.
/// </summary>
public sealed class FootprintSettings
{
    public bool Enabled { get; set; }

    // treść komórek (#1: lewa i prawa połowa)
    public bool LeftOn { get; set; } = true;
    public FpField Left { get; set; } = FpField.SellVolume;
    public bool RightOn { get; set; } = true;
    public FpField Right { get; set; } = FpField.BuyVolume;

    /// <summary>Custom step: ile ticków w jednym poziomie (1 = krok ceny instrumentu).</summary>
    public int CustomStep { get; set; } = 1;
    /// <summary>FilteredValue: para poziomów, w której OBIE wartości są mniejsze, jest pomijana w imbalance.</summary>
    public int FilteredValue { get; set; }

    // imbalance (po skosie), progi w procentach (300 = 3×); wygrywa najwyższy spełniony próg
    public bool ImbalanceOn { get; set; } = true;
    public bool SkipZero { get; set; }
    public bool Imb1On { get; set; } = true;
    public bool Imb2On { get; set; }
    public bool Imb3On { get; set; }
    public int Imb1 { get; set; } = 300;
    public int Imb2 { get; set; } = 600;
    public int Imb3 { get; set; } = 900;

    // stacked imbalance
    public bool StackedOn { get; set; } = true;
    public int StackedCount { get; set; } = 3;

    // POC i Value Area (na wolumenie poziomu)
    public bool PocOn { get; set; } = true;
    public bool VaOn { get; set; } = true;
    public int VaPercent { get; set; } = 70;

    /// <summary>MaxValueCalculationMode: 0 = intensywność koloru względem maksimum świecy, 1 = względem maksimum widocznych świec.</summary>
    public int MaxMode { get; set; } = 1;
    public FpPlacement BarPlacement { get; set; } = FpPlacement.Left;
    /// <summary>Candle zone: półprzezroczysty korpus świecy pod komórkami.</summary>
    public bool CandleZone { get; set; } = true;
    /// <summary>Convert cluster to candles on zoom: przy oddaleniu (komórki za małe) zwykłe świece.</summary>
    public bool ConvertToCandles { get; set; } = true;

    /// <summary>History: jak daleko wstecz od ostatnich danych (replay: od T) świece mają komórki; starsze są zwykłymi świecami. Domyślnie 4 godziny.</summary>
    public HistorySpan History { get; set; } = HistorySpan.Defaults.Cluster;

    public FootprintSettings Clone() { var c = (FootprintSettings)MemberwiseClone(); c.History = (History ?? HistorySpan.Defaults.Cluster).Clone(); return c; }

    /// <summary>Naprawia wartości spoza zakresu (plik edytowany ręcznie, starsza wersja).</summary>
    public void Normalize()
    {
        History ??= HistorySpan.Defaults.Cluster; History.Normalize();
        CustomStep = Math.Clamp(CustomStep, 1, 1000);
        FilteredValue = Math.Clamp(FilteredValue, 0, 100000);
        Imb1 = Math.Clamp(Imb1, 100, 100000); Imb2 = Math.Clamp(Imb2, 100, 100000); Imb3 = Math.Clamp(Imb3, 100, 100000);
        StackedCount = Math.Clamp(StackedCount, 2, 50);
        VaPercent = Math.Clamp(VaPercent, 1, 100);
        MaxMode = MaxMode == 0 ? 0 : 1;
        if (!Enum.IsDefined(Left)) Left = FpField.SellVolume;
        if (!Enum.IsDefined(Right)) Right = FpField.BuyVolume;
        if (!Enum.IsDefined(BarPlacement)) BarPlacement = FpPlacement.Left;
    }

    /// <summary>Włączone progi imbalance, od najwyższego (jako numer 1..3 i próg w %).</summary>
    [JsonIgnore]
    public (int Level, int Percent)[] ImbalanceTiers
    {
        get
        {
            var l = new List<(int, int)>(3);
            if (Imb1On) l.Add((1, Imb1));
            if (Imb2On) l.Add((2, Imb2));
            if (Imb3On) l.Add((3, Imb3));
            l.Sort((a, b) => b.Item2.CompareTo(a.Item2));
            return l.ToArray();
        }
    }
}
