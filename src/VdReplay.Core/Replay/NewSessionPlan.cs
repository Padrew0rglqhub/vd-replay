using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using VdReplay.Core.Charting;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.Core.Replay;

/// <summary>Skąd startuje replay w wybranym dniu handlowym (okno Nowa sesja → „Start from”).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StartFrom>))]
public enum StartFrom { RthOpen, EthOpen, Exact }

/// <summary>Rodzaj sesji: zwykły backtest albo challenge prop firmy (prop-sim e7c od pierwszej chwili).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SessionKind>))]
public enum SessionKind { Backtesting, PropFirm }

/// <summary>
/// Liczenie startu i końca nowej sesji (czas NY, DST z bazy stref) i losowy start. Dzień handlowy jak w <see cref="SessionDays"/>:
/// zaczyna się 18:00 NY dnia poprzedniego, kończy 17:00 NY.
/// </summary>
public static class NewSessionPlan
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly TimeOnly EthOpen = new(18, 0), DayClose = new(17, 0);

    /// <summary>Losowy start nie trafia w ostatnie dni danych — zostaje coś do grania.</summary>
    public const int RandomKeepDays = 5;

    /// <summary>
    /// Start sesji (µs epoch UTC) w dniu handlowym <paramref name="day"/>:
    /// RTH open = otwarcie RTH instrumentu (NQ/ES 09:30, MGC 08:20 NY); ETH open = 18:00 NY dnia poprzedniego;
    /// Exact = podana godzina NY — od 18:00 wzwyż należy jeszcze do wieczoru dnia poprzedniego (tak jak sam dzień handlowy).
    /// </summary>
    public static long StartUs(DateOnly day, StartFrom from, TimeOnly exact, Instrument inst) => from switch
    {
        StartFrom.EthOpen => SessionDays.StartUs(day),
        StartFrom.RthOpen => NyUs(day, TimeOnly.FromTimeSpan(inst.RthOpen)),
        _ => exact >= EthOpen ? NyUs(day.AddDays(-1), exact) : NyUs(day, exact),
    };

    /// <summary>Koniec sesji „Custom”: koniec dnia handlowego <paramref name="day"/> (17:00 NY).</summary>
    public static long EndUs(DateOnly day) => NyUs(day, DayClose);

    /// <summary>Chwila NY (data + godzina) → µs epoch UTC.</summary>
    public static long NyUs(DateOnly date, TimeOnly time) =>
        MarketTime.FromZone(DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified), MarketTime.NewYork) * 1_000_000L;

    /// <summary>Losowy dzień z dostępnych, bez ostatnich <see cref="RandomKeepDays"/> (gdy jest z czego wybierać).</summary>
    public static DateOnly? RandomDay(SortedSet<DateOnly> days, Random rnd)
    {
        if (days.Count == 0) return null;
        var list = days.ToList();
        var n = list.Count > RandomKeepDays * 2 ? list.Count - RandomKeepDays : list.Count;
        return list[rnd.Next(n)];
    }

    /// <summary>Nazwa domyślna: w blind mode bez daty („NQ blind #3”), inaczej „NQ 2026-08-03”.</summary>
    public static string DefaultName(string symbol, DateOnly? day, bool blind, int blindNo) =>
        blind ? $"{symbol} blind #{blindNo}" : day is { } d ? $"{symbol} {d.ToString("yyyy-MM-dd", Inv)}" : symbol;

    /// <summary>Tagi z pola tekstowego: po przecinku, bez pustych i powtórzeń (wielkość liter bez znaczenia).</summary>
    public static List<string> ParseTags(string text) =>
        text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 0).DistinctBy(t => t.ToUpperInvariant()).ToList();
}

/// <summary>Preset okna Nowa sesja: wszystko poza nazwą i datami (te są inne w każdej sesji).</summary>
public sealed class SessionPreset
{
    public string Name { get; set; } = "";
    public SessionKind Kind { get; set; }
    public double Balance { get; set; } = 50_000;
    public List<string> Tags { get; set; } = [];
    public string Symbol { get; set; } = "MNQ";
    public StartFrom StartFrom { get; set; } = StartFrom.RthOpen;
    /// <summary>Godzina NY dla „Exact time” (HH:mm).</summary>
    public string ExactTime { get; set; } = "09:30";
    public string? Workspace { get; set; }
    public bool Blind { get; set; }
    public bool RandomStart { get; set; }
    public double Commission { get; set; }
    public int SlippageTicks { get; set; }
    public PropRules? Prop { get; set; }
}

/// <summary>Presety okna Nowa sesja: jeden plik &lt;data&gt;/session-presets.json (lista). Zepsuty plik = pusta lista, bez wyjątku.</summary>
public sealed class SessionPresets(string dataDir)
{
    public const string FileName = "session-presets.json";
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Path { get; } = System.IO.Path.Combine(dataDir, FileName);

    public List<SessionPreset> List()
    {
        try
        {
            if (!File.Exists(Path)) return [];
            var l = JsonSerializer.Deserialize<List<SessionPreset>>(File.ReadAllText(Path), Json) ?? [];
            return l.Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name)).ToList();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return []; }
    }

    /// <summary>Zapis presetu; ta sama nazwa (bez względu na wielkość liter) = nadpisanie.</summary>
    public void Save(SessionPreset p)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) throw new ArgumentException("Preset name is empty");
        p.Name = p.Name.Trim();
        var l = List();
        var i = l.FindIndex(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) l[i] = p; else l.Add(p);
        Write(l);
    }

    public bool Delete(string name)
    {
        var l = List();
        if (l.RemoveAll(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) == 0) return false;
        Write(l);
        return true;
    }

    private void Write(List<SessionPreset> l)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(l, Json));
        File.Move(tmp, Path, overwrite: true);
    }
}
