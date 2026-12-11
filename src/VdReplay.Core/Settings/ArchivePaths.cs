namespace VdReplay.Core.Settings;

public static class ArchivePaths
{
    /// <summary>Archiwum ticków CME autora (tiki/, parquet/, ksiega/) — używane tylko wtedy, gdy ten folder istnieje.</summary>
    public const string DefaultArchiveRoot = "";

    /// <summary>
    /// Korzeń archiwum: argument --archive, potem ustawienie, potem domyślny — o ile istnieje; inaczej folder danych apki
    /// (u innych ludzi: &lt;data&gt;, wtedy &lt;data&gt;/tiki/&lt;SYM&gt; to ich własne pliki, a wbudowane NQ/ES/MGC są puste).
    /// </summary>
    public static string Resolve(string? cliOverride, string? fromSettings, string? dataDir = null, Func<string, bool>? exists = null)
    {
        if (!string.IsNullOrWhiteSpace(cliOverride)) return Path.GetFullPath(cliOverride);
        if (!string.IsNullOrWhiteSpace(fromSettings)) return Path.GetFullPath(fromSettings);
        // wersja publiczna ma pusty DefaultArchiveRoot: bez wbudowanego archiwum, zawsze folder danych
        if (DefaultArchiveRoot.Length > 0 && (dataDir is null || (exists ?? Directory.Exists)(DefaultArchiveRoot))) return Path.GetFullPath(DefaultArchiveRoot);
        return Path.GetFullPath(dataDir ?? ".");
    }
}
