namespace VdReplay.Core.Depth;

/// <summary>Skala koloru heatmapy: Auto = percentyl rozmiarów w widocznym rastrze, Manual = stała liczba kontraktów = pełny kolor.</summary>
public enum HeatScale { Auto, Manual }

/// <summary>Bid i ask jedną skalą (gradient z motywu) albo osobnymi kolorami (Bid / Ask z motywu, jasność wg rozmiaru).</summary>
public enum HeatSides { Combined, Separate }

/// <summary>
/// Ustawienia wskaźnika „Heatmap (order book)”. Komórka czas × cena = średni rozmiar na poziomie w przedziale czasu komórki
/// (średnia po migawkach przedziału; luka się nie liczy). Wiersz łączący kilka ticków = suma ticków.
/// </summary>
public sealed class HeatmapSettings
{
    public HeatScale Scale { get; set; } = HeatScale.Auto;
    /// <summary>Auto: percentyl niezerowych komórek, który dostaje pełny kolor (wyżej = mniej „przepalonych” komórek).</summary>
    public double Percentile { get; set; } = 97;
    /// <summary>Manual: rozmiar (kontrakty) dający pełny kolor.</summary>
    public int ManualMax { get; set; } = 60;
    /// <summary>Krycie warstwy 5–100 %.</summary>
    public int Opacity { get; set; } = 85;
    public HeatSides Sides { get; set; } = HeatSides.Combined;
    /// <summary>Komórki o średnim rozmiarze poniżej tej liczby są przezroczyste (0 = pokazuj wszystko).</summary>
    public int MinSize { get; set; }

    public HeatmapSettings Clone() => (HeatmapSettings)MemberwiseClone();

    public void Normalize()
    {
        if (!Enum.IsDefined(Scale)) Scale = HeatScale.Auto;
        if (!Enum.IsDefined(Sides)) Sides = HeatSides.Combined;
        Percentile = double.IsFinite(Percentile) ? Math.Clamp(Percentile, 50, 99.9) : 97;
        ManualMax = Math.Clamp(ManualMax, 1, 100_000);
        Opacity = Math.Clamp(Opacity, 5, 100);
        MinSize = Math.Clamp(MinSize, 0, 100_000);
    }

    /// <summary>Parametry w legendzie, np. „Auto 97%” albo „Max 60 · bid/ask · ≥5”.</summary>
    public string Params() =>
        (Scale == HeatScale.Auto ? $"Auto {Percentile.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}%" : $"Max {ManualMax}")
        + (Sides == HeatSides.Separate ? " bid/ask" : "") + (MinSize > 0 ? $" ≥{MinSize}" : "");

    public string Key() => $"{Scale}|{Percentile}|{ManualMax}|{Opacity}|{Sides}|{MinSize}";
}
