using VdReplay.Core.OrderFlow;

namespace VdReplay.App;

internal static partial class Autoplay
{
    /// <summary>Pomiary: VDR_HISTORY=all wyłącza ograniczenie historii wszystkich narzędzi (zachowanie sprzed ustawienia History) — do porównania na tym samym pliku wykonywalnym.</summary>
    static partial void ApplyHistoryOverride(ChartViewModel c)
    {
        if (Environment.GetEnvironmentVariable("VDR_HISTORY") != "all") return;
        c.Footprint.History = HistorySpan.Unlimited();
        foreach (var s in c.Va.Steps) s.History = HistorySpan.Unlimited();
        foreach (var s in c.Va.Vwaps) s.History = HistorySpan.Unlimited();
        foreach (var s in c.Va.Power) s.History = HistorySpan.Unlimited();
        c.Va.TimeStats.History = HistorySpan.Unlimited(); c.Va.TimeHist.History = HistorySpan.Unlimited();
        c.Indicators.History = HistorySpan.Unlimited();
    }
}
