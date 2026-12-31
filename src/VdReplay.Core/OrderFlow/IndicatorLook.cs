using VdReplay.Core.Charting;

namespace VdReplay.Core.OrderFlow;

/// <summary>
/// Zakładka „Visibility” okna ustawień wskaźnika: na jakich interwałach wskaźnik się rysuje.
/// Każda jednostka wykresu (minuty, godziny, dni) ma przełącznik i zakres od–do; domyślnie wszystko widoczne.
/// </summary>
public sealed class IntervalVisibility
{
    public const int MaxMinutes = 1439, MaxHours = 168, MaxDays = ChartInterval.MaxDays;

    public bool Minutes { get; set; } = true;
    public int MinutesFrom { get; set; } = 1;
    public int MinutesTo { get; set; } = MaxMinutes;
    public bool Hours { get; set; } = true;
    public int HoursFrom { get; set; } = 1;
    public int HoursTo { get; set; } = MaxHours;
    public bool Days { get; set; } = true;
    public int DaysFrom { get; set; } = 1;
    public int DaysTo { get; set; } = MaxDays;

    public bool Shows(ChartInterval iv) => iv.Unit switch
    {
        'm' => Minutes && iv.Value >= MinutesFrom && iv.Value <= MinutesTo,
        'h' => Hours && iv.Value >= HoursFrom && iv.Value <= HoursTo,
        'V' or 'T' => true,   // świece wolumenowe/tickowe: wskaźnik zawsze widoczny (zakresy dotyczą interwałów czasowych)
        _ => Days && iv.Value >= DaysFrom && iv.Value <= DaysTo,
    };

    public bool IsDefault => Minutes && Hours && Days && MinutesFrom == 1 && MinutesTo == MaxMinutes && HoursFrom == 1 && HoursTo == MaxHours && DaysFrom == 1 && DaysTo == MaxDays;

    public IntervalVisibility Clone() => (IntervalVisibility)MemberwiseClone();

    public void Normalize()
    {
        (MinutesFrom, MinutesTo) = Range(MinutesFrom, MinutesTo, MaxMinutes);
        (HoursFrom, HoursTo) = Range(HoursFrom, HoursTo, MaxHours);
        (DaysFrom, DaysTo) = Range(DaysFrom, DaysTo, MaxDays);
    }

    private static (int, int) Range(int from, int to, int max)
    {
        from = Math.Clamp(from, 1, max); to = Math.Clamp(to, 1, max);
        return from <= to ? (from, to) : (to, from);
    }
}

/// <summary>Kolory wbudowanego wskaźnika (zakładka „Inputs”): klucz w <see cref="IndicatorSettings.Colors"/>, nazwa w UI, pędzel motywu jako kolor domyślny.</summary>
public sealed record IndicatorColorSlot(string Key, string Label, string DefaultBrush);

public static class IndicatorLook
{
    public static IReadOnlyList<IndicatorColorSlot> ColorSlots(string id) => id switch
    {
        IndicatorRegistry.Volume => [new("volume.up", "Up volume", "AccentBrush"), new("volume.down", "Down volume", "DownBrush")],
        IndicatorRegistry.Delta => [new("delta.up", "Positive", "AccentBrush"), new("delta.down", "Negative", "DownBrush")],
        IndicatorRegistry.Cvd => [new("cvd.up", "Up candles", "AccentBrush"), new("cvd.down", "Down candles", "DownBrush"), new("cvd.ma", "Moving average", "VaBrush")],
        IndicatorRegistry.Heatmap =>
        [
            new("heatmap.low", "Small size", "DepthLowBrush"), new("heatmap.mid1", "Medium size", "DepthMid1Brush"),
            new("heatmap.mid2", "Large size", "DepthMid2Brush"), new("heatmap.high", "Largest size", "DepthHighBrush"),
            new("heatmap.bid", "Bid (separate colors)", "DepthBidBrush"), new("heatmap.ask", "Ask (separate colors)", "DepthAskBrush"),
        ],
        _ => [],
    };

    /// <summary>
    /// Przenosi ustawienia JEDNEGO wskaźnika z <paramref name="src"/> do <paramref name="dst"/> (parametry, kolory, widoczność) — dla „Cancel”
    /// (migawka sprzed otwarcia okna), „Reset settings” (nowe <see cref="IndicatorSettings"/>) i zapisanych ustawień domyślnych.
    /// Nie rusza tego, czy wskaźnik jest dodany ani ukryty, ani wysokości podokna.
    /// </summary>
    public static void CopyLook(IndicatorSettings src, IndicatorSettings dst, string id)
    {
        switch (id)
        {
            case IndicatorRegistry.Cvd: dst.Reset = src.Reset; dst.CvdMa = src.CvdMa; dst.CvdMaPeriod = src.CvdMaPeriod; break;
            case IndicatorRegistry.Heatmap: dst.Heat = (src.Heat ?? new()).Clone(); break;
            case IndicatorRegistry.ProfileLevels: { var on = dst.ProfileLevels.Enabled; dst.ProfileLevels = IndicatorSettings.JsonClone(src.ProfileLevels ?? new()); dst.ProfileLevels.Enabled = on; break; }
            case IndicatorRegistry.FlowMap: { var on = dst.FlowMap.Enabled; dst.FlowMap = IndicatorSettings.JsonClone(src.FlowMap ?? new()); dst.FlowMap.Enabled = on; break; }
        }
        var prefix = id + ".";
        foreach (var k in dst.Colors.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) dst.Colors.Remove(k);
        foreach (var (k, v) in src.Colors.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal))) dst.Colors[k] = v;
        if (src.Visibility.TryGetValue(id, out var vis)) dst.Visibility[id] = vis.Clone(); else dst.Visibility.Remove(id);
        if (dst.CustomState(id) is { } d)
        {
            var s = src.CustomState(id);
            d.Inputs = new(s?.Inputs ?? []); d.Colors = [.. s?.Colors ?? []];
        }
    }
}
