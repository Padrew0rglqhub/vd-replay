using VdReplay.Core.Charting;

namespace VdReplay.Core.Trading;

/// <summary>
/// Kontrakt handlowy symulatora. Underlying = symbol wykresu (UiName instrumentu: MNQ / ES / MGC), z którego płyną ceny — MNQ i NQ
/// chodzą po tych samych tickach (archiwum MNQ), różni je tylko wartość ticka. Commission = prowizja za kontrakt i stronę (USD).
/// </summary>
public sealed record ContractSpec(string Symbol, string Underlying, double TickSize, double TickValue, double Commission = 0)
{
    /// <summary>$ za punkt ceny jednego kontraktu.</summary>
    public double PointValue => TickValue / TickSize;
}

/// <summary>Specyfikacja kontraktów CME (tick, wartość ticka) dla instrumentów z archiwum. Prowizja domyślnie 0 (jak w starej platformie).</summary>
public static class Contracts
{
    public static IReadOnlyList<ContractSpec> Builtin { get; } =
    [
        new("MNQ", "MNQ", 0.25, 0.5),
        new("NQ", "MNQ", 0.25, 5),
        new("MES", "ES", 0.25, 1.25),
        new("ES", "ES", 0.25, 12.5),
        new("MGC", "MGC", 0.1, 1),
        new("GC", "MGC", 0.1, 10),
    ];

    /// <summary>Kontrakty wbudowane tych wykresów archiwum, które są na liście (bez symboli zajętych przez instrument usera, np. własny MES)
    /// + po jednym na instrument usera (symbol = underlying = nazwa instrumentu, wartość ticka i prowizja z JSON).</summary>
    public static IReadOnlyList<ContractSpec> All
    {
        get
        {
            var user = Instrument.User;
            var b = Builtin.Where(c => Instrument.Find(c.Underlying) is { IsUser: false }
                && user.All(i => !string.Equals(i.UiName, c.Symbol, StringComparison.OrdinalIgnoreCase)));
            return [.. b, .. user.Select(i => new ContractSpec(i.UiName, i.UiName, i.TickSize, i.TickValue, i.Commission))];
        }
    }

    /// <summary>Kontrakt po symbolu; nieznany = kontrakt o symbolu = underlying, tick 0,01 za $0,01 (jak FALLBACK w starej platformie).</summary>
    public static ContractSpec Get(string symbol) =>
        All.FirstOrDefault(c => string.Equals(c.Symbol, symbol, StringComparison.OrdinalIgnoreCase)) ?? new(symbol, symbol, 0.01, 0.01);

    /// <summary>Kontrakty handlowane na danym wykresie (mikro pierwszy — domyślny).</summary>
    public static IReadOnlyList<ContractSpec> ForUnderlying(string underlying) =>
        All.Where(c => string.Equals(c.Underlying, Instrument.Canonical(underlying), StringComparison.OrdinalIgnoreCase)).ToArray();

    /// <summary>Domyślny kontrakt wykresu: mikro (MNQ / MES / MGC).</summary>
    public static string DefaultFor(string underlying) => ForUnderlying(underlying).FirstOrDefault()?.Symbol ?? underlying;

    /// <summary>Zaokrąglenie ceny do ticka kontraktu.</summary>
    public static double RoundToTick(double price, double tick) => tick > 0 ? Math.Round(Math.Round(price / tick) * tick, 10) : price;
}
