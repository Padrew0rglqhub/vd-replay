using VdReplay.Core.Custom;

namespace VdReplay.Core.OrderFlow;

/// <summary>Gdzie rysuje się wskaźnik: na głównym wykresie (np. słupki Volume) albo we własnym podoknie pod wykresem.</summary>
public enum IndicatorPlacement { Main, Pane }

/// <summary>
/// Opis wskaźnika z rejestru: identyfikator (klucz w zapisie sesji), nazwa w legendzie i w okienku dodawania, krótki opis,
/// miejsce rysowania i to, czy jest wbudowany (wbudowane nie mają kodu do podglądu). Dodanie na wykres i parametry w legendzie
/// czytane są przez akcesory, więc legenda i okienko dodawania nie znają poszczególnych wskaźników.
/// </summary>
public sealed record IndicatorDef(
    string Id, string Name, string Description, IndicatorPlacement Placement, bool BuiltIn,
    Func<IndicatorSettings, bool> GetAdded, Action<IndicatorSettings, bool> SetAdded,
    Func<IndicatorSettings, string> Params, bool Ai = false);

/// <summary>Własny wskaźnik (e6h) dodany do wykresu: nazwa pliku z &lt;data&gt;/indicators, wartości [InputParameter], kolory linii (#RRGGBB albo null = z kodu), wysokość podokna.</summary>
public sealed class CustomIndicatorState
{
    public string Name { get; set; } = "";
    public Dictionary<string, string> Inputs { get; set; } = [];
    public List<string?> Colors { get; set; } = [];
    public double Height { get; set; } = 110;
    public CustomIndicatorState Clone() => new() { Name = Name, Inputs = new(Inputs ?? []), Colors = [.. Colors ?? []], Height = Height };
}

/// <summary>Rejestr dostępnych wskaźników: cztery wbudowane + własne z <see cref="CustomCatalog"/> (id „custom:&lt;nazwa&gt;”). Kolejność = kolejność w okienku dodawania i w legendzie.</summary>
public static class IndicatorRegistry
{
    public const string Volume = "volume", Delta = "delta", Cvd = "cvd", Heatmap = "heatmap", ProfileLevels = "profilelevels", FlowMap = "flowmap";

    public static IReadOnlyList<IndicatorDef> All { get; } =
    [
        new(Volume, "Volume", "Volume bars at the bottom of the chart", IndicatorPlacement.Main, true,
            s => s.Volume, (s, v) => s.Volume = v, _ => ""),
        new(Delta, "Delta", "Ask minus bid volume per bar, with min/max shadows (own pane)", IndicatorPlacement.Pane, true,
            s => s.Delta, (s, v) => s.Delta = v, _ => ""),
        new(Cvd, "Cumulative delta", "Running delta as candles, resets each trading day, at RTH open or never (own pane)", IndicatorPlacement.Pane, true,
            s => s.Cvd, (s, v) => s.Cvd = v, s => (s.Reset switch { CvdReset.RthOpen => "RTH", CvdReset.None => "None", _ => "Day" }) + (s.CvdMa ? $" MA{s.CvdMaPeriod}" : "")),
        new(Heatmap, "Heatmap (order book)", "Resting limit orders (level 2) as a heat map under the candles, up to the replay time; needs recorded book data", IndicatorPlacement.Main, true,
            s => s.Heatmap, (s, v) => s.Heatmap = v, s => s.Heat.Params()),
        new(ProfileLevels, "Profile levels", "Previous/current day, week and session profiles: POC, value area, strongest HVN/LVN, naked POCs, composite", IndicatorPlacement.Main, true,
            s => s.ProfileLevels.Enabled, (s, v) => s.ProfileLevels.Enabled = v, _ => ""),
        new(FlowMap, "Flow map", "Delta/volume profile strip (Globex or NY), delta outlier groups, levels (prior day/week, overnight, IB, opens, VWAPs) and star-scored zones", IndicatorPlacement.Main, true,
            s => s.FlowMap.Enabled, (s, v) => s.FlowMap.Enabled = v, _ => ""),
    ];

    /// <summary>Wbudowany wskaźnik albo własny („custom:&lt;nazwa&gt;”; opis z katalogu, gdy jest — bez katalogu nazwa pliku i miejsce w podoknie).</summary>
    public static IndicatorDef? Find(string id)
    {
        if (All.FirstOrDefault(d => d.Id == id) is { } b) return b;
        return CustomCatalog.NameOf(id) is { } n && CustomCatalog.ValidName(n) ? CustomDef(n) : null;
    }

    /// <summary>Definicja własnego wskaźnika: dodany = wpis w <see cref="IndicatorSettings.Custom"/>; parametry w legendzie = wartości [InputParameter].</summary>
    public static IndicatorDef CustomDef(string name)
    {
        var e = CustomCatalog.Current?.Find(name);
        var info = e?.Result.Info;
        var desc = e is null ? "File not found in the indicators folder" : !e.Ok ? "Does not compile — open the code" : string.IsNullOrWhiteSpace(info!.Description) ? "Custom indicator (C#)" : info.Description;
        // bez opisu (błąd kompilacji, brak pliku) wiersz idzie na główny wykres — tam widać komunikat
        var place = info is { SeparateWindow: true } ? IndicatorPlacement.Pane : IndicatorPlacement.Main;
        return new IndicatorDef(CustomCatalog.Id(name), e?.DisplayName ?? name, desc, place, false,
            s => s.Custom.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)),
            (s, v) => { s.Custom.RemoveAll(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); if (v) s.Custom.Add(new CustomIndicatorState { Name = name }); },
            s => CustomParams(info, s.Custom.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))), e?.Ai ?? false);
    }

    private static string CustomParams(IndicatorInfo? info, CustomIndicatorState? st)
    {
        if (info is null || info.Inputs.Count == 0) return "";
        return string.Join(" ", info.Inputs.Where(i => i.Type != "string").Select(i => st is not null && st.Inputs.TryGetValue(i.Member, out var v) && v.Length > 0 ? v : i.Default));
    }

    /// <summary>Własne wskaźniki z katalogu pasujące do zapytania (jak <see cref="Search"/>).</summary>
    public static IReadOnlyList<IndicatorDef> SearchCustom(string? query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var all = (CustomCatalog.Current?.Entries ?? []).Select(e => CustomDef(e.Name));
        return all.Where(d => words.All(w => d.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || d.Id.Contains(w, StringComparison.OrdinalIgnoreCase) || d.Description.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>Okienko dodawania: wskaźniki, których nazwa albo opis zawiera wszystkie słowa zapytania (bez rozróżniania wielkości liter).</summary>
    public static IReadOnlyList<IndicatorDef> Search(string? query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return All;
        return All.Where(d => words.All(w => d.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || d.Description.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>Wskaźniki dodane do wykresu, w kolejności rejestru.</summary>
    public static IEnumerable<IndicatorDef> Added(IndicatorSettings s) => All.Where(d => d.GetAdded(s)).Concat(s.Custom.Select(c => CustomDef(c.Name)));

    /// <summary>Nazwa w legendzie z parametrami, np. „Cumulative delta RTH MA20”.</summary>
    public static string Title(IndicatorDef d, IndicatorSettings s) { var p = d.Params(s); return p.Length == 0 ? d.Name : d.Name + " " + p; }
}
