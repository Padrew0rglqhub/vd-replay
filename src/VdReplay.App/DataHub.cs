using System.IO;
using System.Windows;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.App;

/// <summary>
/// Dane rynku apki (e7f): folder &lt;data&gt;, korzeń archiwum, instrumenty usera z <c>&lt;data&gt;/instruments</c>.
/// Po dodaniu danych (Get data, import, Dukascopy, MCP) wykresy bez danych tego instrumentu wczytują się same.
/// </summary>
internal static class DataHub
{
    public static string DataDir { get; private set; } = "";
    public static string ArchiveRoot { get; private set; } = "";
    /// <summary>Wykresy głównego okna (odświeżenie po dodaniu danych); null w zrzutach bez okna.</summary>
    public static ChartWorkspace? Workspace { get; set; }
    /// <summary>Błędy plików instrumentów z ostatniego wczytania (pokazywane w Get data).</summary>
    public static IReadOnlyList<string> LoadErrors { get; private set; } = [];
    /// <summary>Dane albo lista instrumentów się zmieniły (wątek UI).</summary>
    public static event Action? Changed;

    public static void Init(string dataDir, string archiveRoot)
    {
        DataDir = dataDir; ArchiveRoot = archiveRoot;
        Reload();
    }

    /// <summary>Wczytuje od nowa pliki instrumentów usera.</summary>
    public static void Reload()
    {
        // wbudowane (MNQ/ES/MGC) tylko z danymi w archiwum — czysty user nie widzi pustych instrumentów
        Instrument.SetBuiltinWithData(Instrument.Builtin.Where(b => CacheBuilder.ListDays(b.TickDir(ArchiveRoot)).Count > 0));
        LoadErrors = InstrumentCatalog.LoadAndRegister(DataDir);
        foreach (var e in LoadErrors) CrashLog.Info("instrument file: " + e);
    }

    /// <summary>Nowe dane instrumentu: przeładowanie listy, wykresy tego symbolu bez danych wczytują się od nowa.</summary>
    public static void DataAdded(string uiName)
    {
        void Run()
        {
            Reload();
            if (Workspace is { } ws) foreach (var c in ws.Charts) c.ReloadIfEmpty(uiName);
            Changed?.Invoke();
        }
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(Run); else Run();
    }

    /// <summary>Dni z plikami ticków instrumentu (pierwszy, ostatni, liczba).</summary>
    public static (int Days, string? First, string? Last) DaysOf(Instrument inst)
    {
        var l = CacheBuilder.ListDays(inst.TickDir(ArchiveRoot));
        return l.Count == 0 ? (0, null, null) : (l.Count, l[0].Day, l[^1].Day);
    }

    /// <summary>Instrument bez żadnego pliku ticków w folderze (pusty start u nowego usera).</summary>
    public static bool HasAnyData => Instrument.All.Any(i => DaysOf(i).Days > 0);

    public static string TicksDirFor(string name) => Path.Combine(DataDir, "tiki", name);
}
