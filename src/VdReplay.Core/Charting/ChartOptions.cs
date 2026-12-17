using System.Text.Json.Serialization;

namespace VdReplay.Core.Charting;

/// <summary>Styl linii separatora / poziomu.</summary>
public enum LineKind { Solid, Dash, Dot, DashDot }

/// <summary>Format etykiety poziomu ceny: sama nazwa, nazwa + wartość, własny tekst, własny tekst + wartość.</summary>
public enum LevelLabelFormat { Label, LabelAndValue, Custom, CustomAndValue }

/// <summary>Skąd liczone są poziomy dnia/tygodnia/miesiąca: ETH = cały dzień handlowy (18:00 NY), RTH = tylko sesja regularna instrumentu.</summary>
public enum LevelsSession { Eth, Rth }

/// <summary>Ustawienia jednego separatora czasu (YEAR, MONTH…): linia i etykieta przy osi czasu. Kolor null = domyślny z palety.</summary>
public sealed class SeparatorSettings
{
    public bool Enabled { get; set; }
    public LineKind Style { get; set; } = LineKind.DashDot;
    public int Width { get; set; } = 1;
    public string? Color { get; set; }
    public bool ShowLabel { get; set; } = true;
    public string? LabelBack { get; set; }
    public string? LabelText { get; set; }

    public void Normalize()
    {
        if (!Enum.IsDefined(Style)) Style = LineKind.DashDot;
        Width = Math.Clamp(Width, 1, 5);
        Color = OrderFlow.ProfileColor.Normalize(Color); LabelBack = OrderFlow.ProfileColor.Normalize(LabelBack); LabelText = OrderFlow.ProfileColor.Normalize(LabelText);
    }
}

/// <summary>Strefa, w której podana jest godzina otwarcia sesji (separator SESSION). Poland = czas wykresu.</summary>
public enum SessionZone { Poland, NewYork, London, Tokyo }

/// <summary>Wspólny celownik między wykresami: wył., pionowa linia czasu, czas + pozioma linia ceny na wykresach tego samego symbolu.</summary>
public enum CrosshairSync { Off, Time, TimePrice }

/// <summary>Jedna sesja separatora SESSION: nazwa (= etykieta), włączona, godzina otwarcia (minuty od północy) w strefie <see cref="Zone"/>; tylko dni robocze tej strefy.</summary>
public sealed class SessionDef
{
    public string Name { get; set; } = "Session";
    public bool Enabled { get; set; } = true;
    public int StartMin { get; set; }
    public SessionZone Zone { get; set; } = SessionZone.Poland;

    public SessionDef() { }
    public SessionDef(string name, int startMin, SessionZone zone = SessionZone.Poland, bool enabled = true) { Name = name; StartMin = startMin; Zone = zone; Enabled = enabled; }

    public void Normalize()
    {
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Session";
        if (Name.Length > 24) Name = Name[..24];
        StartMin = Math.Clamp(StartMin, 0, 24 * 60 - 1);
        if (!Enum.IsDefined(Zone)) Zone = SessionZone.Poland;
    }

    /// <summary>Klucz do pamięci podręcznej separatorów: zmiana czegokolwiek = liczenie od nowa.</summary>
    public override string ToString() => $"{Name}/{Enabled}/{StartMin}/{Zone}";
}

/// <summary>
/// Własny separator czasu: pionowa linia o godzinie dnia (<see cref="StartMin"/> w strefie <see cref="Zone"/>, id IANA) w wybrane dni tygodnia tej strefy (maska jak w <see cref="ZonedTimeOfDay"/>).
/// Nazwa = etykieta przy osi czasu (gdy <see cref="ShowLabel"/>). Kolor null = domyślny z palety. Rysowana na wykresach minutowych i godzinowych.
/// </summary>
public sealed class CustomSeparator
{
    public string Name { get; set; } = "Separator";
    public bool Enabled { get; set; } = true;
    public int StartMin { get; set; }
    public string Zone { get; set; } = "Etc/UTC";
    public string? Color { get; set; }
    public LineKind Style { get; set; } = LineKind.Dash;
    public int Width { get; set; } = 1;
    public int Days { get; set; } = ZonedTimeOfDay.Weekdays;
    public bool ShowLabel { get; set; } = true;
    public string? LabelBack { get; set; }
    public string? LabelText { get; set; }

    private string? _zoneId;
    private TimeZoneInfo? _zoneInfo;
    /// <summary>Strefa z <see cref="Zone"/> (trzymana, dopóki id się nie zmieni); null, gdy systemowi brak tej strefy.</summary>
    [JsonIgnore] public TimeZoneInfo? ZoneInfo
    {
        get
        {
            if (!ReferenceEquals(_zoneId, Zone) && _zoneId != Zone) { _zoneId = Zone; _zoneInfo = MarketTime.TryZone(Zone); }
            return _zoneInfo;
        }
    }

    public CustomSeparator() { }
    public CustomSeparator(string name, int startMin, string zone) { Name = name; StartMin = startMin; Zone = zone; }

    public void Normalize()
    {
        Name = (Name ?? "").Trim();
        if (Name.Length > 24) Name = Name[..24];
        StartMin = Math.Clamp(StartMin, 0, 24 * 60 - 1);
        if (MarketTime.TryZone(Zone) is null) Zone = "Etc/UTC";
        if (!Enum.IsDefined(Style)) Style = LineKind.Dash;
        Width = Math.Clamp(Width, 1, 5);
        Days &= ZonedTimeOfDay.AllDays;
        Color = OrderFlow.ProfileColor.Normalize(Color); LabelBack = OrderFlow.ProfileColor.Normalize(LabelBack); LabelText = OrderFlow.ProfileColor.Normalize(LabelText);
    }
}

/// <summary>Ustawienia jednego poziomu ceny (DAY HIGH, PREVIOUS DAY LOW…).</summary>
public sealed class PriceLevelSettings
{
    public bool Enabled { get; set; }
    public LineKind Style { get; set; } = LineKind.Dash;
    public int Width { get; set; } = 1;
    public string? Color { get; set; }
    public LevelLabelFormat Format { get; set; } = LevelLabelFormat.LabelAndValue;
    public string CustomText { get; set; } = "";

    public void Normalize()
    {
        if (!Enum.IsDefined(Style)) Style = LineKind.Dash;
        if (!Enum.IsDefined(Format)) Format = LevelLabelFormat.LabelAndValue;
        Width = Math.Clamp(Width, 1, 5);
        Color = OrderFlow.ProfileColor.Normalize(Color);
        CustomText = (CustomText ?? "").Trim();
        if (CustomText.Length > 40) CustomText = CustomText[..40];
    }
}

/// <summary>
/// Globalne ustawienia wykresu (settings.json, wspólne dla wszystkich wykresów i sesji — jak History): separatory czasu i poziomy ceny.
/// Brak pól w starym pliku = domyślne (YEAR/MONTH/WEEK/SESSION oraz DAY OPEN, PREVIOUS DAY HIGH i LOW włączone; sesje Asia/London/New York).
/// </summary>
public sealed class ChartOptions
{
    public Dictionary<string, SeparatorSettings> Separators { get; set; } = [];
    public Dictionary<string, PriceLevelSettings> Levels { get; set; } = [];
    /// <summary>Poziomy rysowane pod świecami zamiast nad nimi („Move to background”).</summary>
    public bool LevelsToBackground { get; set; }
    /// <summary>„Calculate by session”: ETH (dzień handlowy) albo RTH.</summary>
    public LevelsSession LevelsBy { get; set; } = LevelsSession.Eth;
    /// <summary>Sesje separatora SESSION (lista w „Time separators”); brak w starym pliku = <see cref="DefaultSessions"/>, pusta lista zostaje pusta.</summary>
    public List<SessionDef>? Sessions { get; set; }
    /// <summary>Własne separatory czasu (godzina + strefa); brak w starym pliku = pusta lista.</summary>
    public List<CustomSeparator> CustomSeparators { get; set; } = [];
    /// <summary>Wygląd świec (korpus, obramowanie, knot); kolor null = kolor z motywu.</summary>
    public CandleStyle Candles { get; set; } = new();
    /// <summary>Pod ceną na osi ceny: czas do zamknięcia bieżącej świecy (czas replayu). Brak pola w starym pliku = włączone.</summary>
    public bool CandleCountdown { get; set; } = true;
    /// <summary>Zegar replayu na wykresie (domyślnie wyłączony).</summary>
    public ChartClockSettings Clock { get; set; } = new();

    /// <summary>Domyślne sesje, w czasie wykresu (PL): Asia 00:00, London 08:00 (PL); New York 09:30 w strefie NY (otwarcie RTH, poprawne także w tygodniach różnicy DST).</summary>
    public static List<SessionDef> DefaultSessions() => [new("Asia", 0), new("London", 8 * 60), new("New York", 9 * 60 + 30, SessionZone.NewYork)];
    public const int MaxSessions = 12;
    public const int MaxCustomSeparators = 12;

    public ChartOptions() => Normalize();

    public SeparatorSettings Sep(SepKind k) => Separators[k.ToString()];
    public PriceLevelSettings Level(PriceLevelDef d) => Levels[d.Key];

    /// <summary>Po wczytaniu z pliku: brakujące wpisy uzupełnione domyślnymi, wartości w granicach.</summary>
    public void Normalize()
    {
        Separators = Separators is null ? [] : new Dictionary<string, SeparatorSettings>(Separators.Where(kv => kv.Value is not null));
        Levels = Levels is null ? [] : new Dictionary<string, PriceLevelSettings>(Levels.Where(kv => kv.Value is not null));
        foreach (var k in Enum.GetValues<SepKind>())
        {
            if (!Separators.TryGetValue(k.ToString(), out var s)) Separators[k.ToString()] = s = new SeparatorSettings { Enabled = k is SepKind.Year or SepKind.Month or SepKind.Week or SepKind.Session };
            s.Normalize();
        }
        foreach (var d in PriceLevelDefs.All)
        {
            if (!Levels.TryGetValue(d.Key, out var l)) Levels[d.Key] = l = new PriceLevelSettings { Enabled = d.Key is "DayOpen" or "PrevDayHigh" or "PrevDayLow" };
            l.Normalize();
        }
        if (!Enum.IsDefined(LevelsBy)) LevelsBy = LevelsSession.Eth;
        Sessions = Sessions is null ? DefaultSessions() : Sessions.Where(x => x is not null).Take(MaxSessions).ToList();
        foreach (var x in Sessions) x.Normalize();
        CustomSeparators = CustomSeparators is null ? [] : CustomSeparators.Where(x => x is not null).Take(MaxCustomSeparators).ToList();
        foreach (var x in CustomSeparators) x.Normalize();
        Candles ??= new(); Candles.Normalize();
        Clock ??= new(); Clock.Normalize();
    }

    public bool AnyLevel => Levels.Values.Any(l => l.Enabled);
    public bool AnySeparator => Separators.Values.Any(s => s.Enabled);
    public bool AnyCustomSeparator => CustomSeparators.Any(s => s.Enabled);
}

/// <summary>Świece: korpus, obramowanie i knot włączane osobno, każdy z kolorem wzrostowym i spadkowym (null = kolor z motywu).</summary>
public sealed class CandleStyle
{
    public bool Body { get; set; } = true;
    public bool Borders { get; set; } = true;
    public bool Wick { get; set; } = true;
    public string? UpBody { get; set; }
    public string? DownBody { get; set; }
    public string? UpBorder { get; set; }
    public string? DownBorder { get; set; }
    public string? UpWick { get; set; }
    public string? DownWick { get; set; }

    public void Normalize()
    {
        UpBody = OrderFlow.ProfileColor.Normalize(UpBody); DownBody = OrderFlow.ProfileColor.Normalize(DownBody);
        UpBorder = OrderFlow.ProfileColor.Normalize(UpBorder); DownBorder = OrderFlow.ProfileColor.Normalize(DownBorder);
        UpWick = OrderFlow.ProfileColor.Normalize(UpWick); DownWick = OrderFlow.ProfileColor.Normalize(DownWick);
    }
}
