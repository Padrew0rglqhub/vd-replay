namespace VdReplay.Core.Settings;

/// <summary>Stan okna i UI zapamiętywany między uruchomieniami.</summary>
public sealed class AppSettings
{
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 820;
    public bool WindowMaximized { get; set; }
    public bool RailCollapsed { get; set; }

    /// <summary>Wykres: symbol (nazwa w UI), interwał ("1m".."1D") i sesja ("ETH"/"RTH").</summary>
    public string ChartSymbol { get; set; } = "MNQ";
    public string ChartInterval { get; set; } = "5m";
    public string ChartSession { get; set; } = "ETH";

    /// <summary>Układ wykresów poza sesją replaya (lista wykresów, układ, odpięte okna). Brak w starych plikach — wtedy jeden wykres z pól powyżej.</summary>
    public VdReplay.Core.Replay.ChartLayoutState? Workspace { get; set; }

    /// <summary>Zapisane workspace'y (układ okien i paneli, globalne — niezależne od sesji); null = jeszcze nie przeliczone ze starego <see cref="Workspace"/>.</summary>
    public List<VdReplay.Core.Replay.WorkspaceEntry>? Workspaces { get; set; }
    public string? ActiveWorkspace { get; set; }

    /// <summary>Dolny pasek historii trade'ów: rozwinięty i jego wysokość.</summary>
    public bool TradeHistoryOpen { get; set; }
    public double TradeHistoryHeight { get; set; } = 180;
    /// <summary>Trade panel (BRAIN): ryzyko, kafelki, sufit kontraktów, ilość szybkich wejść.</summary>
    public VdReplay.Core.Trading.TradeSettings? Trading { get; set; }
    /// <summary>Kontrakt handlowany na wykresie danego symbolu (NQ → MNQ albo NQ…).</summary>
    public Dictionary<string, string>? TradeContracts { get; set; }

    /// <summary>Własne interwały użytkownika (etykiety, np. "90m", "2D"), w kolejności dodania.</summary>
    public List<string> CustomIntervals { get; set; } = [];

    /// <summary>Własne cele menu „Jump” (nazwa, godzina, strefa); null = jeszcze nie zapisane (gotowe przykłady <see cref="JumpTarget.Defaults"/>), pusta lista zostaje pusta.</summary>
    public List<JumpTarget>? JumpTargets { get; set; }

    /// <summary>Replay: prędkość (krotność czasu rynkowego) i automatyczny przeskok poza sesją RTH.</summary>
    public double ReplaySpeed { get; set; } = 10;
    public bool RthSkip { get; set; } = true;
    /// <summary>Zrzuty przy trade'ach (wejście / wyjście) do &lt;sesja&gt;/shots — zębatka, domyślnie wł.</summary>
    public bool TradeShots { get; set; } = true;

    /// <summary>Pływający pasek replaya: położenie jako ułamek wolnego miejsca w obszarze wykresu (0..1); null = domyślne (dół, środek).</summary>
    public double? ReplayBarX { get; set; }
    public double? ReplayBarY { get; set; }
    /// <summary>Tryb paska replaya: false (domyślnie) = zadokowany pod wykresem, true = pływający.</summary>
    public bool ReplayBarFloating { get; set; }

    /// <summary>Ustawienia footprintu dla nowych wykresów („Set as default”); null = fabryczne.</summary>
    public VdReplay.Core.OrderFlow.FootprintSettings? FootprintDefaults { get; set; }

    /// <summary>Globalne ustawienia History narzędzi (wspólne dla wszystkich wykresów i sesji); null = jeszcze nie zapisane (pierwsze uruchomienie po zmianie: brane z aktywnego wykresu).</summary>
    public VdReplay.Core.OrderFlow.HistoryGlobals? History { get; set; }

    /// <summary>Globalne ustawienia wykresu (separatory czasu, poziomy ceny) — wspólne dla wszystkich wykresów i sesji; null = jeszcze nie zapisane (domyślne).</summary>
    public VdReplay.Core.Charting.ChartOptions? Chart { get; set; }

    /// <summary>Narzędzia rysowania: ulubione na lewym pasku, magnes, „Stay in drawing mode”, „Set as default” per narzędzie; null = domyślne.</summary>
    public VdReplay.Core.Drawing.DrawingPrefs? Drawing { get; set; }

    /// <summary>zębatka „Chart time zone”: id strefy (IANA albo Windows) dla osi czasu, etykiet, paneli, AI i MCP; null = strefa systemu Windows.</summary>
    public string? ChartTimeZone { get; set; }
    /// <summary>Przewodnik po pierwszym uruchomieniu został pokazany (Next / Skip / koniec); ponownie: Help → Show tour.</summary>
    public bool TourSeen { get; set; }
    /// <summary>zębatka Appearance: nazwa aktywnego motywu kolorów (globalnie, nie per workspace); null = VD Dark.</summary>
    public string? Theme { get; set; }
    /// <summary>Dashboard (e7g): nazwa tradera w profilu; null = nazwa konta Windows.</summary>
    public string? TraderName { get; set; }
    /// <summary>Dashboard (e7g): próg BE w R (|R| ≤ próg = BE); domyślnie 0.</summary>
    public double StatsBeThreshold { get; set; }
    /// <summary>Dashboard (e7g): sortowanie listy sesji („opened”, „name”, „trades”, „netr”, „wr”).</summary>
    public string? DashboardSort { get; set; }
    /// <summary>zębatka „Sync crosshair”: wspólny celownik między wykresami (domyślnie czas + cena dla tego samego symbolu).</summary>
    public VdReplay.Core.Charting.CrosshairSync CrosshairSync { get; set; } = VdReplay.Core.Charting.CrosshairSync.TimePrice;

    /// <summary>Korzeń archiwum danych (zawiera tiki/ i parquet/). Pusty = domyślny.</summary>
    public string? ArchiveRoot { get; set; }

    /// <summary>Folder z danymi księgi (heatmapa, DOM, vdr_depth): &lt;folder&gt;/&lt;SYMBOL&gt;/YYYY-MM-DD.parquet; pusty = tylko &lt;data&gt;/depth i &lt;archiwum&gt;/ksiega.</summary>
    public string? DepthRoot { get; set; }

    /// <summary>Asystent i AI journal (e6f); klucze tylko zaszyfrowane DPAPI.</summary>
    public VdReplay.Core.Ai.AiSettings Ai { get; set; } = new();

    // ───────────────────────── okno ustawień (e7h) ─────────────────────────
    /// <summary>Ekran startowy: false (domyślnie) = dashboard, true = od razu ostatnia sesja (jak Continue).</summary>
    public bool StartWithLastSession { get; set; }
    /// <summary>Przy starcie (w tle) zapytaj GitHub Releases o nowszą wersję; stare pliki bez pola = włączone.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Pytanie przed zamknięciem apki, gdy jest otwarta sesja replaya (domyślnie wł.).</summary>
    public bool ConfirmClose { get; set; } = true;
    /// <summary>Start w zapisanym rozmiarze i miejscu okna (domyślnie wł.); wył. = okno domyślne na środku ekranu.</summary>
    public bool RememberWindow { get; set; } = true;
    /// <summary>Magnes krawędzi okien w obszarze roboczym [px] (0 = wył.).</summary>
    public int SnapPx { get; set; } = DefaultSnapPx;
    public const int DefaultSnapPx = 8, MaxSnapPx = 40;
    /// <summary>Pasek Snap Layouts przy przeciąganiu okna do górnej krawędzi (domyślnie wł.).</summary>
    public bool SnapLayoutsBar { get; set; } = true;
    /// <summary>Domyślna prowizja (USD za kontrakt i stronę) i poślizg [ticki] w oknie nowej sesji.</summary>
    public double DefaultCommission { get; set; }
    public int DefaultSlippageTicks { get; set; }
    /// <summary>Okienko potwierdzenia przed zleceniem z DOM / Trade panelu / menu wykresu (domyślnie wył.).</summary>
    public bool ConfirmOrders { get; set; }
    /// <summary>Menu PPM wykresu „Hide marks on bars”: strzałki wejść / wyjść trade'ów ukryte na wszystkich wykresach.</summary>
    public bool HideTradeMarks { get; set; }

    /// <summary>Pasek rysowania odpięty od lewej krawędzi (pływa nad wykresami), położenie jako ułamek wolnego miejsca (null = lewy górny róg) i orientacja.</summary>
    public bool DrawBarFloating { get; set; }
    public double? DrawBarX { get; set; }
    public double? DrawBarY { get; set; }
    public bool DrawBarHorizontal { get; set; }

    /// <summary>Wartości spoza zakresu (ręcznie poprawiony plik) wracają do granic.</summary>
    public void Normalize()
    {
        SnapPx = Math.Clamp(SnapPx, 0, MaxSnapPx);
        if (JumpTargets is not null) { JumpTargets = JumpTargets.Where(t => t is not null).Take(JumpTarget.MaxTargets).ToList(); foreach (var t in JumpTargets) t.Normalize(); }
        DefaultSlippageTicks = Math.Clamp(DefaultSlippageTicks, 0, 100);
        if (double.IsNaN(DefaultCommission) || DefaultCommission < 0) DefaultCommission = 0;
        if (DrawBarX is { } x) DrawBarX = double.IsFinite(x) ? Math.Clamp(x, 0, 1) : null;
        if (DrawBarY is { } y) DrawBarY = double.IsFinite(y) ? Math.Clamp(y, 0, 1) : null;
    }
}
