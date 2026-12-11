using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tpo;

/// <summary>Kolorowanie liter/komórek TPO.</summary>
public enum TpoColoring { SingleColor = 0, UpDownProfile = 1, UpDownBars = 2, HeatMap = 3, DeltaProfile = 4, DeltaPrice = 5, DeltaBars = 6, VolumeProfile = 7, VolumePrice = 8, VolumeBars = 9 }

/// <summary>Litery albo pełne komórki (Boxes).</summary>
public enum TpoDisplay { Letters = 0, Boxes = 1 }

/// <summary>Initial Balance: zakolorowane litery okna IB (Area) albo osobny słupek obok profilu (Bar).</summary>
public enum TpoIbStyle { Area = 0, Bar = 1 }

/// <summary>Tryb prezentacji profilu: Standard (litery w wierszu od lewej), Split (każda świeca w swojej kolumnie) i dwa złożenia.</summary>
public enum TpoState { Standard = 0, Split = 1, StandardAndSplit = 2, SplitAndStandard = 3 }

/// <summary>Kierunek świecy litery / profilu po zaokrągleniu do kroku.</summary>
public enum TpoDir { None = 0, Up = 1, Down = 2 }

/// <summary>Flagi litery (§7.1.4 TPOChartLetterType).</summary>
[Flags]
public enum TpoLetterType { None = 0, OpenOfBar = 1, CloseOfBar = 2, OpenOfProfile = 4, CloseOfProfile = 8, Halfback = 0x10 }

/// <summary>Marker open/close profilu: strzałka na literze, kolor tła litery, strzałka poza profilem (domyślnie).</summary>
public enum TpoMarker { Arrow = 0, LetterBack = 1, ArrowOutside = 2 }

public enum TpoPoc { None = 0, Final = 1, Migrating = 2, FinalMigrating = 3 }

/// <summary>Linie poziomów w prawo od profilu (§7.1.10 „Draw lines”).</summary>
public enum TpoLines { None = 0, EndOfProfile = 1, UntilIntersection = 2, Ray = 3 }

public enum TpoOutOfVa { None = 0, Shadow = 1, CustomColor = 2 }

/// <summary>Marker na każdej świecy (§7.1.5 „Markers on each bar”).</summary>
public enum TpoEachBar { None = 0, Open = 1, Close = 2, Halfback = 3, CloseAndOpen = 4, CloseOpenHalfback = 5 }

/// <summary>Wygląd markera na każdej świecy: kreska przy literze albo kolor litery/komórki.</summary>
public enum TpoEachBarType { Dash = 0, LetterBack = 1 }

/// <summary>Okres agregacji (Build from / Profile aggregation). Sekund nie ma — dane wykresu są minutowe.</summary>
public enum TpoPeriod { Minute = 1, Hour = 2, Day = 3, Week = 4, Month = 5 }

/// <summary>Wiersze tabeli statystyk pod profilami (§7.1.8; Open Interest pominięty — brak danych w archiwum).</summary>
public enum TpoStat
{
    Tpo, Vah, Val, Poc, Rf, Midpoint, Volume, Delta, Trades, TpoUp, TpoDown, PocCount, VaVolume,
    Range, RangeTicks, VaRange, VaRangeTicks, IbHigh, IbLow, IbRange, IbRangeTicks, IbVolume,
}

/// <summary>Linia poziomu (POC, VAH/VAL, Singles, Midpoint, IB…): tryb + kolor (null = domyślny z palety), grubość, styl.</summary>
public sealed class TpoLineSettings
{
    public TpoLines Mode { get; set; }
    public string? Color { get; set; }
    public int Width { get; set; } = 1;
    public LineKind Style { get; set; } = LineKind.Dash;

    public TpoLineSettings() { }
    public TpoLineSettings(LineKind style) { Style = style; }

    public void Normalize()
    {
        if (!Enum.IsDefined(Mode)) Mode = TpoLines.None;
        if (!Enum.IsDefined(Style)) Style = LineKind.Dash;
        Width = Math.Clamp(Width, 1, 5);
        Color = ProfileColor.Normalize(Color);
    }

    public TpoLineSettings Clone() => (TpoLineSettings)MemberwiseClone();
}

/// <summary>Rozszerzenie IB (#1–#4): linie IBHigh + IB_Range·Value% i IBLow − IB_Range·Value%.</summary>
public sealed class TpoIbExtension
{
    public int Value { get; set; } = 100;
    public TpoLineSettings Line { get; set; } = new();
    public void Normalize() { Value = Math.Clamp(Value, 1, 1000); Line ??= new(); Line.Normalize(); }
    public TpoIbExtension Clone() => new() { Value = Value, Line = Line.Clone() };
}

/// <summary>
/// Ustawienia panelu TPO Chart. Zapis w specyfikacji wykresu (układ / sesja replaya). Kolory jako HEX (null = domyślny z palety).
/// Agregacja (Build from / Profile / History / krok) zmienia się tylko przez „Apply” w okienku AGGREGATION — reszta działa od razu.
/// </summary>
public sealed class TpoSettings
{
    public const int Letters = 52;
    public const int MarginBetweenProfiles = 5;
    /// <summary>Poziomy zoomu X (szerokość komórki w px; §7.1.10 ActiveZoomLevels) i „główne” kroki kółka.</summary>
    public static readonly int[] ZoomLevels = [1, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 28, 32, 34, 36, 38, 40, 44, 46, 50, 54, 56, 60, 64, 68, 72, 76, 80, 90, 96, 100, 110, 130, 150, 170, 200];
    public static readonly int[] WheelLevels = [1, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 26, 50, 76, 100, 150, 200];

    // ── agregacja (ukryte w oknie; AGGREGATION + Apply) ──
    public int BuildValue { get; set; } = 30;
    public TpoPeriod BuildPeriod { get; set; } = TpoPeriod.Minute;
    public int ProfileValue { get; set; } = 1;
    public TpoPeriod ProfilePeriod { get; set; } = TpoPeriod.Day;
    /// <summary>Zakres historii: tyle dni handlowych wstecz od ostatniej świecy (w replayu od T).</summary>
    public int HistoryDays { get; set; } = 10;
    /// <summary>Profil per sesja: dzień ETH dzielony na noc (18:00 NY → otwarcie RTH) i RTH (otwarcie → zamknięcie RTH). Odpowiednik „≥ 2 sesje główne”.</summary>
    public bool SplitSessions { get; set; }
    public bool UseCustomStep { get; set; }
    /// <summary>Krok wiersza w tickach; przy UseCustomStep=false nadpisywany przez automatyczną korektę.</summary>
    public int CustomStep { get; set; } = 1;

    // ── Style ──
    public TpoDisplay Display { get; set; } = TpoDisplay.Boxes;
    public TpoColoring Coloring { get; set; } = TpoColoring.HeatMap;
    public string? SingleColor { get; set; }
    public string? UpColor { get; set; }
    public string? DownColor { get; set; }
    public string? NoneColor { get; set; }
    public string? BoxTextColor { get; set; }
    public bool FixedRatio { get; set; }
    public bool ShowBar { get; set; } = true;
    public bool ShowRowCount { get; set; }
    /// <summary>Szerokość komórki (skala X) w px — jeden z <see cref="ZoomLevels"/>; 0 = dopasuj przy pierwszym wczytaniu.</summary>
    public int CellWidth { get; set; }

    // ── Value Area ──
    public bool ShowValueArea { get; set; } = true;
    public int ValueAreaPercent { get; set; } = 70;
    public TpoOutOfVa OutOfVa { get; set; } = TpoOutOfVa.Shadow;
    public string? OutOfVaText { get; set; }
    public string? OutOfVaBack { get; set; }
    public TpoLineSettings VaLine { get; set; } = new();

    // ── POC ──
    public TpoPoc Poc { get; set; } = TpoPoc.Final;
    public string? PocFinalColor { get; set; }
    public string? PocMigratingColor { get; set; }
    public TpoLineSettings PocLine { get; set; } = new();

    // ── markery ──
    public bool ShowOpen { get; set; } = true;
    public string? OpenColor { get; set; }
    public TpoMarker OpenMarker { get; set; } = TpoMarker.ArrowOutside;
    public TpoLineSettings OpenLine { get; set; } = new();
    public bool ShowClose { get; set; } = true;
    public string? CloseColor { get; set; }
    public TpoMarker CloseMarker { get; set; } = TpoMarker.ArrowOutside;
    public TpoLineSettings CloseLine { get; set; } = new();
    public TpoEachBar EachBar { get; set; } = TpoEachBar.None;
    public TpoEachBarType EachBarType { get; set; } = TpoEachBarType.Dash;
    public string? EachOpenColor { get; set; }
    public string? EachCloseColor { get; set; }
    public string? EachHalfColor { get; set; }

    // ── Singles ──
    public TpoLineSettings SinglesLine { get; set; } = new();

    // ── Midpoint ──
    public bool ShowMidpoint { get; set; } = true;
    public string? MidpointColor { get; set; }
    public TpoLineSettings MidpointLine { get; set; } = new();

    // ── Initial Balance ──
    public bool ShowIb { get; set; } = true;
    public TpoIbStyle IbStyle { get; set; } = TpoIbStyle.Area;
    public bool IbOpenMarker { get; set; } = true;
    public int IbValue { get; set; } = 1;
    public TpoPeriod IbPeriod { get; set; } = TpoPeriod.Hour;
    public string? IbColor { get; set; }
    public TpoLineSettings IbHighLine { get; set; } = new();
    public TpoLineSettings IbMidLine { get; set; } = new(LineKind.Dot);
    public TpoLineSettings IbLowLine { get; set; } = new();
    public List<TpoIbExtension> IbExtensions { get; set; } = DefaultExtensions();

    // ── Volume Analysis (profil wolumenu obok TPO) ──
    public bool VolumeProfile { get; set; }
    public VaField VolumeField { get; set; } = VaField.Volume;
    public bool VolumeShowValueArea { get; set; } = true;
    public int VolumeWidthPercent { get; set; } = 30;
    public TpoLineSettings VolumePocLine { get; set; } = new();
    public TpoLineSettings VolumeVaLine { get; set; } = new();

    // ── skróty (grupa „TPO”, bez domyślnych klawiszy): id polecenia → gest, np. "Ctrl+Shift+P" ──
    public Dictionary<string, string> Hotkeys { get; set; } = [];

    // ── statystyki ──
    public bool ShowStats { get; set; } = true;
    public List<TpoStat> StatColumns { get; set; } = DefaultStats();

    public static List<TpoIbExtension> DefaultExtensions() => [new() { Value = 50 }, new() { Value = 100 }, new() { Value = 200 }, new() { Value = 300 }];
    public static List<TpoStat> DefaultStats() => [TpoStat.Tpo, TpoStat.Vah, TpoStat.Val, TpoStat.Poc, TpoStat.Rf];

    /// <summary>Interwał świec, z których budowane są litery (Build from).</summary>
    public ChartInterval BuildInterval => BuildIntervalOf(BuildValue, BuildPeriod);

    public static ChartInterval BuildIntervalOf(int value, TpoPeriod period) =>
        ChartInterval.TryParse(value.ToString(System.Globalization.CultureInfo.InvariantCulture) + period switch { TpoPeriod.Hour => "h", TpoPeriod.Day => "D", _ => "m" }, out var iv, out _) ? iv : ChartInterval.M30;

    /// <summary>Długość okresu w minutach do walidacji.</summary>
    public static long Minutes(TpoPeriod p) => p switch { TpoPeriod.Hour => 60, TpoPeriod.Day => 1440, TpoPeriod.Week => 7 * 1440, TpoPeriod.Month => 30 * 1440, _ => 1 };

    /// <summary>Walidacja AGGREGATION (§7.1.3): null = poprawne, inaczej komunikat (blokuje „Apply”).</summary>
    public static string? ValidateAggregation(int buildValue, TpoPeriod buildPeriod, int profileValue, TpoPeriod profilePeriod)
    {
        if (buildPeriod is not (TpoPeriod.Minute or TpoPeriod.Hour or TpoPeriod.Day)) return "Build from: minutes, hours or days only.";
        if (buildValue < 1 || buildValue > 10000 || profileValue < 1 || profileValue > 1000) return "Incorrect parameters: value out of range.";
        if (!ChartInterval.TryParse(buildValue.ToString(System.Globalization.CultureInfo.InvariantCulture) + buildPeriod switch { TpoPeriod.Hour => "h", TpoPeriod.Day => "D", _ => "m" }, out _, out var err)) return "Build from: " + err;
        var b = buildValue * Minutes(buildPeriod); var p = profileValue * Minutes(profilePeriod);
        if (p < b) return "Incorrect parameters: build from should be less than the profile.";
        if (p % b != 0) return "Incorrect parameters: build from should be a multiple of the profile.";
        return null;
    }

    /// <summary>Podpis ustawień, które zmieniają podział na profile (zapamiętany układ Merge/Divide ważny tylko przy tym samym podpisie).</summary>
    public string LayoutSignature(SessionMode mode) => $"{BuildValue}{BuildPeriod}/{ProfileValue}{ProfilePeriod}/{SplitSessions}/{mode}";

    /// <summary>Podpis ustawień, od których zależy przeliczenie profili (zmiana = przeliczenie, nie tylko przerysowanie).</summary>
    public string CalcSignature(SessionMode mode) => $"{LayoutSignature(mode)}/{HistoryDays}/{UseCustomStep}/{(UseCustomStep ? CustomStep : 0)}/{ValueAreaPercent}/{IbValue}{IbPeriod}";

    public void Normalize()
    {
        if (!Enum.IsDefined(BuildPeriod) || BuildPeriod is TpoPeriod.Week or TpoPeriod.Month) BuildPeriod = TpoPeriod.Minute;
        if (!Enum.IsDefined(ProfilePeriod)) ProfilePeriod = TpoPeriod.Day;
        BuildValue = Math.Clamp(BuildValue, 1, 10000); ProfileValue = Math.Clamp(ProfileValue, 1, 1000);
        if (ValidateAggregation(BuildValue, BuildPeriod, ProfileValue, ProfilePeriod) is not null) { BuildValue = 30; BuildPeriod = TpoPeriod.Minute; ProfileValue = 1; ProfilePeriod = TpoPeriod.Day; }
        HistoryDays = Math.Clamp(HistoryDays, 1, 400);
        CustomStep = Math.Clamp(CustomStep, 1, 10_000_000);
        if (!Enum.IsDefined(Display)) Display = TpoDisplay.Boxes;
        if (!Enum.IsDefined(Coloring)) Coloring = TpoColoring.HeatMap;
        if (CellWidth != 0 && Array.IndexOf(ZoomLevels, CellWidth) < 0) CellWidth = ZoomLevels.OrderBy(z => Math.Abs(z - CellWidth)).First();
        ValueAreaPercent = Math.Clamp(ValueAreaPercent, 1, 100);
        if (!Enum.IsDefined(OutOfVa)) OutOfVa = TpoOutOfVa.Shadow;
        if (!Enum.IsDefined(Poc)) Poc = TpoPoc.Final;
        if (!Enum.IsDefined(OpenMarker)) OpenMarker = TpoMarker.ArrowOutside;
        if (!Enum.IsDefined(CloseMarker)) CloseMarker = TpoMarker.ArrowOutside;
        if (!Enum.IsDefined(EachBar)) EachBar = TpoEachBar.None;
        if (!Enum.IsDefined(EachBarType)) EachBarType = TpoEachBarType.Dash;
        if (!Enum.IsDefined(IbStyle)) IbStyle = TpoIbStyle.Area;
        if (!Enum.IsDefined(IbPeriod) ) IbPeriod = TpoPeriod.Hour;
        IbValue = Math.Clamp(IbValue, 1, 10000);
        if (!Enum.IsDefined(VolumeField)) VolumeField = VaField.Volume;
        VolumeWidthPercent = Math.Clamp(VolumeWidthPercent, 5, 100);
        foreach (var l in Lines()) l.Normalize();
        IbExtensions ??= DefaultExtensions();
        while (IbExtensions.Count < 4) IbExtensions.Add(new TpoIbExtension { Value = DefaultExtensions()[IbExtensions.Count].Value });
        if (IbExtensions.Count > 4) IbExtensions.RemoveRange(4, IbExtensions.Count - 4);
        foreach (var e in IbExtensions) e.Normalize();
        StatColumns = (StatColumns ?? DefaultStats()).Where(Enum.IsDefined).Distinct().ToList();
        Hotkeys = (Hotkeys ?? []).Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value.Trim());
        SingleColor = ProfileColor.Normalize(SingleColor); UpColor = ProfileColor.Normalize(UpColor); DownColor = ProfileColor.Normalize(DownColor);
        NoneColor = ProfileColor.Normalize(NoneColor); BoxTextColor = ProfileColor.Normalize(BoxTextColor); OutOfVaText = ProfileColor.Normalize(OutOfVaText);
        OutOfVaBack = ProfileColor.Normalize(OutOfVaBack); PocFinalColor = ProfileColor.Normalize(PocFinalColor); PocMigratingColor = ProfileColor.Normalize(PocMigratingColor);
        OpenColor = ProfileColor.Normalize(OpenColor); CloseColor = ProfileColor.Normalize(CloseColor); EachOpenColor = ProfileColor.Normalize(EachOpenColor);
        EachCloseColor = ProfileColor.Normalize(EachCloseColor); EachHalfColor = ProfileColor.Normalize(EachHalfColor); MidpointColor = ProfileColor.Normalize(MidpointColor);
        IbColor = ProfileColor.Normalize(IbColor);
    }

    /// <summary>Wszystkie linie poziomów (do normalizacji i klonowania).</summary>
    public IEnumerable<TpoLineSettings> Lines()
    {
        VaLine ??= new(); PocLine ??= new(); OpenLine ??= new(); CloseLine ??= new(); SinglesLine ??= new(); MidpointLine ??= new();
        IbHighLine ??= new(); IbMidLine ??= new(LineKind.Dot); IbLowLine ??= new(); VolumePocLine ??= new(); VolumeVaLine ??= new();
        return [VaLine, PocLine, OpenLine, CloseLine, SinglesLine, MidpointLine, IbHighLine, IbMidLine, IbLowLine, VolumePocLine, VolumeVaLine];
    }

    public TpoSettings Clone()
    {
        var c = (TpoSettings)MemberwiseClone();
        c.VaLine = VaLine.Clone(); c.PocLine = PocLine.Clone(); c.OpenLine = OpenLine.Clone(); c.CloseLine = CloseLine.Clone();
        c.SinglesLine = SinglesLine.Clone(); c.MidpointLine = MidpointLine.Clone(); c.IbHighLine = IbHighLine.Clone(); c.IbMidLine = IbMidLine.Clone();
        c.IbLowLine = IbLowLine.Clone(); c.VolumePocLine = VolumePocLine.Clone(); c.VolumeVaLine = VolumeVaLine.Clone();
        c.IbExtensions = IbExtensions.Select(e => e.Clone()).ToList();
        c.StatColumns = [.. StatColumns];
        c.Hotkeys = new Dictionary<string, string>(Hotkeys);
        return c;
    }
}

/// <summary>Zapamiętany profil układu (Merge / Divide / stan / POC ray) — §7.1.7. Czas w sekundach epoki UTC, przedział [From, To).</summary>
public sealed class TpoSavedProfile
{
    public long From { get; set; }
    public long To { get; set; }
    public TpoState State { get; set; }
    public bool PocRay { get; set; }
    /// <summary>Indeks litery, od której zaczyna się profil (0 = „A”; Divide continuous kontynuuje litery).</summary>
    public int StartLetter { get; set; }
    /// <summary>Granica ostatniego scalenia (Undo last merge dzieli tu profil); -1 = brak.</summary>
    public long UndoAt { get; set; } = -1;

    public TpoSavedProfile Clone() => (TpoSavedProfile)MemberwiseClone();
}

/// <summary>Układ profili panelu TPO (zapis w sesji): lista profili po zmianie układu + znacznik Merge/Divide (Reset all aktywny tylko wtedy).</summary>
public sealed class TpoLayout
{
    /// <summary>Podpis agregacji, przy której układ powstał (<see cref="TpoSettings.LayoutSignature"/>); inny podpis = układ pomijany.</summary>
    public string Signature { get; set; } = "";
    public bool Modified { get; set; }
    public List<TpoSavedProfile> Profiles { get; set; } = [];

    /// <summary>Licznik zmian w pamięci (klucz przeliczenia); nie jest zapisywany.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Version { get; set; }
    public bool Any => Profiles.Count > 0;
    public TpoLayout Clone() => new() { Signature = Signature, Modified = Modified, Profiles = Profiles.Select(p => p.Clone()).ToList() };

    public void Normalize()
    {
        Profiles ??= [];
        Profiles = Profiles.Where(p => p.To > p.From && Enum.IsDefined(p.State)).OrderBy(p => p.From).ToList();
        for (var i = Profiles.Count - 1; i > 0; i--) if (Profiles[i].From < Profiles[i - 1].To) Profiles.RemoveAt(i);   // nakładające się — zostaje wcześniejszy
        foreach (var p in Profiles) p.StartLetter = ((p.StartLetter % TpoSettings.Letters) + TpoSettings.Letters) % TpoSettings.Letters;
        if (Profiles.Count > 600) Profiles.RemoveRange(0, Profiles.Count - 600);
        Signature ??= "";
    }
}
