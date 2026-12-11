namespace VdReplay.Core.OrderFlow;

/// <summary>
/// Globalne ustawienia History (zapisywane w settings.json, nie w sesji ani wykresie): Cluster, Step profile #1-#5, VWAP #1-#5, Big trades #1-#5,
/// Time statistics, Time histogram, Delta/CVD. Wszystkie wykresy trzymają TE SAME obiekty <see cref="HistorySpan"/> (patrz <see cref="Bind"/>),
/// więc zmiana w jednym oknie ustawień obowiązuje od razu wszędzie, a po restarcie i po zmianie sesji wraca z pliku.
/// </summary>
public sealed class HistoryGlobals
{
    public const int Slots = 5;

    public HistorySpan Cluster { get; set; } = HistorySpan.Defaults.Cluster;
    public HistorySpan[] Step { get; set; } = Fill(HistorySpan.Defaults.Step);
    public HistorySpan[] Vwap { get; set; } = Fill(HistorySpan.Defaults.Vwap);
    public HistorySpan[] Power { get; set; } = Fill(HistorySpan.Defaults.Power);
    public HistorySpan TimeStats { get; set; } = HistorySpan.Defaults.TimeStats;
    public HistorySpan TimeHist { get; set; } = HistorySpan.Defaults.TimeHist;
    public HistorySpan Delta { get; set; } = HistorySpan.Defaults.Panes;

    private static HistorySpan[] Fill(HistorySpan v) => Enumerable.Range(0, Slots).Select(_ => v.Clone()).ToArray();

    /// <summary>Po wczytaniu z pliku: braki i złe długości tablic uzupełnione domyślnymi, wartości w granicach.</summary>
    public void Normalize()
    {
        Cluster ??= HistorySpan.Defaults.Cluster; TimeStats ??= HistorySpan.Defaults.TimeStats; TimeHist ??= HistorySpan.Defaults.TimeHist; Delta ??= HistorySpan.Defaults.Panes;
        Step = Fit(Step, HistorySpan.Defaults.Step); Vwap = Fit(Vwap, HistorySpan.Defaults.Vwap); Power = Fit(Power, HistorySpan.Defaults.Power);
        foreach (var h in All()) h.Normalize();
    }

    private static HistorySpan[] Fit(HistorySpan[]? a, HistorySpan def)
    {
        var r = new HistorySpan[Slots];
        for (var i = 0; i < Slots; i++) r[i] = a is not null && i < a.Length && a[i] is not null ? a[i] : def.Clone();
        return r;
    }

    private IEnumerable<HistorySpan> All() => new[] { Cluster, TimeStats, TimeHist, Delta }.Concat(Step).Concat(Vwap).Concat(Power);

    /// <summary>Krótki podpis wartości (do wykrycia zmiany).</summary>
    public string Signature() => string.Join("|", All().Select(h => h.All ? "A" : h.Value + h.Unit.ToString()[0].ToString()));

    /// <summary>Migracja: globalne wartości = to, co ma teraz dany wykres (raz, gdy w ustawieniach jeszcze nic nie ma).</summary>
    public static HistoryGlobals From(FootprintSettings? fp, VaSettings? va, IndicatorSettings? ind)
    {
        var g = new HistoryGlobals();
        if (fp is not null) g.Cluster = fp.History.Clone();
        if (ind is not null) g.Delta = ind.History.Clone();
        if (va is not null)
        {
            for (var i = 0; i < Slots; i++)
            {
                if (i < va.Steps.Length) g.Step[i] = va.Steps[i].History.Clone();
                if (i < va.Vwaps.Length) g.Vwap[i] = va.Vwaps[i].History.Clone();
                if (i < va.Power.Length) g.Power[i] = va.Power[i].History.Clone();
            }
            g.TimeStats = va.TimeStats.History.Clone(); g.TimeHist = va.TimeHist.History.Clone();
        }
        g.Normalize();
        return g;
    }

    /// <summary>Podpina wspólne obiekty do narzędzi wykresu (stare wartości z sesji/wykresu są ignorowane).</summary>
    public void Bind(FootprintSettings fp, VaSettings va, IndicatorSettings ind)
    {
        BindFootprint(fp); ind.History = Delta;
        for (var i = 0; i < Slots; i++)
        {
            if (i < va.Steps.Length) va.Steps[i].History = Step[i];
            if (i < va.Vwaps.Length) va.Vwaps[i].History = Vwap[i];
            if (i < va.Power.Length) va.Power[i].History = Power[i];
        }
        va.TimeStats.History = TimeStats; va.TimeHist.History = TimeHist;
    }

    public void BindFootprint(FootprintSettings fp) => fp.History = Cluster;
}
