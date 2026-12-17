using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace VdReplay.Core.Charting;

/// <summary>
/// Plik JSON instrumentu usera (<c>&lt;data&gt;/instruments/&lt;name&gt;.json</c>) — opis pól w <c>docs/DATA-FORMAT.md</c>.
/// Czas sesji „HH:mm” w strefie <see cref="SessionTimeZone"/>; <see cref="AllDay"/> = sesja całodobowa (FX, krypto).
/// </summary>
public sealed class InstrumentDef
{
    /// <summary>Nazwa w interfejsie i w plikach (litery, cyfry, . _ -; do 16 znaków).</summary>
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>Folder plików dnia: względny do &lt;data&gt; albo pełna ścieżka; pusty = <c>tiki/&lt;name&gt;</c>.</summary>
    public string? DataDir { get; set; }
    public double TickSize { get; set; }
    /// <summary>Wartość ruchu ceny o 1,0 dla jednego kontraktu / lota (w <see cref="Currency"/>).</summary>
    public double PointValue { get; set; }
    public string Currency { get; set; } = "USD";
    public string RthOpen { get; set; } = "09:30";
    public string RthClose { get; set; } = "16:00";
    public string SessionTimeZone { get; set; } = "America/New_York";
    public bool AllDay { get; set; }
    /// <summary>Prowizja za kontrakt i stronę.</summary>
    public double Commission { get; set; }
    /// <summary>"trades" (z agresorem K/S) albo "quotes" (bid/ask, bez agresora); brak = trades (import: wg kolumny agresora).</summary>
    public string? DataKind { get; set; }
    /// <summary>Skąd dane (informacyjnie), np. "dukascopy:XAUUSD".</summary>
    public string? Source { get; set; }
}

/// <summary>Instrumenty usera: odczyt, walidacja i zapis plików JSON w <c>&lt;data&gt;/instruments</c>.</summary>
public static partial class InstrumentCatalog
{
    public const string Folder = "instruments";
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,15}$")]
    private static partial Regex NameRx();

    /// <summary>Gotowe ustawienia znanych kontraktów CME — podstawiane przy imporcie folderu/pliku o tej nazwie (nazwy NIE są zastrzeżone).</summary>
    private static readonly (string Name, string Desc, double Tick, double Pv, string Open, string Close)[] PresetList =
    [
        ("MNQ", "Micro E-mini Nasdaq-100 (CME)", 0.25, 2, "09:30", "16:00"),
        ("NQ", "E-mini Nasdaq-100 (CME)", 0.25, 20, "09:30", "16:00"),
        ("MES", "Micro E-mini S&P 500 (CME)", 0.25, 5, "09:30", "16:00"),
        ("ES", "E-mini S&P 500 (CME)", 0.25, 50, "09:30", "16:00"),
        ("MGC", "Micro Gold (COMEX)", 0.1, 10, "08:20", "13:30"),
        ("GC", "Gold (COMEX)", 0.1, 100, "08:20", "13:30"),
    ];

    /// <summary>Nazwy z gotowymi ustawieniami.</summary>
    public static IEnumerable<string> PresetNames => PresetList.Select(p => p.Name);

    /// <summary>Nowa definicja z gotowymi ustawieniami dla znanej nazwy (MNQ, NQ, MES, ES, MGC, GC) albo null.</summary>
    public static InstrumentDef? Preset(string? name)
    {
        foreach (var p in PresetList)
            if (string.Equals(p.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase))
                return new InstrumentDef { Name = p.Name, Description = p.Desc, TickSize = p.Tick, PointValue = p.Pv, RthOpen = p.Open, RthClose = p.Close, SessionTimeZone = "America/New_York" };
        return null;
    }

    public static string Dir(string dataDir) => Path.Combine(dataDir, Folder);

    /// <summary>Wczytuje wszystkie pliki katalogu; złe pliki trafiają do <paramref name="errors"/> (bez wyjątku). Brak katalogu = pusta lista.</summary>
    public static List<Instrument> Load(string dataDir, List<string>? errors = null)
    {
        var res = new List<Instrument>();
        var dir = Dir(dataDir);
        if (!Directory.Exists(dir)) return res;
        foreach (var f in Directory.EnumerateFiles(dir, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var def = JsonSerializer.Deserialize<InstrumentDef>(File.ReadAllText(f), Json) ?? throw new InvalidDataException("empty file");
                var err = Validate(def);
                if (err is not null) { errors?.Add($"{Path.GetFileName(f)}: {err}"); continue; }
                if (res.Any(i => string.Equals(i.UiName, def.Name, StringComparison.OrdinalIgnoreCase))) { errors?.Add($"{Path.GetFileName(f)}: duplicate name '{def.Name}'"); continue; }
                res.Add(ToInstrument(def, dataDir));
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                errors?.Add($"{Path.GetFileName(f)}: {ex.Message}");
            }
        }
        return res;
    }

    /// <summary>Wczytuje katalog i podmienia instrumenty usera w <see cref="Instrument.All"/>.</summary>
    public static List<string> LoadAndRegister(string dataDir)
    {
        var errors = new List<string>();
        Instrument.SetUser(Load(dataDir, errors));
        return errors;
    }

    /// <summary>Waliduje i zapisuje plik instrumentu (nadpisuje plik o tej samej nazwie), potem przeładowuje listę. Zwraca błąd albo null.</summary>
    public static string? Save(string dataDir, InstrumentDef def)
    {
        var err = Validate(def);
        if (err is not null) return err;
        // wbudowany z danymi w archiwum (MNQ/ES/MGC u Kacpra) — własny o tej nazwie by go przykrył pustym folderem
        if (Instrument.Builtin.Any(b => Instrument.IsVisibleBuiltin(b) && (string.Equals(b.UiName, def.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(b.DataName, def.Name, StringComparison.OrdinalIgnoreCase))))
            return $"name: '{def.Name}' is a built-in instrument with data in your archive";
        Directory.CreateDirectory(Dir(dataDir));
        var path = Path.Combine(Dir(dataDir), def.Name + ".json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(def, Json));
        File.Move(tmp, path, overwrite: true);
        LoadAndRegister(dataDir);
        return null;
    }

    /// <summary>Plik JSON instrumentu o tej nazwie (null = brak).</summary>
    public static InstrumentDef? Read(string dataDir, string name)
    {
        var path = Path.Combine(Dir(dataDir), name + ".json");
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<InstrumentDef>(File.ReadAllText(path), Json); }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    /// <summary>Czytelny błąd walidacji albo null.</summary>
    public static string? Validate(InstrumentDef d)
    {
        if (string.IsNullOrWhiteSpace(d.Name) || !NameRx().IsMatch(d.Name)) return "name: 1-16 characters, letters, digits, '.', '_' or '-'";
        if (!(d.TickSize > 0) || double.IsInfinity(d.TickSize)) return "tickSize must be > 0";
        if (!(d.PointValue > 0) || double.IsInfinity(d.PointValue)) return "pointValue must be > 0";
        if (d.Commission < 0 || double.IsNaN(d.Commission)) return "commission must be >= 0";
        if (ParseKind(d.DataKind ?? "trades") is null) return "dataKind must be 'trades' or 'quotes'";
        if (!d.AllDay)
        {
            if (ParseTime(d.RthOpen) is not { } o) return "rthOpen must be HH:mm";
            if (ParseTime(d.RthClose) is not { } c) return "rthClose must be HH:mm";
            if (FindZone(d.SessionTimeZone) is null) return $"sessionTimeZone: unknown zone '{d.SessionTimeZone}'";
            if (o == c) return "rthOpen and rthClose must differ";
        }
        if (string.IsNullOrWhiteSpace(d.Currency) || d.Currency.Length > 8) return "currency: 1-8 characters";
        return null;
    }

    public static TickDataKind? ParseKind(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "trades" or "trade" => TickDataKind.Trades,
        "quotes" or "quote" => TickDataKind.Quotes,
        _ => null,
    };

    public static TimeSpan? ParseTime(string? s) =>
        TimeSpan.TryParseExact(s?.Trim(), [@"hh\:mm", @"h\:mm", @"hh\:mm\:ss"], CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1) ? t : null;

    public static TimeZoneInfo? FindZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    /// <summary>
    /// Definicja → instrument apki. Zegar sesji apki chodzi w czasie Nowego Jorku: godziny w innej strefie przeliczane są przesunięciem z połowy stycznia
    /// (w tygodniach, gdy USA i strefa sesji zmieniają czas w różne dni, sesja jest przesunięta o godzinę). Sesja przez północ NY = całodobowa.
    /// </summary>
    public static Instrument ToInstrument(InstrumentDef d, string dataDir)
    {
        TimeSpan open = TimeSpan.Zero, close = TimeSpan.FromDays(1);
        if (!d.AllDay)
        {
            var o = ParseTime(d.RthOpen)!.Value; var c = ParseTime(d.RthClose)!.Value;
            var zone = FindZone(d.SessionTimeZone)!;
            var shift = NyOffset() - zone.GetUtcOffset(new DateTime(2026, 1, 15, 12, 0, 0));
            open = Wrap(o + shift); close = Wrap(c + shift);
            if (close <= open) { open = TimeSpan.Zero; close = TimeSpan.FromDays(1); }
        }
        var dir = string.IsNullOrWhiteSpace(d.DataDir) ? Path.Combine(dataDir, "tiki", d.Name)
            : Path.IsPathRooted(d.DataDir) ? d.DataDir : Path.Combine(dataDir, d.DataDir);
        return new Instrument(d.Name, d.Name, open, close, TickSize: d.TickSize, PointValue: d.PointValue)
        {
            DataKind = ParseKind(d.DataKind ?? "trades")!.Value, TicksDir = Path.GetFullPath(dir), Currency = d.Currency.Trim(), Commission = d.Commission,
            IsUser = true, Description = d.Description,
        };
    }

    private static TimeSpan NyOffset() => MarketTime.NewYork.GetUtcOffset(new DateTime(2026, 1, 15, 12, 0, 0));
    private static TimeSpan Wrap(TimeSpan t) { var d = TimeSpan.FromDays(1); while (t < TimeSpan.Zero) t += d; while (t >= d) t -= d; return t; }
}
