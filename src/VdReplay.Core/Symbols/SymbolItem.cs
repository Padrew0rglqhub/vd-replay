namespace VdReplay.Core.Symbols;

/// <summary>Pozycja listy symboli. Cena jest tekstem; „—” oznacza brak danych.</summary>
public sealed record SymbolItem(string Name, string Description, string Price = "—");

public static class SymbolCatalog
{
    public static IReadOnlyList<SymbolItem> Default { get; } =
    [
        new("MNQ", "Micro E-mini Nasdaq 100 futures"),
        new("ES", "S&P 500 futures (MES)"),
        new("MGC", "Micro Gold futures"),
    ];
}
