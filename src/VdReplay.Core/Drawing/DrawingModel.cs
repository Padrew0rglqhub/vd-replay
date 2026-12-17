using System.Text.Json.Serialization;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Drawing;

/// <summary>Grupy menu „Drawing tools”.</summary>
public enum DrawCategory { Trend, Geometry, Fibonacci, Gann, Patterns, VolumeAnalysis, Other }

/// <summary>W której osi da się przeciągać obiekt: wszystkie / tylko czas (Vertical line) / tylko cena (Horizontal line).</summary>
public enum DrawSelectMode { All, X, Y }

/// <summary>Podpisy poziomów Fibonacciego.</summary>
public enum FibLabelMode { None, Percent, Price, PriceAndPercent }

/// <summary>Podpisy fal Elliotta (Elliott Wave Triangles): 1–5, (1)–(5), A–E, (A)–(E), i–v, (i)–(v).</summary>
public enum WaveLabels { Numbers, NumbersBrackets, Letters, LettersBrackets, Roman, RomanBrackets }

/// <summary>Price targets: wpisana wartość ryzyka to kwota w $ (liczba kontraktów wynika z odległości stopa) albo liczba kontraktów (kwota wynika).</summary>
public enum RiskUnit { Money, Contracts }

/// <summary>
/// Opis narzędzia rysowania (rejestr): identyfikator, nazwa w UI, grupa menu, klucz ikony, liczba klików, domyślny kolor (klucz palety),
/// tryb przeciągania, czy Shift zaokrągla kąt do 45°, czy ma wypełnienie, czy jest zrobione (reszta = „Coming soon”), czy obiekt jest tymczasowy (Ruler — nie trafia do zapisu).
/// Fala 2: <see cref="MinClicks"/> — narzędzia o zmiennej liczbie punktów (Polygon, Elliott, Brush: PPM kończy przy ≥ min; <see cref="Clicks"/> = maksimum),
/// <see cref="ByMove"/> — rysowanie ręczne przy wciśniętym LPM (Brush, Marker), <see cref="Fixed"/> — punkt przyklejony do ekranu, nie do danych (Fixed text).
/// </summary>
public sealed record DrawingToolDef(
    string Id, string Name, DrawCategory Category, string Icon, int Clicks, bool Implemented,
    string ColorKey = "VaPick06Brush", DrawSelectMode Select = DrawSelectMode.All, bool Rotation45 = false, bool Fill = false, bool Temporary = false,
    int MinClicks = 0, bool ByMove = false, bool Fixed = false)
{
    /// <summary>Najmniejsza liczba punktów gotowego obiektu (PPM kończy rysowanie, gdy tyle postawiono).</summary>
    public int Min => MinClicks > 0 ? MinClicks : Clicks;
    /// <summary>Liczba punktów zmienna (Polygon, Elliott, Brush, Marker).</summary>
    public bool Variable => Min < Clicks;
}

/// <summary>
/// Rejestr wszystkich narzędzi z menu „Drawing tools” wzorzec (3b.1.2). Fala 1 ma <see cref="DrawingToolDef.Implemented"/> = true; pozostałe są w menu wyszarzone.
/// Fala 2 dopisuje tu wiersz i rysowanie — model, zapis, zaznaczanie, przeciąganie i pasek są wspólne.
/// </summary>
public static class DrawingTools
{
    // fala 1
    public const string HLine = "hline", VLine = "vline", Line = "line", Rect = "rect", Circle = "circle", FibRetracement = "fibretr",
        Ruler = "ruler", PriceTargets = "pricetargets", UpArrow = "uparrow", DownArrow = "downarrow", Text = "text";
    // fala 2, część A
    public const string CrossLine = "crossline", AngledLine = "angledline", PriceChannel = "pricechannel", Regression = "regressionchannel", Pitchfork = "pitchfork",
        LineArrow = "linearrow", Elliott = "elliott", Triangle = "triangle", Ellipse = "ellipse", Polygon = "polygon", Arc = "arc",
        Flag = "flag", PriceMarker = "pricemarker", FixedText = "fixedtext", Note = "note", Comment = "comment", Brush = "brush", Marker = "marker",
        ThreeDrives = "threedrives", TrianglePattern = "trianglepattern";
    // fala 2, część B
    public const string FibExpansion = "fibexpansion", FibExtension = "fibextension", FibArc = "fibarc", FibEllipse = "fibellipse", FibSpiral = "fibspiral",
        FibFans = "fibfans", FibPhi = "fibphi", FibTimeExpansion = "fibtimeexpansion", FibTimeExtension = "fibtimeextension", FibTimeZone = "fibtimezone",
        GannLine = "gannline", GannFan = "gannfan", GannGrid = "ganngrid", GannBox = "gannbox",
        HeadShoulders = "headshoulders", Abc = "abc", Gartley = "gartley";
    // e5f: Minotauro
    public const string MinotauroUp = "minotauroup", MinotauroDown = "minotaurodown";
    /// <summary>Custom profile z paska Volume Analysis — w menu uzbraja istniejące narzędzie VA (osobny model w VaSettings).</summary>
    public const string CustomProfile = "customprofile";

    public static IReadOnlyList<DrawingToolDef> All { get; } =
    [
        // Trend
        new(HLine, "Horizontal line", DrawCategory.Trend, "DrIconHLine", 1, true, Select: DrawSelectMode.Y),
        new(VLine, "Vertical line", DrawCategory.Trend, "DrIconVLine", 1, true, Select: DrawSelectMode.X),
        new(CrossLine, "Cross line", DrawCategory.Trend, "DrIconCross", 1, true),
        new(Line, "Line", DrawCategory.Trend, "DrIconLine", 2, true, Rotation45: true),
        new(AngledLine, "Angled line", DrawCategory.Trend, "DrIconLine", 2, true),
        new(PriceChannel, "Price channel", DrawCategory.Trend, "DrIconChannel", 3, true, Fill: true),
        new(Regression, "Regression channel", DrawCategory.Trend, "DrIconChannel", 2, true, ColorKey: "VaBrush", Fill: true),
        new(Pitchfork, "Andrews' pitchfork", DrawCategory.Trend, "DrIconChannel", 3, true),
        new(LineArrow, "Line arrow", DrawCategory.Trend, "DrIconLine", 2, true, Rotation45: true),
        new(Elliott, "Elliott Wave Triangles", DrawCategory.Trend, "DrIconPattern", 6, true, ColorKey: "VaBrush", MinClicks: 2),
        // Geometry
        new(Triangle, "Triangle", DrawCategory.Geometry, "DrIconTriangle", 3, true, Fill: true),
        new(Rect, "Rectangle", DrawCategory.Geometry, "DrIconRect", 2, true, Fill: true),
        new(Circle, "Circle", DrawCategory.Geometry, "DrIconCircle", 2, true, Fill: true),
        new(Ellipse, "Ellipse", DrawCategory.Geometry, "DrIconCircle", 3, true, Fill: true),
        new(Polygon, "Polygon", DrawCategory.Geometry, "DrIconTriangle", MaxPolygon, true, Fill: true, MinClicks: 3),
        new(Arc, "Arc", DrawCategory.Geometry, "DrIconCircle", 3, true, Fill: true),
        // Fibonacci
        new(FibRetracement, "Fibonacci retracement", DrawCategory.Fibonacci, "DrIconFib", 2, true),
        new(MinotauroUp, "Minotauro Move Up", DrawCategory.Fibonacci, "DrIconFib", 4, true, Fill: true),
        new(MinotauroDown, "Minotauro Move Down", DrawCategory.Fibonacci, "DrIconFib", 4, true, Fill: true),
        new(FibExpansion, "Fibonacci price expansion", DrawCategory.Fibonacci, "DrIconFib", 2, true),
        new(FibExtension, "Fibonacci price extension", DrawCategory.Fibonacci, "DrIconFib", 3, true),
        new(FibArc, "Fibonacci arc", DrawCategory.Fibonacci, "DrIconFib", 2, true),
        new(FibEllipse, "Fibonacci ellipse", DrawCategory.Fibonacci, "DrIconFib", 2, true),
        new(FibSpiral, "Fibonacci spiral", DrawCategory.Fibonacci, "DrIconFib", 2, true),
        new(FibFans, "Fibonacci fans", DrawCategory.Fibonacci, "DrIconFib", 2, true),
        new(FibPhi, "Fibonacci phi-channel", DrawCategory.Fibonacci, "DrIconFib", 3, true),
        new(FibTimeExpansion, "Fibonacci time expansion", DrawCategory.Fibonacci, "DrIconFib", 2, true),
        new(FibTimeExtension, "Fibonacci time extension", DrawCategory.Fibonacci, "DrIconFib", 3, true),
        new(FibTimeZone, "Fibonacci time zone", DrawCategory.Fibonacci, "DrIconFib", 1, true),
        // Gann
        new(GannLine, "Gann line", DrawCategory.Gann, "DrIconGann", 1, true),
        new(GannFan, "Gann fan", DrawCategory.Gann, "DrIconGann", 2, true),
        new(GannGrid, "Gann grid", DrawCategory.Gann, "DrIconGann", 2, true),
        new(GannBox, "Gann box", DrawCategory.Gann, "DrIconGann", 2, true, Fill: true),
        // Patterns
        new(HeadShoulders, "Head&Shoulders", DrawCategory.Patterns, "DrIconPattern", 7, true, ColorKey: "VaPick02Brush", Fill: true),
        new(Abc, "ABC Pattern", DrawCategory.Patterns, "DrIconPattern", 4, true, ColorKey: "VaBrush"),
        new(Gartley, "Gartley Butterfly", DrawCategory.Patterns, "DrIconPattern", 5, true, ColorKey: "VaPick10Brush", Fill: true),
        // Volume Analysis (POC line / Week POC line usunięte z menu 08.12 — user: „POC line nie”)
        new(CustomProfile, "Custom profile", DrawCategory.VolumeAnalysis, "DrIconProfile", 2, true),
        // Other
        new(Ruler, "Ruler", DrawCategory.Other, "DrIconRuler", 2, true, ColorKey: "VaBrush", Temporary: true),
        new(ThreeDrives, "Three drives pattern", DrawCategory.Other, "DrIconPattern", 7, true, ColorKey: "VaPick10Brush"),
        new(TrianglePattern, "Triangle pattern", DrawCategory.Other, "DrIconTriangle", 4, true, ColorKey: "VaPick02Brush", Fill: true),
        new(Flag, "Flag marker", DrawCategory.Other, "DrIconFlag", 1, true, ColorKey: "ImbSellBrush"),
        new(PriceTargets, "Price targets", DrawCategory.Other, "DrIconTargets", 2, true, ColorKey: "TextSoftBrush"),
        new(UpArrow, "Up arrow", DrawCategory.Other, "DrIconUpArrow", 1, true, ColorKey: "AccentBrush"),
        new(DownArrow, "Down arrow", DrawCategory.Other, "DrIconDownArrow", 1, true, ColorKey: "ImbSellBrush"),
        new(PriceMarker, "Price marker", DrawCategory.Other, "DrIconFlag", 1, true, ColorKey: "VaPick02Brush"),
        new(Text, "Text", DrawCategory.Other, "DrIconText", 1, true, ColorKey: "TextBrush"),
        new(FixedText, "Fixed text", DrawCategory.Other, "DrIconText", 1, true, ColorKey: "TextBrush", Fixed: true),
        new(Note, "Note", DrawCategory.Other, "DrIconText", 1, true),
        new(Comment, "Comment", DrawCategory.Other, "DrIconText", 2, true, ColorKey: "VaPick02Brush"),
        new(Brush, "Brush", DrawCategory.Other, "DrIconBrush", MaxBrush, true, MinClicks: 2, ByMove: true),
        new(Marker, "Marker", DrawCategory.Other, "DrIconBrush", MaxBrush, true, ColorKey: "PocBrush", MinClicks: 2, ByMove: true),
    ];

    /// <summary>Maksymalna liczba punktów: Polygon (PPM kończy wcześniej) i Brush / Marker (3b.1.4 pkt 7: 2–200).</summary>
    public const int MaxPolygon = 64, MaxBrush = 200;

    private static readonly Dictionary<string, DrawingToolDef> ById = All.ToDictionary(t => t.Id);

    public static DrawingToolDef? Find(string? id) => id is not null && ById.TryGetValue(id, out var d) ? d : null;

    /// <summary>Największa grubość linii: 6 px, Brush / Marker 40 px (Marker domyślnie 20 — gruby pędzel).</summary>
    public static int MaxWidth(string? tool) => Find(tool) is { ByMove: true } ? 40 : 6;

    public static string CategoryName(DrawCategory c) => c == DrawCategory.VolumeAnalysis ? "Volume Analysis" : c.ToString();

    /// <summary>Podokna wskaźników, w których da się rysować (Id wskaźnika = pole <see cref="DrawingObject.Pane"/>). Volume leży na głównym wykresie — nie jest podoknem.</summary>
    public static readonly string[] Panes = [OrderFlow.IndicatorRegistry.Delta, OrderFlow.IndicatorRegistry.Cvd];

    /// <summary>
    /// Czy narzędzie działa w podoknie Delta / Cumulative delta. Nie: Price targets (ryzyko w $ z ticków ceny), Custom profile / VWAP (profil ceny)
    /// i Regression channel (regresja zamknięć świec ceny); reszta (także Fibonacci — poziomy zniesienia fali CVD) rysuje się w wartościach wskaźnika.
    /// </summary>
    public static bool AllowedInPane(string? tool) => tool is not (PriceTargets or CustomProfile or Regression);

    /// <summary>Dymek przy kursorze nad podoknem, gdy wybrane narzędzie nie działa w podoknach.</summary>
    public static string PaneBlockedHint(string toolName) => toolName + ": only on the price chart (not in Delta / Cumulative delta)";

    /// <summary>Ulubione na start = gwiazdki Kacpra z menu wzorzec (08.12): Horizontal line, Line, Rectangle, Circle, Fibonacci retracement, Ruler, Price targets, Up arrow, Down arrow.</summary>
    public static readonly string[] DefaultFavorites = [HLine, Line, Rect, Circle, FibRetracement, Ruler, PriceTargets, UpArrow, DownArrow];

    /// <summary>Domyślne poziomy Fibonacciego (procenty). Włączone 0–100 i 161,8; 138,2 / 261,8 / 423,6 są na liście wyłączone (do włączenia w zębatka).</summary>
    public static List<FibLevel> DefaultFibLevels() =>
    [
        new(0, true), new(23.6, true), new(38.2, true), new(50, true), new(61.8, true), new(78.6, true), new(100, true),
        new(138.2, false), new(161.8, true), new(261.8, false), new(423.6, false),
    ];

    /// <summary>
    /// Minotauro Move Up / Down: poziomy 0 / 61,8 / 78,6 / 129 / 229 / 329 / 429 %, przy każdym (poza 0 i 78,6)
    /// pudełko extension do drugiego poziomu: 61,8→67 („TP - Main RZ”), 129→161,8, 229→261,8, 329→361,8, 429→461,8 („TP - 161 Overall UP” …). Ramka = kolor palety MinotauroExtBrush.
    /// </summary>
    public static List<FibLevel> DefaultMinotauroLevels()
    {
        static FibLevel L(double v, double ext = 0, string? label = null) => new(v, true) { ExtBox = ext != 0, ExtLine = true, ExtLevel = ext, ExtLabel = label };
        return [L(0), L(61.8, 67, "TP - Main RZ"), L(78.6), L(129, 161.8, "TP - 161 Overall UP"), L(229, 261.8, "TP - 261 Overall UP"),
            L(329, 361.8, "TP - 361 Overall UP"), L(429, 461.8, "TP - 461 Overall UP")];
    }

    public static bool IsMinotauro(string? tool) => tool is MinotauroUp or MinotauroDown;

    /// <summary>Poziomy z listy (FibLevel.Value) w jednostkach narzędzia: procenty (Fibonacci), mnożnik szerokości (phi-channel), stosunek cena/czas (Gann fan), ułamek boku (Gann box).</summary>
    private static List<FibLevel> On(params double[] v) => [.. v.Select(x => new FibLevel(x, true))];

    /// <summary>Domyślna lista poziomów narzędzia (3b.1.9); null = narzędzie bez listy poziomów. Gann box: poziome i pionowe (<see cref="DefaultLevels2"/>).</summary>
    public static List<FibLevel>? DefaultLevels(string tool) => tool switch
    {
        FibRetracement or FibExpansion or FibExtension => DefaultFibLevels(),
        FibArc or FibFans => On(38.2, 50, 61.8),
        FibEllipse => On(61.8, 100, 161.8),
        FibPhi => On(0, 0.61, 1, 1.61, 2.61, 4.23, 6.85),
        FibTimeExpansion or FibTimeExtension => On(61.8, 100, 161.8, 261.8, 423.6, 685.4),
        GannFan => On(8, 4, 3, 2, 1, 0.5, 1 / 3.0, 0.25, 0.125),
        GannBox => On(0, 0.236, 0.382, 0.5, 0.618, 0.786, 1),
        _ => null,
    };

    /// <summary>Gann box: pionowe linie (ułamki szerokości); pozostałe narzędzia — null.</summary>
    public static List<FibLevel>? DefaultLevels2(string tool) => tool == GannBox ? On(0, 0.236, 0.382, 0.5, 0.618, 0.786, 1) : null;

    /// <summary>Styl nowego obiektu, gdy nie ma zapisanego „Set as default”.</summary>
    public static DrawingStyle FactoryStyle(string tool)
    {
        var s = new DrawingStyle();
        switch (tool)
        {
            case Rect: s.Fill = true; s.FillOpacity = 14; s.MiddleLine = true; break;   // linia środkowa domyślnie włączona (jak w starej platformie)
            case Circle: s.Fill = true; s.FillOpacity = 14; break;
            case FibRetracement: s.Levels = DefaultFibLevels(); s.LabelMode = FibLabelMode.PriceAndPercent; s.ShowTrendLine = true; break;
            case PriceTargets: s.Fill = true; s.FillOpacity = 18; s.Risk = 200; s.RiskUnit = RiskUnit.Money; s.TargetR = 2; break;
            case UpArrow or DownArrow: s.Size = 16; break;
            case Text: s.Text = "Text"; s.FontSize = 13; s.TextBack = true; break;
            case Ruler: s.Fill = true; s.FillOpacity = 16; break;
            case HLine: s.ShowLabel = true; break;
            case VLine: s.ShowLabel = true; break;
            // fala 2
            case CrossLine: s.ShowLabel = true; break;
            case AngledLine: s.ShowLabel = true; break;   // kąt w stopniach przy linii
            case PriceChannel: s.Fill = true; s.FillOpacity = 10; s.MiddleLine = true; break;
            case Regression: s.Fill = true; s.FillOpacity = 8; s.DevUp = 1; s.DevDown = 1; break;
            case Pitchfork: s.RightRay = true; break;
            case Elliott: s.ShowLabel = true; s.Labels = WaveLabels.Letters; break;
            case Triangle or Ellipse or Polygon or Arc: s.Fill = true; s.FillOpacity = 14; break;
            case Flag: s.Size = 18; break;
            case PriceMarker: s.FontSize = 12; break;
            case FixedText: s.Text = "Text"; s.FontSize = 13; s.TextBack = true; break;
            case Note: s.Text = "Note"; s.FontSize = 13; s.Size = 16; break;
            case Comment: s.Text = "Comment"; s.FontSize = 13; s.Width = 2; s.TextBack = true; break;
            case Brush: s.Width = 3; break;
            case Marker: s.Width = 20; s.FillOpacity = 40; break;   // gruby pędzel (3b.1.4 pkt 7: szerokość 20), półprzezroczysty jak zakreślacz
            case ThreeDrives: s.ShowLabel = true; break;
            case TrianglePattern: s.ShowLabel = true; s.Fill = true; s.FillOpacity = 12; break;
            // fala 2, część B
            case FibExpansion or FibExtension: s.Levels = DefaultLevels(tool); s.LabelMode = FibLabelMode.PriceAndPercent; s.ShowTrendLine = true; s.FillOpacity = 8; break;
            case FibArc or FibEllipse or FibFans or FibPhi or FibTimeExpansion or FibTimeExtension:
                s.Levels = DefaultLevels(tool); s.LabelMode = FibLabelMode.Percent; s.ShowTrendLine = true; s.FillOpacity = 8; break;
            case FibSpiral: s.ShowTrendLine = true; break;
            case MinotauroUp or MinotauroDown: s.Levels = DefaultMinotauroLevels(); s.LabelMode = FibLabelMode.Percent; s.ShowTrendLine = true; s.FillOpacity = 14; break;
            case FibTimeZone: s.LabelMode = FibLabelMode.Percent; break;
            case GannLine: s.ShowLabel = true; break;
            case GannFan: s.Levels = DefaultLevels(tool); s.LabelMode = FibLabelMode.Percent; s.FillOpacity = 8; break;
            case GannBox: s.Levels = DefaultLevels(tool); s.Levels2 = DefaultLevels2(tool); s.ShowLabel = true; s.Fill = true; s.FillOpacity = 6; break;
            case HeadShoulders or Gartley: s.ShowLabel = true; s.Fill = true; s.FillOpacity = 12; break;
            case Abc: s.ShowLabel = true; break;
        }
        return s;
    }
}

/// <summary>Punkt kotwiczący rysunku: czas (s UTC) i cena (w podoknie: wartość wskaźnika) — niezależny od interwału, ten sam rysunek widać na każdym interwale.</summary>
public struct DrawPoint(long t, double p) : IEquatable<DrawPoint>
{
    public long T { get; set; } = t;
    public double P { get; set; } = p;
    public readonly bool Equals(DrawPoint o) => T == o.T && P.Equals(o.P);
    public override readonly bool Equals(object? obj) => obj is DrawPoint o && Equals(o);
    public override readonly int GetHashCode() => HashCode.Combine(T, P);
    public static bool operator ==(DrawPoint a, DrawPoint b) => a.Equals(b);
    public static bool operator !=(DrawPoint a, DrawPoint b) => !a.Equals(b);
    public override readonly string ToString() => $"({T}, {P})";
}

/// <summary>Jeden poziom Fibonacciego: wartość w procentach, włączony, własny kolor (null = kolor linii obiektu).</summary>
public sealed class FibLevel
{
    public FibLevel() { }
    public FibLevel(double value, bool on, string? color = null) { Value = value; On = on; Color = color; }
    public double Value { get; set; }
    public bool On { get; set; } = true;
    public string? Color { get; set; }
    // Minotauro; dla innych narzędzi puste i niezapisywane
    /// <summary>Pudełko extension (ShowExtension): od ceny poziomu do ceny <see cref="ExtLevel"/>, w czasie między punktami 3 i 4.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ExtBox { get; set; }
    /// <summary>Linia extension (ShowExtensionLine): pozioma linia na cenie <see cref="ExtLevel"/> z podpisem w procentach.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ExtLine { get; set; }
    /// <summary>Poziom extension w % (0 = brak pudełka i linii).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double ExtLevel { get; set; }
    /// <summary>Podpis pod pudełkiem (np. „TP - Main RZ”).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string? ExtLabel { get; set; }
    /// <summary>Kolor ramki, linii i podpisu extension (null = MinotauroExtBrush z palety).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string? ExtColor { get; set; }
    public FibLevel Clone() => (FibLevel)MemberwiseClone();
}

/// <summary>
/// Wygląd i ustawienia jednego rysunku (wspólna płaska klasa dla wszystkich narzędzi — każde czyta swoje pola). Kolory jako HEX; null = kolor domyślny narzędzia z palety.
/// </summary>
public sealed class DrawingStyle
{
    public string? Color { get; set; }
    public int Width { get; set; } = 1;
    public LineKind Line { get; set; } = LineKind.Solid;
    /// <summary>Wypełnienie (Rectangle, Circle, Price targets, Ruler): włączone, kolor (null = kolor linii), krycie w %.</summary>
    public bool Fill { get; set; }
    public string? FillColor { get; set; }
    public int FillOpacity { get; set; } = 14;
    public bool LeftRay { get; set; }
    public bool RightRay { get; set; }
    /// <summary>Horizontal line: znacznik ceny na osi; Vertical line: znacznik czasu na osi; Rectangle: ceny górnej i dolnej krawędzi.</summary>
    public bool ShowLabel { get; set; }
    /// <summary>Text: treść; Horizontal/Vertical line, Line, Rectangle: własny podpis przy obiekcie (pusty = brak).</summary>
    public string Text { get; set; } = "";
    public int FontSize { get; set; } = 12;
    /// <summary>Text: podkład pod tekstem.</summary>
    public bool TextBack { get; set; }
    /// <summary>Rectangle: przerywana linia środka (nowy prostokąt: włączona, wyłączalna w zębatka).</summary>
    public bool MiddleLine { get; set; }
    /// <summary>Up/Down arrow: wielkość znacznika [px].</summary>
    public int Size { get; set; } = 16;
    // Fibonacci retracement
    public List<FibLevel>? Levels { get; set; }
    public bool Reverse { get; set; }
    public bool ShowTrendLine { get; set; } = true;
    public FibLabelMode LabelMode { get; set; } = FibLabelMode.PriceAndPercent;
    public bool FillLevels { get; set; }
    // Price targets
    public RiskUnit RiskUnit { get; set; } = RiskUnit.Money;
    public double Risk { get; set; } = 200;
    /// <summary>Price targets: przy tworzeniu cel = wejście ± TargetR × ryzyko (potem cel przeciąga się swobodnie).</summary>
    public double TargetR { get; set; } = 2;
    // fala 2
    /// <summary>Regression channel: górne i dolne pasmo = linia regresji ± odchylenie × σ reszt.</summary>
    public double DevUp { get; set; } = 1;
    public double DevDown { get; set; } = 1;
    /// <summary>Elliott Wave Triangles: format podpisów punktów (ShowLabel włącza podpisy).</summary>
    public WaveLabels Labels { get; set; } = WaveLabels.Letters;
    /// <summary>Gann line / Gann fan: lustrzane odbicie w pionie (linie w dół zamiast w górę).</summary>
    public bool Mirrored { get; set; }
    /// <summary>Gann box: pionowe linie (ułamki szerokości); <see cref="Levels"/> = poziome (ułamki wysokości).</summary>
    public List<FibLevel>? Levels2 { get; set; }
    /// <summary>Fibonacci arc: pełne okręgi zamiast półokręgów.</summary>
    public bool FullArc { get; set; }
    /// <summary>Note: tekst widoczny zawsze (wyłączone = tylko po najechaniu albo przy zaznaczeniu).</summary>
    public bool AlwaysShowText { get; set; }

    public DrawingStyle Clone()
    {
        var c = (DrawingStyle)MemberwiseClone();
        c.Levels = Levels?.Select(l => l.Clone()).ToList();
        c.Levels2 = Levels2?.Select(l => l.Clone()).ToList();
        return c;
    }

    public void Normalize()
    {
        Width = Math.Clamp(Width, 1, 40);   // górna granica narzędzia: DrawingTools.MaxWidth (40 tylko Brush / Marker)
        if (!Enum.IsDefined(Line)) Line = LineKind.Solid;
        if (!Enum.IsDefined(LabelMode)) LabelMode = FibLabelMode.PriceAndPercent;
        if (!Enum.IsDefined(RiskUnit)) RiskUnit = RiskUnit.Money;
        FillOpacity = Math.Clamp(FillOpacity, 0, 100);
        FontSize = Math.Clamp(FontSize, 8, 48);
        Size = Math.Clamp(Size, 8, 48);
        Color = OrderFlow.ProfileColor.Normalize(Color);
        FillColor = OrderFlow.ProfileColor.Normalize(FillColor);
        Text ??= "";
        if (Text.Length > 500) Text = Text[..500];
        if (double.IsNaN(Risk) || Risk < 0) Risk = 0;
        if (double.IsNaN(TargetR) || TargetR <= 0) TargetR = 2;
        if (!Enum.IsDefined(Labels)) Labels = WaveLabels.Letters;
        DevUp = double.IsNaN(DevUp) ? 1 : Math.Clamp(DevUp, 0, 10);
        DevDown = double.IsNaN(DevDown) ? 1 : Math.Clamp(DevDown, 0, 10);
        Levels = Clean(Levels);
        Levels2 = Clean(Levels2);
    }

    private static List<FibLevel>? Clean(List<FibLevel>? levels)
    {
        if (levels is null) return null;
        var l = levels.Where(x => x is not null && !double.IsNaN(x.Value) && !double.IsInfinity(x.Value)).Take(24).ToList();
        foreach (var x in l)
        {
            x.Color = OrderFlow.ProfileColor.Normalize(x.Color);
            x.ExtColor = OrderFlow.ProfileColor.Normalize(x.ExtColor);
            if (double.IsNaN(x.ExtLevel) || double.IsInfinity(x.ExtLevel)) x.ExtLevel = 0;
            if (x.ExtLabel is { Length: > 60 }) x.ExtLabel = x.ExtLabel[..60];
        }
        return l;
    }
}

/// <summary>Rysunek na wykresie: narzędzie, okno (główny wykres albo podokno wskaźnika), punkty (czas UTC + cena / wartość), styl, blokada położenia i ukrycie.</summary>
public sealed class DrawingObject
{
    public int Id { get; set; }
    public string Tool { get; set; } = "";
    /// <summary>
    /// Okno rysunku: null = główny wykres (cena), <c>"delta"</c> / <c>"cvd"</c> = podokno wskaźnika (punkty w wartościach wskaźnika).
    /// Ustalane przy pierwszym punkcie; gdy podokna nie ma na wykresie, rysunek czeka w zapisie i wraca razem z nim.
    /// </summary>
    public string? Pane { get; set; }
    public List<DrawPoint> Points { get; set; } = [];
    public DrawingStyle Style { get; set; } = new();
    /// <summary>„Lock location”: obiekt da się zaznaczyć, ale nie przesunąć.</summary>
    public bool Locked { get; set; }
    public bool Hidden { get; set; }
    /// <summary>Autor: null = użytkownik, <c>"ai"</c> = narysowane przez AI przez MCP (e6g) — usuwane jednym ruchem „Clear AI drawings”.</summary>
    public string? By { get; set; }

    [JsonIgnore] public DrawingToolDef? Def => DrawingTools.Find(Tool);

    /// <summary>Kopia głęboka; brak stylu/punktów z pliku (null) zostaje nullem — <see cref="DrawingSet.Normalize"/> nada styl fabryczny / odrzuci obiekt.</summary>
    public DrawingObject Clone() => new() { Id = Id, Tool = Tool, Pane = Pane, Points = Points is null ? null! : [.. Points], Style = Style?.Clone()!, Locked = Locked, Hidden = Hidden, By = By };
}

/// <summary>
/// Rysunki sesji: lista na symbol (rysunki NQ widać na wszystkich wykresach NQ w tej sesji — „AllChartsWithSameSymbol”).
/// Zapisywane w układzie wykresów (sesja replaya albo settings.json poza sesją).
/// </summary>
public sealed class DrawingSet
{
    public Dictionary<string, List<DrawingObject>> BySymbol { get; set; } = [];

    public List<DrawingObject> For(string symbol)
    {
        if (!BySymbol.TryGetValue(symbol, out var l)) BySymbol[symbol] = l = [];
        return l;
    }

    public int NextId() => BySymbol.Values.SelectMany(x => x).Select(d => d.Id).DefaultIfEmpty(0).Max() + 1;

    [JsonIgnore] public bool Any => BySymbol is not null && BySymbol.Values.Any(l => l is { Count: > 0 });

    public DrawingSet Clone() => new() { BySymbol = (BySymbol ?? []).Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value.Where(d => d is not null).Select(d => d.Clone()).ToList()) };

    /// <summary>Po wczytaniu: znane narzędzia (zrobione, nie tymczasowe), znane okno (nieznane podokno albo narzędzie niedozwolone w podoknie = odrzucone),
    /// poprawne punkty (liczba klików narzędzia; zmienna liczba w granicach min–max), style w granicach, unikalne Id.</summary>
    public void Normalize()
    {
        BySymbol ??= [];
        // Stare zapisy: rysunki pod „NQ” trafiają do „MNQ” (dopisane, jeśli MNQ już ma własne); własny instrument „NQ” usera zostaje, jak jest.
        foreach (var k in BySymbol.Keys.ToList())
        {
            var ck = Instrument.Canonical(k);
            if (ck == k) continue;
            var moved = BySymbol[k] ?? [];
            BySymbol.Remove(k);
            if (BySymbol.TryGetValue(ck, out var into)) (into ?? []).AddRange(moved); else BySymbol[ck] = moved;
        }
        var seen = new HashSet<int>();
        var next = 1;
        foreach (var key in BySymbol.Keys.ToList())
        {
            var list = (BySymbol[key] ?? []).Where(d => d is not null && DrawingTools.Find(d.Tool) is { Implemented: true, Temporary: false } && d.Tool != DrawingTools.CustomProfile
                && (d.Pane is null || (DrawingTools.Panes.Contains(d.Pane) && DrawingTools.AllowedInPane(d.Tool)))).ToList();
            foreach (var d in list)
            {
                d.Points ??= [];
                d.Style ??= DrawingTools.FactoryStyle(d.Tool);
                d.Style.Normalize();
                d.Style.Width = Math.Min(d.Style.Width, DrawingTools.MaxWidth(d.Tool));
                d.Style.Levels ??= DrawingTools.DefaultLevels(d.Tool);
                d.Style.Levels2 ??= DrawingTools.DefaultLevels2(d.Tool);
                next = Math.Max(next, d.Id + 1);
            }
            list.RemoveAll(d => !DrawingGeometry.ValidPointCount(d.Def!, d.Points.Count) || d.Points.Any(p => double.IsNaN(p.P) || double.IsInfinity(p.P)));
            foreach (var d in list) if (d.Id <= 0 || !seen.Add(d.Id)) { d.Id = next++; seen.Add(d.Id); }
            if (list.Count == 0) BySymbol.Remove(key); else BySymbol[key] = list;
        }
    }
}

/// <summary>Ustawienia narzędzi rysowania wspólne dla wszystkich wykresów i sesji (settings.json): ulubione, magnes, tryb ciągłego rysowania, „Set as default” per narzędzie.</summary>
public sealed class DrawingPrefs
{
    public List<string> Favorites { get; set; } = [.. DrawingTools.DefaultFavorites];
    public bool Magnet { get; set; } = true;
    /// <summary>Zasięg słabego magnesu [px] (0–<see cref="DrawingGeometry.MagnetMaxPx"/>; 0 = tylko tick).</summary>
    public int MagnetStrength { get; set; } = (int)DrawingGeometry.MagnetPx;
    public bool StayInDrawingMode { get; set; }
    public Dictionary<string, DrawingStyle> Defaults { get; set; } = [];

    /// <summary>Styl nowego obiektu: zapisany „Set as default” albo fabryczny.</summary>
    public DrawingStyle StyleFor(string tool)
    {
        var s = Defaults.TryGetValue(tool, out var d) ? d.Clone() : DrawingTools.FactoryStyle(tool);
        s.Levels ??= DrawingTools.DefaultLevels(tool);
        s.Levels2 ??= DrawingTools.DefaultLevels2(tool);
        return s;
    }

    public bool IsFavorite(string id) => Favorites.Contains(id);

    public void ToggleFavorite(string id)
    {
        if (DrawingTools.Find(id) is null) return;
        if (!Favorites.Remove(id)) Favorites.Add(id);
    }

    public void Normalize()
    {
        MagnetStrength = Math.Clamp(MagnetStrength, 0, (int)DrawingGeometry.MagnetMaxPx);
        Favorites = (Favorites ?? [.. DrawingTools.DefaultFavorites]).Where(f => DrawingTools.Find(f) is not null).Distinct().ToList();
        Defaults = (Defaults ?? []).Where(kv => kv.Value is not null && DrawingTools.Find(kv.Key) is not null).ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var (tool, s) in Defaults) { s.Normalize(); s.Width = Math.Min(s.Width, DrawingTools.MaxWidth(tool)); }
    }
}
