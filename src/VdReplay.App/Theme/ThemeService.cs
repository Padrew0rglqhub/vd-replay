using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Theming;

namespace VdReplay.App.Theme;

/// <summary>
/// Motyw kolorów aplikacji (zębatka → Appearance). Motyw jest nakładany na słownik Palette.xaml RAZ, przy starcie, zanim powstanie pierwszy widok:
/// wszystkie <c>StaticResource</c> i pędzle zbierane przez kod przy budowie widoków (wykres trzyma zamrożone pędzle w polach) dostają już jego kolory,
/// więc rysowanie klatki nie kosztuje nic więcej. Zmiana motywu w edytorze = podgląd na żywo w edytorze + „Apply” z restartem apki.
/// VD Dark (domyślny) nie dotyka słownika w ogóle — wygląd 1:1 jak przed motywami.
/// </summary>
internal static class ThemeService
{
    public static ThemeCatalog? Catalog { get; private set; }
    /// <summary>Nazwa motywu nałożonego przy starcie (tego, który widać).</summary>
    public static string ActiveName { get; private set; } = ThemeCatalog.DefaultName;
    /// <summary>Zapisuje wybrany motyw w settings.json i restartuje apkę (ustawia okno główne); null = brak okna (zrzuty).</summary>
    public static Action<string>? ApplyAndRestart { get; set; }

    public static void Init(string dataDir, string? name)
    {
        Catalog = new ThemeCatalog(dataDir);
        var t = Catalog.Get(name);
        ActiveName = t.Name;
        Apply(ThemeCatalog.ColorsOf(t));
    }

    public static Color ToColor(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    public static uint ToArgb(Color c) => ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    private static ResourceDictionary Palette() =>
        Application.Current.Resources.MergedDictionaries.First(d => d.Source?.OriginalString.EndsWith("Palette.xaml", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>Podmienia w palecie tylko kolory różne od obecnych (i pędzle z nich zrobione — nowe, zamrożone, z zachowanym kryciem).</summary>
    internal static int Apply(IReadOnlyDictionary<string, uint> colors)
    {
        var pal = Palette();
        var changed = new HashSet<string>();
        foreach (var (k, v) in colors)
        {
            if (!pal.Contains(k) || pal[k] is not Color cur) continue;
            var c = ToColor(v);
            if (cur == c) continue;
            pal[k] = c;
            changed.Add(k);
        }
        if (changed.Count == 0) return 0;
        var colorKeys = colors.Keys.ToList();
        foreach (var key in pal.Keys.OfType<string>().ToList())
        {
            if (ThemeKeys.ColorKeyOfBrush(key, colorKeys) is not { } ck || !changed.Contains(ck) || pal[key] is not SolidColorBrush old) continue;
            var b = new SolidColorBrush(ToColor(colors[ck])) { Opacity = old.Opacity };
            b.Freeze();
            pal[key] = b;
        }
        return changed.Count;
    }

    /// <summary>Uruchamia apkę ponownie z tymi samymi argumentami (po zamknięciu okna głównego, które zapisało stan).</summary>
    internal static void StartNewInstance()
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var a in Environment.GetCommandLineArgs().Skip(1)) psi.ArgumentList.Add(a);
        Process.Start(psi);
    }
}
