using System.Text.Json.Serialization;

namespace VdReplay.Core.Trading.Prop;

/// <summary>Rodzaj max loss: stała podłoga, trailing ze szczytu equity (z niezrealizowanym), trailing ze szczytu salda na koniec dnia.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DrawdownKind>))]
public enum DrawdownKind { Static, IntradayTrailing, EodTrailing }

/// <summary>
/// Zasady challenge'u prop firmy na koncie SIM (wpisuje je user — zero wbudowanych firm). Każde pole null = bez limitu.
/// Kwoty w USD, godziny handlu w czasie Nowego Jorku, dzień handlowy kończy się o 17:00 NY (<see cref="SimStats.TradingDay"/>).
/// </summary>
public sealed class PropRules
{
    /// <summary>Wielkość konta = saldo startowe SIM (null = obecne saldo startowe sesji).</summary>
    public double? AccountSize { get; set; }
    /// <summary>Cel zysku (saldo − start) do zaliczenia.</summary>
    public double? ProfitTarget { get; set; }
    /// <summary>Max loss: odległość podłogi od startu / od szczytu.</summary>
    public double? MaxLoss { get; set; }
    public DrawdownKind Drawdown { get; set; } = DrawdownKind.Static;
    /// <summary>Trailing zatrzymuje się na: podłoga przestaje rosnąć po dojściu do tej kwoty salda (np. saldo startowe).</summary>
    public double? TrailingStopsAt { get; set; }
    /// <summary>Dzienny limit straty: P/L dnia (zamknięte + otwarte, od salda na starcie dnia).</summary>
    public double? DailyLossLimit { get; set; }
    /// <summary>Consistency: najlepszy dzień ≤ X% łącznego zysku (warunek zaliczenia, nie naruszenie).</summary>
    public double? ConsistencyPercent { get; set; }
    public int? MinTradingDays { get; set; }
    /// <summary>Max kontraktów mini (NQ, ES, GC…) — łącznie otwarte i możliwe po fillu zleceń oczekujących.</summary>
    public int? MaxMini { get; set; }
    /// <summary>Max kontraktów micro (MNQ, MES, MGC).</summary>
    public int? MaxMicro { get; set; }
    /// <summary>Godziny handlu od–do (czas NY); działają tylko oba naraz. Od &gt; do = przez północ.</summary>
    public TimeOnly? HoursFrom { get; set; }
    public TimeOnly? HoursTo { get; set; }
    /// <summary>Zakaz trzymania pozycji przez koniec dnia handlowego (17:00 NY).</summary>
    public bool NoOvernight { get; set; }

    [JsonIgnore]
    public bool HasHours => HoursFrom is not null && HoursTo is not null && HoursFrom != HoursTo;

    public PropRules Clone() => (PropRules)MemberwiseClone();
}

[JsonConverter(typeof(JsonStringEnumConverter<PropEventKind>))]
public enum PropEventKind { Started, DailyLimit, Unlocked, HoursClose, OvernightClose, Failed, Passed }

/// <summary>Zdarzenie challenge'u (czas replaya, µs epoch UTC).</summary>
public sealed class PropEvent
{
    public PropEventKind Kind { get; set; }
    public long Us { get; set; }
    public string Text { get; set; } = "";
    public PropEvent Clone() => (PropEvent)MemberwiseClone();
}

/// <summary>Stan challenge'u — część stanu SIM w dzienniku (cofanie replaya przywraca go jak saldo).</summary>
public sealed class PropState
{
    /// <summary>Dzień handlowy ostatniej oceny (long.MinValue = jeszcze nie oceniany).</summary>
    public long Day { get; set; } = long.MinValue;
    public long LastUs { get; set; } = long.MinValue;
    /// <summary>Saldo na starcie bieżącego dnia handlowego (podstawa dziennego limitu).</summary>
    public double DayStartBalance { get; set; }
    /// <summary>Szczyt: intraday = equity, EOD = saldo na koniec dnia, static = start.</summary>
    public double Peak { get; set; }
    public bool Failed { get; set; }
    public bool Passed { get; set; }
    /// <summary>Blokada po dziennym limicie do tej chwili (koniec dnia handlowego); null = brak.</summary>
    public long? LockUntilUs { get; set; }
    public List<PropEvent> Events { get; set; } = [];

    public PropState Clone()
    {
        var c = (PropState)MemberwiseClone();
        c.Events = Events.Select(e => e.Clone()).ToList();
        return c;
    }
}
