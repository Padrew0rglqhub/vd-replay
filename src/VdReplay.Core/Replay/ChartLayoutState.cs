using System.Text.Json.Serialization;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Replay;

/// <summary>Jeden wykres układu: symbol, interwał, ETH/RTH i miejsce (slot głównego okna albo odpięte okno z geometrią).</summary>
public sealed class ChartSpec
{
    /// <summary>Stałe Id panelu wykresu w układzie (okna obszaru roboczego wskazują panele po Id); 0 = nadawane przy normalizacji.</summary>
    public int Id { get; set; }
    public string Symbol { get; set; } = "MNQ";
    public string Interval { get; set; } = "5m";
    public string Mode { get; set; } = "ETH";
    /// <summary>true = wykres w osobnym oknie (geometria niżej); false = w głównym oknie, w slocie <see cref="Slot"/>.</summary>
    public bool Detached { get; set; }
    public int Slot { get; set; }
    /// <summary>Pozycja i rozmiar odpiętego okna (jednostki WPF, ekran wirtualny); null = domyślne.</summary>
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool Maximized { get; set; }
    /// <summary>Footprint (Cluster) tego wykresu; null = domyślne (wyłączony).</summary>
    public FootprintSettings? Footprint { get; set; }
    /// <summary>Podokna Delta / Cumulative delta pod wykresem; null = brak.</summary>
    public IndicatorSettings? Indicators { get; set; }
    /// <summary>Dolny pasek Volume Analysis (CLUSTER, profile, VWAP…) pokazany pod wykresem; to tylko sterowanie — footprint działa także przy zwiniętym pasku.</summary>
    public bool VaToolbar { get; set; } = true;   // domyślnie widoczny (nowe wykresy i nowi userzy); zapisane wykresy zachowują swój stan
    /// <summary>Pozostałe narzędzia Volume Analysis (profile, VWAP, statystyki…); null = wszystkie wyłączone.</summary>
    public VaSettings? Va { get; set; }
    /// <summary>„Hide all drawings” na lewym pasku tego wykresu (rysunki zostają w sesji, wykres ich nie pokazuje).</summary>
    public bool DrawingsHidden { get; set; }
    /// <summary>Rodzaj panelu: <see cref="KindTpo"/> = TPO Chart (świece interwału Build from, profil TPO zamiast wykresu); null = zwykły wykres.</summary>
    public string? Kind { get; set; }
    /// <summary>Ustawienia panelu TPO (tylko dla <see cref="KindTpo"/>).</summary>
    public VdReplay.Core.Tpo.TpoSettings? Tpo { get; set; }
    /// <summary>Układ profili TPO (Merge / Divide / stany / POC ray); null = domyślny.</summary>
    public VdReplay.Core.Tpo.TpoLayout? TpoLayout { get; set; }

    public const string KindTpo = "TPO";
    [JsonIgnore]
    public bool IsTpo => string.Equals(Kind, KindTpo, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public SessionMode SessionMode => string.Equals(Mode, "RTH", StringComparison.OrdinalIgnoreCase) ? SessionMode.Rth : SessionMode.Eth;

    /// <summary>
    /// Stare zapisy trzymały Profile levels i Flow map w <see cref="Va"/>; teraz to wskaźniki (<see cref="Indicators"/>). Przenosi ustawienia
    /// (z włączeniem) do wskaźników i zeruje stare pola, żeby przy zapisie nie wróciły. Bezpieczne do wielokrotnego wywołania.
    /// </summary>
    public void MigrateLegacy()
    {
        if (Va is null || (Va.LegacyLevels is null && Va.LegacyFlow is null)) return;
        Indicators ??= new IndicatorSettings();
        if (Va.LegacyLevels is { } l) { Indicators.ProfileLevels = l; Va.LegacyLevels = null; }
        if (Va.LegacyFlow is { } f) { Indicators.FlowMap = f; Va.LegacyFlow = null; }
    }

    public ChartSpec Clone() { var c = (ChartSpec)MemberwiseClone(); c.Footprint = Footprint?.Clone(); c.Va = Va?.Clone(); c.Indicators = Indicators?.Clone(); c.Tpo = Tpo?.Clone(); c.TpoLayout = TpoLayout?.Clone(); return c; }

    public static ChartSpec Of(string symbol, string interval, string mode, int slot = 0) =>
        new() { Symbol = symbol, Interval = interval, Mode = mode, Slot = slot };
}

/// <summary>Układy obszaru wykresów w głównym oknie: "1", "2h" (obok siebie), "2v" (jeden nad drugim), "3" (duży + 2), "4" (2×2).</summary>
public static class ChartLayouts
{
    public static readonly string[] All = ["1", "2h", "2v", "3", "4"];
    public const int MaxCharts = 12;

    public static bool IsValid(string? layout) => layout is not null && Array.IndexOf(All, layout) >= 0;
    public static string Normalize(string? layout) => IsValid(layout) ? layout! : "1";

    public static int Slots(string layout) => layout switch { "2h" or "2v" => 2, "3" => 3, "4" => 4, _ => 1 };

    /// <summary>Najbliższy większy układ (o jedno miejsce więcej); null, gdy już największy.</summary>
    public static string? Larger(string layout) => layout switch { "1" => "2h", "2h" or "2v" => "3", "3" => "4", _ => null };
}

/// <summary>
/// Układ wykresów (zapisywany w sesji replaya i w ustawieniach): wybrany układ, lista wykresów, aktywny wykres i położenie rozdzielaczy
/// (<see cref="SplitA"/> = podział głównej osi, <see cref="SplitB"/> = podział drugiej osi; ułamki 0..1).
/// </summary>
public sealed class ChartLayoutState
{
    public string Layout { get; set; } = "1";
    public List<ChartSpec> Charts { get; set; } = [];
    public int Active { get; set; }
    public double SplitA { get; set; } = 0.5;
    public double SplitB { get; set; } = 0.5;
    /// <summary>Okna obszaru roboczego (prostokąty, Bind, Group, odpięte okna); null = stary zapis — przeliczany ze slotów przy normalizacji.</summary>
    public List<PanelNode>? Windows { get; set; }
    /// <summary>Panele inne niż wykresy (Watchlist, Time &amp; Sales); null = brak.</summary>
    public List<PanelSpec>? Panels { get; set; }
    /// <summary>Rysunki (linie, prostokąty, Fibonacci…) per symbol — wspólne dla wszystkich wykresów tego symbolu w sesji; null = brak.</summary>
    public VdReplay.Core.Drawing.DrawingSet? Drawings { get; set; }

    public static ChartLayoutState Single(string symbol, string interval, string mode) =>
        new() { Charts = [ChartSpec.Of(symbol, interval, mode)] };

    /// <summary>Domyślny workspace nowego usera (user 11.12): wykres z lewej (~76% szerokości), Trade panel z prawej.</summary>
    public static ChartLayoutState Default(string symbol, string interval, string mode)
    {
        var chart = ChartSpec.Of(symbol, interval, mode); chart.Id = 1;
        return new()
        {
            Charts = [chart],
            Panels = [new PanelSpec { Id = 2, Kind = PanelSpec.KindTradePanel }],
            Windows =
            [
                new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.76, 1), Z = 1 },
                new PanelNode { Id = 2, Rect = new PRect(0.76, 0, 0.24, 1), Z = 2 },
            ],
        };
    }

    public ChartLayoutState Clone() => new()
    {
        Layout = Layout, Active = Active, SplitA = SplitA, SplitB = SplitB,
        Charts = Charts.Select(c => c.Clone()).ToList(),
        Drawings = Drawings?.Clone(),
        Windows = Windows?.Select(w => w.Clone()).ToList(),
        Panels = Panels?.Select(p => p.Clone()).ToList(),
    };

    /// <summary>
    /// Naprawia stan z pliku: nieznany układ → "1", brak wykresów → jeden domyślny, nieznane symbole/interwały → NQ/5m, sloty poza układem lub
    /// zdublowane dostają wolne miejsce (a gdy brakuje — układ rośnie), co najmniej jeden wykres w głównym oknie.
    /// </summary>
    public void Normalize(string defaultSymbol = "MNQ", string defaultInterval = "5m", string defaultMode = "ETH")
    {
        Layout = ChartLayouts.Normalize(Layout);
        Charts ??= [];
        if (Charts.Count > ChartLayouts.MaxCharts) Charts.RemoveRange(ChartLayouts.MaxCharts, Charts.Count - ChartLayouts.MaxCharts);
        if (Charts.Count == 0) Charts.Add(ChartSpec.Of(defaultSymbol, defaultInterval, defaultMode));
        foreach (var c in Charts)
        {
            c.Symbol = Instrument.ByUiName(c.Symbol).UiName;
            if (!ChartInterval.TryParse(c.Interval, out var iv, out _)) iv = ChartInterval.M5;
            c.Interval = iv.Label;
            c.Mode = c.SessionMode == SessionMode.Rth ? "RTH" : "ETH";
            c.MigrateLegacy();
            c.Footprint?.Normalize(); c.Va?.Normalize(); c.Indicators?.Normalize();
            if (c.IsTpo)
            {
                c.Kind = ChartSpec.KindTpo;
                c.Tpo ??= new VdReplay.Core.Tpo.TpoSettings();
                c.Tpo.Normalize();
                c.Interval = c.Tpo.BuildInterval.Label;   // panel TPO zawsze na świecach Build from
                c.TpoLayout?.Normalize();
            }
            else { c.Kind = null; c.Tpo = null; c.TpoLayout = null; }
        }
        if (Charts.All(c => c.Detached)) Charts[0].Detached = false;

        var attached = Charts.Where(c => !c.Detached).ToList();
        while (attached.Count > ChartLayouts.Slots(Layout) && ChartLayouts.Larger(Layout) is { } bigger) Layout = bigger;
        var n = ChartLayouts.Slots(Layout);
        var used = new bool[n];
        var loose = new List<ChartSpec>();
        foreach (var c in attached.OrderBy(c => c.Slot))
        {
            if (c.Slot >= 0 && c.Slot < n && !used[c.Slot]) used[c.Slot] = true; else loose.Add(c);
        }
        foreach (var c in loose)
        {
            var free = Array.IndexOf(used, false);
            if (free < 0) { c.Detached = true; c.Slot = -1; continue; }   // nie powinno się zdarzyć po powiększeniu układu
            c.Slot = free; used[free] = true;
        }
        foreach (var c in Charts.Where(c => c.Detached)) c.Slot = -1;
        if (Active < 0 || Active >= Charts.Count) Active = Charts.FindIndex(c => !c.Detached);
        SplitA = Clamp(SplitA); SplitB = Clamp(SplitB);
        Drawings?.Normalize();
        if (Drawings is { Any: false }) Drawings = null;
        PanelLayout.Normalize(this);   // okna paneli (stary zapis: sloty → prostokąty)
    }

    private static double Clamp(double v) => double.IsNaN(v) ? 0.5 : Math.Clamp(v, 0.15, 0.85);
}
