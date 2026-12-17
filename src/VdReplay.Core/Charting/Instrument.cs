namespace VdReplay.Core.Charting;

/// <summary>Rodzaj danych ticków: transakcje z agresorem (CME) albo kwotowania bid/ask bez agresora (CFD/FX, Dukascopy).</summary>
public enum TickDataKind { Trades, Quotes }

/// <summary>
/// Instrument wykresu. UiName = nazwa w interfejsie (MNQ/ES/MGC), DataName = katalog archiwum (MNQ/ES/MGC).
/// RTH w czasie nowojorskim; TickSize = krok ceny (tick); PointValue = $ za punkt kontraktu (MNQ 2, ES 50, MGC 10); RollThreshold = próg skoku (pkt) rozdzielania dwóch kontraktów w pliku dnia (tylko ES).
/// Instrumenty usera (e7f, <c>&lt;data&gt;/instruments/*.json</c>): <see cref="TicksDir"/> = własny folder plików dnia, <see cref="DataKind"/> = trades/quotes.
/// </summary>
public sealed record Instrument(string UiName, string DataName, TimeSpan RthOpen, TimeSpan RthClose, double? RollThreshold = null, string? LegacyM1 = null, double TickSize = 0.25, double PointValue = 20)
{
    /// <summary>Wartość jednego ticka w $ dla kontraktu pełnego (NQ $5, ES $12,50, MGC $1) — Price targets liczy z niej ryzyko.</summary>
    public double TickValue => TickSize * PointValue;

    /// <summary>Rodzaj danych: <see cref="TickDataKind.Quotes"/> = bez agresora — footprint, delta, CVD i power trades nie mają uczciwych danych (wyłączone z adnotacją).</summary>
    public TickDataKind DataKind { get; init; } = TickDataKind.Trades;
    /// <summary>Folder plików dnia (pełna ścieżka); null = &lt;archiwum&gt;/tiki/&lt;DataName&gt; (instrumenty wbudowane).</summary>
    public string? TicksDir { get; init; }
    /// <summary>Waluta wartości punktu (tylko opis; konto SIM liczy w tej samej jednostce).</summary>
    public string Currency { get; init; } = "USD";
    /// <summary>Prowizja domyślna za kontrakt i stronę (instrument usera).</summary>
    public double Commission { get; init; }
    /// <summary>Instrument z pliku JSON usera (nie wbudowany).</summary>
    public bool IsUser { get; init; }
    /// <summary>Opis w listach (np. „Gold spot (Dukascopy)”).</summary>
    public string? Description { get; init; }

    /// <summary>Są transakcje z agresorem (footprint/delta mają sens).</summary>
    public bool HasTradeData => DataKind == TickDataKind.Trades;

    /// <summary>Folder plików ticków dnia tego instrumentu.</summary>
    public string TickDir(string archiveRoot) => TicksDir ?? Path.Combine(archiveRoot, "tiki", DataName);

    public static readonly Instrument Nq = new("MNQ", "MNQ", new(9, 30, 0), new(16, 0, 0), LegacyM1: "parquet/MNQ/M1.parquet", PointValue: 2);
    public static readonly Instrument Es = new("ES", "ES", new(9, 30, 0), new(16, 0, 0), RollThreshold: 30.0, PointValue: 50);
    public static readonly Instrument Mgc = new("MGC", "MGC", new(8, 20, 0), new(13, 30, 0), TickSize: 0.1, PointValue: 10);

    /// <summary>Instrumenty wbudowane (archiwum CME Kacpra) — na liście TYLKO, gdy archiwum ma ich dane (<see cref="SetBuiltinWithData"/>) i user nie ma własnego o tej nazwie.</summary>
    public static IReadOnlyList<Instrument> Builtin { get; } = [Nq, Es, Mgc];

    private static volatile Instrument[] _builtinWithData = [Nq, Es, Mgc];
    private static volatile Instrument[] _user = [];
    private static volatile Instrument[] _all = [Nq, Es, Mgc];

    /// <summary>Wszystkie instrumenty: wbudowane z danymi, potem usera (kolejność plików JSON).</summary>
    public static IReadOnlyList<Instrument> All => _all;
    /// <summary>Instrumenty usera (z <c>&lt;data&gt;/instruments</c>).</summary>
    public static IReadOnlyList<Instrument> User => _user;

    /// <summary>Wbudowany instrument widoczny na liście (ma dane w archiwum i nie przykrywa go instrument usera).</summary>
    public static bool IsVisibleBuiltin(Instrument i) => !i.IsUser && _all.Contains(i);

    /// <summary>Które wbudowane mają dane w archiwum (start apki). Bez danych = schowane: czysty user nie widzi pustego MNQ.</summary>
    public static void SetBuiltinWithData(IEnumerable<Instrument> withData)
    {
        _builtinWithData = Builtin.Where(withData.Contains).ToArray();
        SetUser(_user);
    }

    /// <summary>Podmienia listę instrumentów usera (wczytanie katalogu, dodanie przez Get data / MCP). Własny instrument usera wygrywa z wbudowanym o tej nazwie. Zdarzenie <see cref="Changed"/> po zmianie.</summary>
    public static void SetUser(IEnumerable<Instrument> user)
    {
        var u = user.DistinctBy(i => i.UiName.ToUpperInvariant()).ToArray();
        _user = u;
        _all = [.. _builtinWithData.Where(b => u.All(i => !Clash(b, i))), .. u];
        Changed?.Invoke();
    }

    /// <summary>Lista instrumentów się zmieniła (nowy instrument usera).</summary>
    public static event Action? Changed;

    private static bool Clash(Instrument a, Instrument b) =>
        string.Equals(a.UiName, b.UiName, StringComparison.OrdinalIgnoreCase) || string.Equals(a.DataName, b.DataName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Stara nazwa wbudowanego instrumentu Nasdaq (zapisy sprzed zmiany na MNQ); wczytuje się jako <see cref="Nq"/>, o ile nikt nie ma własnego instrumentu „NQ”.</summary>
    public const string LegacyNqName = "NQ";

    /// <summary>Instrument po nazwie; nieznany = pierwszy z listy (awaryjnie MNQ, gdy lista pusta).</summary>
    public static Instrument ByUiName(string? name) => Find(name) ?? (_all.Length > 0 ? _all[0] : Nq);

    /// <summary>Instrument po nazwie UI albo null. Stare „NQ” = MNQ, ale dopiero PO sprawdzeniu wszystkich instrumentów (własny „NQ” usera wygrywa z aliasem).</summary>
    public static Instrument? Find(string? name) =>
        All.FirstOrDefault(i => string.Equals(i.UiName, name, StringComparison.OrdinalIgnoreCase))
        ?? (string.Equals(name?.Trim(), LegacyNqName, StringComparison.OrdinalIgnoreCase) && _all.Contains(Nq) ? Nq : null);

    /// <summary>Nazwa kanoniczna zapisu: „NQ” → „MNQ” (gdy nie ma własnego „NQ”); inne bez zmian.</summary>
    public static string Canonical(string? name) => Find(name)?.UiName ?? name ?? "";
}
