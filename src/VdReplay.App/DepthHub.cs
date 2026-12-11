using System.Windows;
using VdReplay.Core.Depth;

namespace VdReplay.App;

/// <summary>
/// Wspólne dane księgi dla wykresów (heatmapa), DOM-u i MCP: jeden <see cref="DepthStore"/> na proces. Dzień wczytany w tle → <see cref="Changed"/> na wątku UI.
/// <see cref="Sync"/> = wczytywanie od razu (zrzuty, pomiary) zamiast w tle.
/// </summary>
internal static class DepthHub
{
    private static DepthStore _store = new([]);
    private static string? _dataDir, _archive;

    public static DepthStore Store => _store;
    /// <summary>Folder wskazany przez usera (zębatka heatmapy); null = tylko domyślne korzenie.</summary>
    public static string? UserRoot { get; private set; }
    public static bool Sync { get; set; }
    /// <summary>Dzień wczytany albo zmiana folderu — przerysuj (wątek UI).</summary>
    public static event Action? Changed;
    /// <summary>Folder danych zmieniony w ustawieniach — zapisz ustawienia apki.</summary>
    public static event Action<string?>? RootChanged;

    public static void Init(string? userRoot, string? dataDir, string? archiveRoot)
    {
        _dataDir = dataDir; _archive = archiveRoot; UserRoot = string.IsNullOrWhiteSpace(userRoot) ? null : userRoot.Trim();
        Use(DepthStore.Default(UserRoot, dataDir, archiveRoot));
    }

    public static void Use(DepthStore store)
    {
        _store = store;
        store.Loaded += (_, _) => { if (Application.Current?.Dispatcher is { } d) d.BeginInvoke(() => Changed?.Invoke()); };
        Changed?.Invoke();
    }

    public static void SetUserRoot(string? root)
    {
        root = string.IsNullOrWhiteSpace(root) ? null : root.Trim();
        if (string.Equals(root, UserRoot, StringComparison.OrdinalIgnoreCase)) return;
        Init(root, _dataDir, _archive);
        RootChanged?.Invoke(root);
    }

    /// <summary>Dzień z pamięci; brak = start wczytania w tle (albo od razu przy <see cref="Sync"/>).</summary>
    public static DepthDay? Day(string symbol, DateOnly day) => Sync ? _store.Load(symbol, day) : _store.GetOrRequest(symbol, day);
}
