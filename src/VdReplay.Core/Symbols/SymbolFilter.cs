namespace VdReplay.Core.Symbols;

public static class SymbolFilter
{
    /// <summary>Filtr po nazwie lub opisie, bez rozróżniania wielkości liter. Pusta fraza zwraca całą listę.</summary>
    public static IReadOnlyList<SymbolItem> Apply(IEnumerable<SymbolItem> items, string? query)
    {
        var q = query?.Trim();
        if (string.IsNullOrEmpty(q)) return items.ToList();
        return items
            .Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || i.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }
}
