using System.IO;
using System.Windows;
using VdReplay.Core.Custom;

namespace VdReplay.App;

/// <summary>Katalog własnych wskaźników aplikacji (&lt;data&gt;/indicators) i zdarzenie zmiany na wątku UI (wykresy przeliczają się, legenda odświeża).</summary>
internal static class CustomHub
{
    public static CustomCatalog? Catalog => CustomCatalog.Current;
    /// <summary>Zmiana wskaźnika (zapis, edycja na dysku, nowy, usunięty) — zawsze na wątku UI.</summary>
    public static event Action? Changed;

    public static CustomCatalog Init(string dataDir) => Use(new CustomCatalog(Path.Combine(dataDir, "indicators")));

    public static CustomCatalog Use(CustomCatalog cat)
    {
        CustomCatalog.Current?.Dispose();
        CustomCatalog.Current = cat;
        cat.Changed += _ => Application.Current?.Dispatcher.BeginInvoke(Raise);
        return cat;
    }

    /// <summary>Powiadom wykresy od razu (po zapisie w edytorze, bez czekania na watcher).</summary>
    public static void Raise() => Changed?.Invoke();
}
