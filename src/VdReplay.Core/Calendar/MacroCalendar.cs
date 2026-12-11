using System.Globalization;
using System.Text.Json;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Calendar;

/// <summary>Zdarzenie kalendarza makro (format vd-replay-calendar/1). Ważność: -1 niska, 0 średnia, 1 wysoka.</summary>
public sealed class MacroEvent
{
    public string Id { get; init; } = "";
    public long UtcSec { get; init; }
    public string Title { get; init; } = "";
    public string Period { get; init; } = "";
    public int Importance { get; init; }
    public double? Actual { get; init; }
    public double? Forecast { get; init; }
    public double? Previous { get; init; }
    public string? Unit { get; init; }
    public string? Scale { get; init; }
    public string Category { get; init; } = "";

    /// <summary>Actual widoczny dopiero od chwili publikacji (czas replaya ≥ czas zdarzenia) — zero przecieku przyszłości.</summary>
    public double? ActualAt(long nowSec) => nowSec >= UtcSec ? Actual : null;

    /// <summary>Wartość z jednostką i skalą: „3.2%”, „256K”, „$6.741T”, „65Bcf”; brak = „—”.</summary>
    public string Format(double? v) => FormatValue(v, Unit, Scale);

    public static string FormatValue(double? v, string? unit, string? scale)
    {
        if (v is not { } x) return "—";
        var num = Math.Abs(x).ToString("0.###", CultureInfo.InvariantCulture);
        var sign = x < 0 ? "-" : "";
        return unit == "$" ? sign + "$" + num + scale : sign + num + scale + unit;
    }
}

/// <summary>
/// Historyczny kalendarz makro USA z <c>%APPDATA%/VdReplay/calendar/us-calendar.json</c> (generator tools/eksport_kalendarza.py).
/// Zdarzenia posortowane po czasie; zapytania o dzień PL, zakres i najbliższe nadchodzące.
/// </summary>
public sealed class MacroCalendar
{
    public const string Format = "vd-replay-calendar/1";
    private readonly MacroEvent[] _events;
    private readonly long[] _times;

    public MacroCalendar(IEnumerable<MacroEvent> events)
    {
        _events = events.OrderBy(e => e.UtcSec).ThenByDescending(e => e.Importance).ToArray();
        _times = _events.Select(e => e.UtcSec).ToArray();
    }

    public IReadOnlyList<MacroEvent> Events => _events;

    public static string DefaultPath(string dataDir) => Path.Combine(dataDir, "calendar", "us-calendar.json");

    /// <summary>Wczytuje plik; brak pliku albo zły format = null (panel pokazuje komunikat).</summary>
    public static MacroCalendar? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = File.OpenRead(path);
            using var doc = JsonDocument.Parse(fs);
            var root = doc.RootElement;
            if (!root.TryGetProperty("format", out var f) || f.GetString() != Format || !root.TryGetProperty("events", out var evs)) return null;
            var list = new List<MacroEvent>(evs.GetArrayLength());
            foreach (var e in evs.EnumerateArray())
            {
                if (!DateTime.TryParse(Str(e, "utc"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)) continue;
                list.Add(new MacroEvent
                {
                    Id = Str(e, "id") ?? "", UtcSec = (long)(utc - MarketTime.Epoch).TotalSeconds, Title = Str(e, "title") ?? "", Period = Str(e, "period") ?? "",
                    Importance = e.TryGetProperty("importance", out var im) && im.ValueKind == JsonValueKind.Number ? im.GetInt32() : -1,
                    Actual = Num(e, "actual"), Forecast = Num(e, "forecast"), Previous = Num(e, "previous"),
                    Unit = Str(e, "unit"), Scale = Str(e, "scale"), Category = Str(e, "category") ?? "",
                });
            }
            return new MacroCalendar(list);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or FormatException) { return null; }
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static double? Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private int Lower(long sec) { var i = Array.BinarySearch(_times, sec); if (i < 0) return ~i; while (i > 0 && _times[i - 1] == sec) i--; return i; }

    /// <summary>Zdarzenia z [fromSec, toSec) o ważności ≥ <paramref name="minImportance"/>.</summary>
    public IEnumerable<MacroEvent> Range(long fromSec, long toSec, int minImportance)
    {
        for (var i = Lower(fromSec); i < _events.Length && _events[i].UtcSec < toSec; i++)
            if (_events[i].Importance >= minImportance) yield return _events[i];
    }

    /// <summary>Zdarzenia dnia kalendarzowego w Polsce.</summary>
    public IEnumerable<MacroEvent> DayPl(DateOnly day, int minImportance)
    {
        var (a, b) = DayBoundsPl(day);
        return Range(a, b, minImportance);
    }

    public static (long From, long To) DayBoundsPl(DateOnly day)
    {
        long At(DateOnly d) { var local = d.ToDateTime(TimeOnly.MinValue); return (long)(TimeZoneInfo.ConvertTimeToUtc(local, MarketTime.Display) - MarketTime.Epoch).TotalSeconds; }
        return (At(day), At(day.AddDays(1)));
    }

    /// <summary>Najbliższe zdarzenie o czasie &gt; <paramref name="nowSec"/> (jeszcze nieopublikowane).</summary>
    public MacroEvent? Next(long nowSec, int minImportance)
    {
        for (var i = Lower(nowSec + 1); i < _events.Length; i++) if (_events[i].Importance >= minImportance) return _events[i];
        return null;
    }

    /// <summary>Dzień najbliższego zdarzenia przed / po dniu <paramref name="day"/> (przewijanie listy po dniach z danymi).</summary>
    public DateOnly? NeighbourDay(DateOnly day, int dir, int minImportance)
    {
        var (a, b) = DayBoundsPl(day);
        if (dir > 0) { for (var i = Lower(b); i < _events.Length; i++) if (_events[i].Importance >= minImportance) return DayPlOf(_events[i].UtcSec); }
        else { for (var i = Lower(a) - 1; i >= 0; i--) if (_events[i].Importance >= minImportance) return DayPlOf(_events[i].UtcSec); }
        return null;
    }

    public static DateOnly DayPlOf(long sec) => DateOnly.FromDateTime(MarketTime.ToDisplay(sec));
}
