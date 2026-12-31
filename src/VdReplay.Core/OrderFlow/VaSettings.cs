using System.Text.Json;
using System.Text.Json.Serialization;

namespace VdReplay.Core.OrderFlow;

/// <summary>Profil boczny (Left / Right): okresy z listy, histogram o szerokości 20% pola wykresu, POC, Value Area, etykiety.</summary>
public sealed class SideProfileSettings : ProfileLook
{
    public bool Enabled { get; set; }
    public VaField Field { get; set; } = VaField.Volume;
    /// <summary>Zaznaczone okresy; domyślnie tylko 15 minutes.</summary>
    public List<VaPeriod> Periods { get; set; } = [VaPeriod.Min15];
    public int WidthPercent { get; set; } = 20;
    public bool PocOn { get; set; } = true;
    public bool VaOn { get; set; } = true;
    public int VaPercent { get; set; } = 70;
    public bool Labels { get; set; } = true;

    public bool Has(VaPeriod p) => Periods.Contains(p);
    public void Toggle(VaPeriod p) { if (!Periods.Remove(p)) Periods.Add(p); Periods.Sort(); }

    public void Normalize()
    {
        Periods ??= [];
        Periods = Periods.Where(Enum.IsDefined).Distinct().Order().ToList();
        if (!Enum.IsDefined(Field)) Field = VaField.Volume;
        NormalizeLook();
        WidthPercent = Math.Clamp(WidthPercent, 5, 100);
        VaPercent = Math.Clamp(VaPercent, 1, 100);
    }
}

/// <summary>
/// Obiekt „Custom profile” (dwa kliki na wykresie = zakres czasu): profil zakresu z ustawieniami jak Left/Right profile (§3.10.3, tabela narzędzi #36):
/// Custom step, Total, POC, Value Area (Full view), etykiety. Zakres w sekundach epoki UTC: od początku pierwszej świecy do końca ostatniej.
/// </summary>
public sealed class CustomProfile
{
    public int Id { get; set; }
    public long FromSec { get; set; }
    public long ToSec { get; set; }
    public VaField Field { get; set; } = VaField.Volume;
    /// <summary>Custom step: ticków w jednym wierszu (min 1); wiersze nigdy nie są węższe niż czytelne na ekranie.</summary>
    public int CustomStep { get; set; } = 1;
    public int WidthPercent { get; set; } = 100;
    public bool PocOn { get; set; } = true;
    public bool VaOn { get; set; } = true;
    public int VaPercent { get; set; } = 70;
    public bool Labels { get; set; } = true;
    public bool ShowTotals { get; set; } = true;

    public void Normalize()
    {
        if (!Enum.IsDefined(Field)) Field = VaField.Volume;
        CustomStep = Math.Clamp(CustomStep, 1, 1000);
        WidthPercent = Math.Clamp(WidthPercent, 5, 100);
        VaPercent = Math.Clamp(VaPercent, 1, 100);
        if (ToSec <= FromSec) ToSec = FromSec + 60;
    }
}

/// <summary>Cena świecy użyta w VWAP (Price type; domyślnie HLC/3).</summary>
public enum VaPrice { Open, High, Low, Close, HL2, HLC3, OHLC4 }

/// <summary>Wariant odchylenia VWAP: próbkowe odchylenie serii wartości VWAP w okresie albo „VWAP Variance” (domyślny).</summary>
public enum VwapStdType { StandardDeviation, VwapVariance }

/// <summary>VWAP #n: średnia ważona wolumenem, liczona od początku każdego okresu (albo kroczące okno), z pasmami odchylenia, MPD i przedłużeniami w prawo.</summary>
public sealed class VwapSettings
{
    public static readonly double[] BandMultipliers = [0.5, 1, 1.5, 2, 2.5];

    public bool Enabled { get; set; }
    public VaUnit Unit { get; set; } = VaUnit.Hours;
    public int Value { get; set; } = 1;
    public VaPrice Price { get; set; } = VaPrice.HLC3;
    public bool Rolling { get; set; }
    public int RollingPeriod { get; set; } = 20;
    public bool ShowPriceMarker { get; set; } = true;
    public bool ShowLabel { get; set; }
    public bool ShowStd { get; set; } = true;
    public VwapStdType StdType { get; set; } = VwapStdType.VwapVariance;
    /// <summary>Które z pięciu pasm (0,5 / 1 / 1,5 / 2 / 2,5 odchylenia) są pokazane; domyślnie 1× i 2×.</summary>
    public bool[] BandOn { get; set; } = [false, true, false, true, false];
    public bool ShowMpd { get; set; }
    public int MpdValue { get; set; } = 2;
    public bool ForwardExtensions { get; set; }
    public int ForwardCount { get; set; } = 1;
    /// <summary>History (tylko VWAP #1–#5; Custom VWAP ma własną kotwicę): linia liczy się i rysuje od granicy; domyślnie 1 tydzień.</summary>
    public HistorySpan History { get; set; } = HistorySpan.Defaults.Vwap;

    public void Normalize()
    {
        History ??= HistorySpan.Defaults.Vwap; History.Normalize();
        if (!Enum.IsDefined(Unit)) Unit = VaUnit.Hours;
        if (!Enum.IsDefined(Price)) Price = VaPrice.HLC3;
        if (!Enum.IsDefined(StdType)) StdType = VwapStdType.VwapVariance;
        Value = Math.Clamp(Value, 1, 1000);
        RollingPeriod = Math.Clamp(RollingPeriod, 2, 5000);
        MpdValue = Math.Clamp(MpdValue, 1, 20);
        ForwardCount = Math.Clamp(ForwardCount, 1, 10);
        var b = BandOn ?? [];
        BandOn = Enumerable.Range(0, 5).Select(i => i < b.Length && b[i]).ToArray();
        if (b.Length == 0) BandOn = [false, true, false, true, false];
    }

    /// <summary>Domyślne okresy ze specyfikacji: 1 Hour, 4 Hours, 1 Day, 3 Days, 1 Week.</summary>
    public static VwapSettings Default(int i) => i switch
    {
        1 => new() { Value = 4 }, 2 => new() { Unit = VaUnit.Days }, 3 => new() { Unit = VaUnit.Days, Value = 3 }, 4 => new() { Unit = VaUnit.Weeks }, _ => new(),
    };
}

/// <summary>Obiekt „Custom VWAP” (klik na wykresie = kotwica): Anchored — od kotwicy do ostatniej świecy, Custom — od lewej do prawej granicy. Reszta ustawień jak VWAP (cena, odchylenie, MPD).</summary>
public sealed class CustomVwap
{
    public int Id { get; set; }
    public bool Custom { get; set; }
    public long LeftSec { get; set; }
    public long RightSec { get; set; }
    public VwapSettings Cfg { get; set; } = new() { Enabled = true };

    public void Normalize()
    {
        Cfg ??= new() { Enabled = true };
        Cfg.Normalize();
        if (Custom && RightSec <= LeftSec) RightSec = LeftSec + 60;
    }
}

/// <summary>Wiersze Time statistics; kolejność = kolejność wierszy pod wykresem.</summary>
public enum StatCol
{
    Trades, BuyTrades, SellTrades, Volume, BuyVolume, BuyVolumePercent, SellVolume, SellVolumePercent, Delta, DeltaPercent, DeltaTrades, DeltaTradesPercent,
    MaxDelta, MinDelta, DeltaFinish, MinDeltaPercent, MaxDeltaPercent, CumulativeDelta, AverageSize, MaxOneTradeVolume,
}

/// <summary>Time statistics: tabela wierszy pod świecami (nazwa wiersza po prawej). Domyślnie włączone: Trades, Volume, B vol, S vol, Delta, Delta %.</summary>
public sealed class TimeStatsSettings
{
    public bool Enabled { get; set; }
    /// <summary>History: tabela ma komórki tylko dla świec od granicy; domyślnie 1 dzień.</summary>
    public HistorySpan History { get; set; } = HistorySpan.Defaults.TimeStats;
    public List<StatCol> Columns { get; set; } = [StatCol.Trades, StatCol.Volume, StatCol.BuyVolume, StatCol.SellVolume, StatCol.Delta, StatCol.DeltaPercent];

    /// <summary>Pełna kolejność wszystkich wierszy (też ukrytych) — kolejność listy w ustawieniach; stare zapisy bez tego pola dostają domyślną (kolejność enuma).</summary>
    public List<StatCol> Order { get; set; } = DefaultOrder();
    /// <summary>Wysokość wiersza tabeli (px): przeciąganie górnej krawędzi tabeli na wykresie; czcionka rośnie razem z wierszem.</summary>
    public double RowHeight { get; set; } = DefaultRowHeight;
    public const double DefaultRowHeight = 16, MinRowHeight = 12, MaxRowHeight = 48;

    public static List<StatCol> DefaultOrder() => Enum.GetValues<StatCol>().ToList();

    /// <summary>Wiersze do narysowania: widoczne, w kolejności <see cref="Order"/> (od góry do dołu pod świecami).</summary>
    [JsonIgnore] public List<StatCol> Visible => Order.Where(Columns.Contains).ToList();

    public bool Has(StatCol c) => Columns.Contains(c);
    public void Toggle(StatCol c) { if (!Columns.Remove(c)) Columns.Add(c); }
    public void ResetOrder() => Order = DefaultOrder();

    /// <summary>Przenosi wiersz na pozycję <paramref name="to"/> (indeks w <see cref="Order"/>, po wyjęciu wiersza); zwraca false, gdy nic się nie zmieniło.</summary>
    public bool Move(StatCol c, int to)
    {
        var from = Order.IndexOf(c);
        if (from < 0) return false;
        to = Math.Clamp(to, 0, Order.Count - 1);
        if (to == from) return false;
        Order.RemoveAt(from); Order.Insert(to, c);
        return true;
    }

    public void Normalize()
    {
        History ??= HistorySpan.Defaults.TimeStats; History.Normalize();
        RowHeight = double.IsFinite(RowHeight) ? Math.Clamp(RowHeight, MinRowHeight, MaxRowHeight) : DefaultRowHeight;
        Columns = (Columns ?? []).Where(Enum.IsDefined).Distinct().ToList();
        var ord = (Order ?? []).Where(Enum.IsDefined).Distinct().ToList();
        foreach (var c in Enum.GetValues<StatCol>()) if (!ord.Contains(c)) ord.Add(c);
        Order = ord;
    }
}

/// <summary>Wartości kolumn Time statistics ze świecy footprintu (wzory z opisu: Delta = Buy − Sell, % względem Volume, DeltaFinish = Delta − (Min lub Max delty o większym module)…).</summary>
public static class TimeStatsCalc
{
    public static string Name(StatCol c) => c switch
    {
        StatCol.Trades => "Trades", StatCol.BuyTrades => "Buy trades", StatCol.SellTrades => "Sell trades", StatCol.Volume => "Volume", StatCol.BuyVolume => "B vol",
        StatCol.BuyVolumePercent => "B vol %", StatCol.SellVolume => "S vol", StatCol.SellVolumePercent => "S vol %", StatCol.Delta => "Delta", StatCol.DeltaPercent => "Delta %",
        StatCol.DeltaTrades => "Delta trades", StatCol.DeltaTradesPercent => "Delta trades %", StatCol.MaxDelta => "Max delta", StatCol.MinDelta => "Min delta",
        StatCol.DeltaFinish => "Delta finish", StatCol.MinDeltaPercent => "Min delta %", StatCol.MaxDeltaPercent => "Max delta %", StatCol.CumulativeDelta => "Cum. delta",
        StatCol.AverageSize => "Avg size", _ => "Max trade",
    };

    public static bool IsPercent(StatCol c) => c is StatCol.BuyVolumePercent or StatCol.SellVolumePercent or StatCol.DeltaPercent or StatCol.DeltaTradesPercent or StatCol.MinDeltaPercent or StatCol.MaxDeltaPercent;
    /// <summary>Kolumny ze znakiem (kolor zielony/szary wg znaku).</summary>
    /// <summary>Wiersze z liczbą transakcji; pozostałe bez znaku — niebieskie.</summary>
    public static bool IsTradeCount(StatCol c) => c is StatCol.Trades or StatCol.BuyTrades or StatCol.SellTrades;

    public static bool IsSigned(StatCol c) => c is StatCol.Delta or StatCol.DeltaPercent or StatCol.DeltaTrades or StatCol.DeltaTradesPercent or StatCol.MaxDelta or StatCol.MinDelta or StatCol.DeltaFinish
        or StatCol.MinDeltaPercent or StatCol.MaxDeltaPercent or StatCol.CumulativeDelta;

    public static double Value(StatCol c, FootprintBar b, long cumulativeDelta = 0)
    {
        var vol = (double)b.Volume;
        double Pct(double x) => vol > 0 ? x / vol * 100 : 0;
        var dt = b.BuyTrades - b.SellTrades;
        return c switch
        {
            StatCol.Trades => b.Trades, StatCol.BuyTrades => b.BuyTrades, StatCol.SellTrades => b.SellTrades, StatCol.Volume => b.Volume,
            StatCol.BuyVolume => b.Buy, StatCol.BuyVolumePercent => Pct(b.Buy), StatCol.SellVolume => b.Sell, StatCol.SellVolumePercent => Pct(b.Sell),
            StatCol.Delta => b.Delta, StatCol.DeltaPercent => Pct(b.Delta), StatCol.DeltaTrades => dt, StatCol.DeltaTradesPercent => b.Trades > 0 ? (double)dt / b.Trades * 100 : 0,
            StatCol.MaxDelta => b.DMax, StatCol.MinDelta => b.DMin,
            StatCol.DeltaFinish => b.Delta - (Math.Abs(b.DMin) > Math.Abs(b.DMax) ? b.DMin : b.DMax),
            StatCol.MinDeltaPercent => Pct(b.DMin), StatCol.MaxDeltaPercent => Pct(b.DMax),
            StatCol.CumulativeDelta => cumulativeDelta, StatCol.AverageSize => b.Trades > 0 ? vol / b.Trades : 0,
            _ => b.Levels.Length == 0 ? 0 : b.Levels.Max(l => l.MaxOne),
        };
    }

    public static string Text(StatCol c, double v)
    {
        if (IsPercent(c)) return v.ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture) + "%";
        if (c == StatCol.AverageSize) return v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        var s = Math.Round(v).ToString(IsSigned(c) ? "+#,0;-#,0;0" : "#,0", System.Globalization.CultureInfo.InvariantCulture);
        return s.Replace(',', ' ');
    }
}

/// <summary>Time histogram: słupki na dole wykresu (wysokość 30% obszaru ceny), jeden słupek = jedna świeca; zastępuje zwykłe słupki wolumenu.</summary>
public sealed class TimeHistSettings
{
    public bool Enabled { get; set; }
    public int HeightPercent { get; set; } = 30;
    /// <summary>Data type: Volume (domyślnie), Buy volume, Sell volume, Delta (wysokość = |delta|, kolor wg znaku), Trades.</summary>
    public VaField Field { get; set; } = VaField.Volume;
    /// <summary>Max value calculation: true = maksimum z całej historii (domyślnie; tylko dla Volume), false = z widocznych świec.</summary>
    public bool FullHistory { get; set; } = true;
    /// <summary>History: słupki histogramu tylko dla świec od granicy (starsze: zwykłe słupki wolumenu, gdy włączone); domyślnie 1 dzień.</summary>
    public HistorySpan History { get; set; } = HistorySpan.Defaults.TimeHist;

    public void Normalize()
    {
        History ??= HistorySpan.Defaults.TimeHist; History.Normalize();
        HeightPercent = Math.Clamp(HeightPercent, 5, 90);
        if (!Enum.IsDefined(Field) || Field == VaField.BuySell) Field = VaField.Volume;
    }
}

/// <summary>Strona filtracji Big trades: wszystkie transakcje, tylko kupno (agresor K) albo tylko sprzedaż (agresor S).</summary>
public enum PtSide { All, Buy, Sell }

/// <summary>Sesja Big trades: None = cały czas; ETH / RTH / Custom jak w Step profile (<see cref="VaSessions"/>) — liczą się tylko transakcje z okna sesji.</summary>
public enum PtSession { None, Eth, Rth, Custom }

/// <summary>Wygląd strefy na wykresie: prostokąt obszaru albo znacznik (koło, kwadrat, trójkąt) na cenie i czasie strefy.</summary>
public enum PtDisplay { Area, Circle, Square, Triangle }

/// <summary>Kolorowanie: Default = kolor kierunku (kupno/sprzedaż), By delta = krycie rośnie z |delta %|, By filtered volume = krycie rośnie z wolumenem strefy.</summary>
public enum PtColoring { Default, ByDelta, ByFilteredVolume }

/// <summary>Big trades #n: strefy, w których w stałym oknie <see cref="IntervalSec"/> od pierwszej transakcji przeszło co najmniej <see cref="TotalVolume"/> wolumenu (patrz <see cref="PowerTrades"/>).</summary>
public sealed class PowerTradeSettings
{
    public bool Enabled { get; set; }
    public int TotalVolume { get; set; } = 100;
    public int IntervalSec { get; set; } = 5;
    public int BasisSec { get; set; } = 300;
    public PtSide Side { get; set; } = PtSide.All;
    /// <summary>Filtering volume by same price: strefa zbiera tylko transakcje po cenie swojej pierwszej transakcji.</summary>
    public bool SameLevel { get; set; }
    public int MinTrade { get; set; }
    public int MaxTrade { get; set; } = 100_000;
    public int MinZoneTicks { get; set; }
    public int MaxZoneTicks { get; set; } = 100_000;
    /// <summary>Filter by delta: minimalny |delta %| strefy (0 = bez filtra). Specyfikacja: 50 to wartość z workspace'u, w kodzie brak inicjalizatora — domyślnie więc bez filtra.</summary>
    public int FilterDelta { get; set; }
    /// <summary>Filter by basis ratio, %: minimalny udział wolumenu strefy w całym wolumenie przedziału bazowego kończącego się na strefie, w procentach (0 = bez filtra).</summary>
    public int FilterBasis { get; set; }
    /// <summary>Session: tylko transakcje z okna sesji (None = bez ograniczenia). Custom: od/do w minutach od północy czasu polskiego, jak w Step profile.</summary>
    public PtSession Session { get; set; } = PtSession.None;
    public int CustomFromMin { get; set; } = 15 * 60 + 30;
    public int CustomToMin { get; set; } = 17 * 60;
    /// <summary>History: strefy wykrywane tylko w tickach od granicy (replay: od T wstecz); domyślnie 1 dzień.</summary>
    public HistorySpan History { get; set; } = HistorySpan.Defaults.Power;

    // ── styl ──
    public bool ShowValue { get; set; } = true;
    /// <summary>Display mode; stare zapisy (bez pola) dostają Circle.</summary>
    public PtDisplay Display { get; set; } = PtDisplay.Circle;
    public int ValueFontSize { get; set; } = 10;
    public bool ValueBold { get; set; }
    /// <summary>Kolor wartości (HEX; null = domyślny tekst).</summary>
    public string? ValueColor { get; set; }
    /// <summary>Rozmiar znacznika [px]: wolumen najmniejszej widocznej strefy = Min, największej = Max (skala liniowa średnicy).</summary>
    public int MinSizePx { get; set; } = 5;
    public int MaxSizePx { get; set; } = 100;
    public PtColoring Coloring { get; set; } = PtColoring.ByDelta;
    /// <summary>Kolory kierunku (HEX; null = kolory kupna/sprzedaży z palety) i podświetlenia znacznika pod kursorem.</summary>
    public string? UpColor { get; set; }
    public string? DownColor { get; set; }
    public string? HighlightColor { get; set; }
    /// <summary>Dźwięk nowego power trade'u w replayu podczas odtwarzania: domyślnie wyłączony; pusty plik = dźwięk systemowy.</summary>
    public bool SoundUpOn { get; set; }
    public string SoundUpFile { get; set; } = "";
    public bool SoundDownOn { get; set; }
    public string SoundDownFile { get; set; } = "";

    // ── treść dymku (hover) ──
    public bool InfoVolume { get; set; } = true;
    public bool InfoBuy { get; set; } = true;
    public bool InfoSell { get; set; } = true;
    public bool InfoDelta { get; set; } = true;
    public bool InfoBasis { get; set; } = true;

    /// <summary>Kopiuje wszystkie ustawienia z <paramref name="src"/> do tego obiektu (obiekt zostaje ten sam); <see cref="History"/> jest globalne i zostaje.</summary>
    public void CopyFrom(PowerTradeSettings src)
    {
        foreach (var p in typeof(PowerTradeSettings).GetProperties())
            if (p.CanWrite && p.Name != nameof(History)) p.SetValue(this, p.GetValue(src));
    }

    public void Normalize()
    {
        History ??= HistorySpan.Defaults.Power; History.Normalize();
        TotalVolume = Math.Clamp(TotalVolume, 1, 10_000_000);
        IntervalSec = Math.Clamp(IntervalSec, 1, 3600);
        BasisSec = Math.Clamp(BasisSec, IntervalSec, 86_400);
        if (!Enum.IsDefined(Side)) Side = PtSide.All;
        if (!Enum.IsDefined(Session)) Session = PtSession.None;
        if (!Enum.IsDefined(Display)) Display = PtDisplay.Circle;
        if (!Enum.IsDefined(Coloring)) Coloring = PtColoring.ByDelta;
        CustomFromMin = Math.Clamp(CustomFromMin, 0, 1439); CustomToMin = Math.Clamp(CustomToMin, 0, 1439);
        MinTrade = Math.Max(0, MinTrade); MaxTrade = Math.Max(MinTrade, MaxTrade);
        MinZoneTicks = Math.Max(0, MinZoneTicks); MaxZoneTicks = Math.Max(MinZoneTicks, MaxZoneTicks);
        FilterDelta = Math.Clamp(FilterDelta, 0, 100); FilterBasis = Math.Clamp(FilterBasis, 0, 100_000);
        ValueFontSize = Math.Clamp(ValueFontSize, 7, 24);
        MinSizePx = Math.Clamp(MinSizePx, 2, 200); MaxSizePx = Math.Clamp(MaxSizePx, MinSizePx, 400);
        ValueColor = ProfileColor.Normalize(ValueColor); UpColor = ProfileColor.Normalize(UpColor); DownColor = ProfileColor.Normalize(DownColor); HighlightColor = ProfileColor.Normalize(HighlightColor);
        SoundUpFile ??= ""; SoundDownFile ??= "";
    }

    /// <summary>Okno sesji ze zmapowanego typu (null = None).</summary>
    [JsonIgnore] public StepSession? StepSessionOrNull => Session switch { PtSession.Eth => StepSession.Eth, PtSession.Rth => StepSession.Rth, PtSession.Custom => StepSession.Custom, _ => null };

    /// <summary>Podpis ustawień wpływających na wykrywanie (cache).</summary>
    public int Signature() => HashCode.Combine(HashCode.Combine(TotalVolume, IntervalSec, BasisSec, Side, SameLevel, MinTrade), MaxTrade, MinZoneTicks, MaxZoneTicks, FilterDelta, FilterBasis, HashCode.Combine(Session, CustomFromMin, CustomToMin));
}

/// <summary>Panel T&amp;S na wykresie (prawa strona): włączony = widoczny; BAR SELECT = klik świecy ładuje jej taśmę.</summary>
public sealed class TsSettings
{
    public bool Enabled { get; set; }
    public bool BarSelect { get; set; } = true;
}

/// <summary>Step profile #n: profil każdego kolejnego okresu (granice jak w VWAP), histogram od początku okresu o szerokości 40% okresu.</summary>
public sealed class StepProfileSettings : ProfileLook
{
    public bool Enabled { get; set; }
    public VaField Field { get; set; } = VaField.Volume;
    /// <summary>Period = co N jednostek (Unit/Value); Session = jeden profil na sesję. Stare zapisy bez pola = Period.</summary>
    public StepMode Mode { get; set; } = StepMode.Period;
    public StepSession Session { get; set; } = StepSession.Rth;
    /// <summary>Strona rysowania od pionowej linii początku okresu; stare zapisy (bez pola) = Right.</summary>
    public StepSide Side { get; set; } = StepSide.Right;
    /// <summary>Custom: od/do w minutach od północy czasu polskiego (To &lt;= From = przez północ).</summary>
    public int CustomFromMin { get; set; } = 15 * 60 + 30;
    public int CustomToMin { get; set; } = 17 * 60;
    public VaUnit Unit { get; set; } = VaUnit.Hours;
    public int Value { get; set; } = 1;
    /// <summary>History: profile tylko dla okresów (i danych) od granicy; domyślnie 1 miesiąc.</summary>
    public HistorySpan History { get; set; } = HistorySpan.Defaults.Step;
    public int WidthPercent { get; set; } = 40;
    public bool PocOn { get; set; } = true;
    public bool VaOn { get; set; } = true;
    public int VaPercent { get; set; } = 70;
    public bool Labels { get; set; } = true;

    public void Normalize()
    {
        History ??= HistorySpan.Defaults.Step; History.Normalize();
        if (!Enum.IsDefined(Field)) Field = VaField.Volume;
        if (!Enum.IsDefined(Unit)) Unit = VaUnit.Hours;
        if (!Enum.IsDefined(Mode)) Mode = StepMode.Period;
        if (!Enum.IsDefined(Side)) Side = StepSide.Right;
        if (!Enum.IsDefined(Session)) Session = StepSession.Rth;
        NormalizeLook();
        CustomFromMin = Math.Clamp(CustomFromMin, 0, 1439); CustomToMin = Math.Clamp(CustomToMin, 0, 1439);
        Value = Math.Clamp(Value, 1, 1000);
        WidthPercent = Math.Clamp(WidthPercent, 5, 100);
        VaPercent = Math.Clamp(VaPercent, 1, 100);
    }

    /// <summary>Skrót sesji do nagłówka sekcji: „RTH”, „ETH”, „15:30–17:00 PL”.</summary>
    [JsonIgnore] public string SessionLabel => VaSessions.Label(Session, CustomFromMin, CustomToMin);

    /// <summary>Domyślne z specyfikacji: #1 Volume 1 Hour, #2 Buy/Sell volume 1 Hour, #3 Delta 1 Hour, #4 Volume 1 Day, #5 Volume 1 Week.</summary>
    public static StepProfileSettings Default(int i) => i switch
    {
        1 => new() { Field = VaField.BuySell }, 2 => new() { Field = VaField.Delta },
        3 => new() { Unit = VaUnit.Days }, 4 => new() { Unit = VaUnit.Weeks }, _ => new(),
    };
}

/// <summary>
/// Ustawienia narzędzi Volume Analysis jednego wykresu (poza Cluster, który ma <see cref="FootprintSettings"/>): profile, VWAP, statystyki, Big trades, T&amp;S
/// i obiekty użytkownika. Zapisywane w układzie/sesji razem z wykresem. Domyślne wartości jak w specyfikacji wzorzec.
/// </summary>
public sealed class VaSettings
{
    public SideProfileSettings Left { get; set; } = new();
    public SideProfileSettings Right { get; set; } = new();

    public StepProfileSettings[] Steps { get; set; } = Enumerable.Range(0, 5).Select(StepProfileSettings.Default).ToArray();

    /// <summary>Obiekty „Custom profile” narysowane na wykresie.</summary>
    public VwapSettings[] Vwaps { get; set; } = Enumerable.Range(0, 5).Select(VwapSettings.Default).ToArray();

    public TsSettings Ts { get; set; } = new();
    public TimeStatsSettings TimeStats { get; set; } = new();
    public TimeHistSettings TimeHist { get; set; } = new();
    public PowerTradeSettings[] Power { get; set; } = Enumerable.Range(0, 5).Select(_ => new PowerTradeSettings()).ToArray();
    /// <summary>
    /// Ustawienia Big trades dla części RTH dnia; <see cref="Power"/> to wtedy część ETH. null = bez podziału (obie części liczone <see cref="Power"/>, tak jest bez presetów).
    /// Nie jest zapisywane w układzie — wczytują je presety (patrz <see cref="PowerPreset"/>). History jest wspólne i leży w <see cref="Power"/>.
    /// </summary>
    [JsonIgnore] public PowerTradeSettings[]? PowerRth { get; set; }

    /// <summary>Zestaw ustawień Big trades dla części dnia (RTH tylko, gdy jest podział).</summary>
    public PowerTradeSettings[] PowerFor(bool rth) => rth && PowerRth is not null ? PowerRth : Power;

    /// <summary>Tworzy (jeśli brak) zestaw dla części RTH jako kopię części ETH i zwraca go.</summary>
    public PowerTradeSettings[] EnsurePowerRth()
    {
        if (PowerRth is null) PowerRth = Power.Select(x => { var c = new PowerTradeSettings(); c.CopyFrom(x); c.History = x.History; return c; }).ToArray();
        return PowerRth;
    }

    /// <summary>Czy któraś instancja Big trades jest włączona w którejkolwiek części dnia.</summary>
    [JsonIgnore] public bool PowerOn => Power.Any(x => x.Enabled) || PowerRth?.Any(x => x.Enabled) == true;
    /// <summary>Prawy panel z tabelą stref Big trades (otwiera się razem z pierwszą włączoną instancją; przycisk w okienku go zamyka/otwiera).</summary>
    public bool PowerTable { get; set; }

    /// <summary>Order bubbles: zlecenia jako bańki na wykresie (patrz <see cref="OrderBubbles"/>); osobne od Big trades.</summary>
    public OrderBubbleSettings Bubbles { get; set; } = new();

    /// <summary>Tylko do wczytania starych zapisów: Profile levels jest teraz wskaźnikiem (<see cref="IndicatorSettings.ProfileLevels"/>); <see cref="ChartSpec.MigrateLegacy"/> przenosi i zeruje.</summary>
    [JsonPropertyName("Levels"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ProfileLevelsSettings? LegacyLevels { get; set; }

    /// <summary>Tylko do wczytania starych zapisów: Flow map jest teraz wskaźnikiem (<see cref="IndicatorSettings.FlowMap"/>); <see cref="ChartSpec.MigrateLegacy"/> przenosi i zeruje.</summary>
    [JsonPropertyName("Flow"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FlowMapSettings? LegacyFlow { get; set; }

    public List<CustomVwap> CustomVwaps { get; set; } = [];

    public int NextVwapId() => 1 + Math.Max(CustomVwaps.Select(x => x.Id).DefaultIfEmpty(0).Max(), 0);

    public List<CustomProfile> CustomProfiles { get; set; } = [];

    public int NextId() => 1 + Math.Max(CustomProfiles.Select(x => x.Id).DefaultIfEmpty(0).Max(), 0);

    public VaSettings Clone() => JsonSerializer.Deserialize<VaSettings>(JsonSerializer.Serialize(this))!;

    [JsonIgnore] public bool Any => Left.Enabled || Right.Enabled || Steps.Any(x => x.Enabled) || Vwaps.Any(x => x.Enabled) || CustomProfiles.Count > 0 || CustomVwaps.Count > 0 || Ts.Enabled || TimeStats.Enabled || TimeHist.Enabled || PowerOn || Bubbles.Enabled;

    /// <summary>Czy któreś narzędzie potrzebuje poziomów ceny z ticków (jak footprint).</summary>
    [JsonIgnore] public bool NeedsLevels => Left.Enabled || Right.Enabled || Steps.Any(x => x.Enabled) || CustomProfiles.Count > 0 || TimeStats.Enabled || (TimeHist.Enabled && TimeHist.Field != VaField.Volume) || PowerOn || Bubbles.Enabled;

    public void Normalize()
    {
        Left ??= new(); Right ??= new();
        Left.Normalize(); Right.Normalize();
        var st = Steps ?? [];
        Steps = Enumerable.Range(0, 5).Select(i => i < st.Length && st[i] is not null ? st[i] : StepProfileSettings.Default(i)).ToArray();
        foreach (var x in Steps) x.Normalize();
        Ts ??= new();
        TimeStats ??= new(); TimeStats.Normalize();
        TimeHist ??= new(); TimeHist.Normalize();
        Bubbles ??= new(); Bubbles.Normalize();
        LegacyLevels?.Normalize();
        LegacyFlow?.Normalize();
        var pw = Power ?? [];
        Power = Enumerable.Range(0, 5).Select(i => i < pw.Length && pw[i] is not null ? pw[i] : new PowerTradeSettings()).ToArray();
        foreach (var x in Power) x.Normalize();
        if (PowerRth is not null)
        {
            PowerRth = Enumerable.Range(0, 5).Select(i => i < PowerRth.Length && PowerRth[i] is not null ? PowerRth[i] : new PowerTradeSettings()).ToArray();
            for (var i = 0; i < 5; i++) { PowerRth[i].History = Power[i].History; PowerRth[i].Normalize(); }
        }
        var vw = Vwaps ?? [];
        Vwaps = Enumerable.Range(0, 5).Select(i => i < vw.Length && vw[i] is not null ? vw[i] : VwapSettings.Default(i)).ToArray();
        foreach (var x in Vwaps) x.Normalize();
        CustomVwaps = (CustomVwaps ?? []).Where(x => x is not null && x.LeftSec > 0).ToList();
        foreach (var x in CustomVwaps) x.Normalize();
        CustomProfiles = (CustomProfiles ?? []).Where(x => x is not null && x.ToSec > x.FromSec).ToList();
        foreach (var x in CustomProfiles) x.Normalize();
    }
}
