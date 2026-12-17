namespace VdReplay.Core.Charting;

/// <summary>
/// Strefy: America/New_York (sesje, dzień handlowy — zawsze) i <see cref="Display"/> — strefa wykresu wybrana w zębatka „Chart time zone”
/// (oś czasu, etykiety, separatory, panele, AI, MCP; domyślnie strefa systemu Windows), zawsze z DST.
/// </summary>
public static class MarketTime
{
    public static readonly TimeZoneInfo NewYork = Find("America/New_York", "Eastern Standard Time");
    /// <summary>Stała strefa Warszawy (sesja „Warsaw” w separatorach, testy). Czas pokazywany userowi to <see cref="Display"/>.</summary>
    public static readonly TimeZoneInfo Warsaw = Find("Europe/Warsaw", "Central European Standard Time");

    private static TimeZoneInfo _display = TimeZoneInfo.Local;
    private static string? _displayId;

    /// <summary>Strefa wykresu (jedno źródło prawdy dla wszystkiego, co pokazuje czas userowi).</summary>
    public static TimeZoneInfo Display => _display;
    /// <summary>Id zapisane w ustawieniach (null = strefa systemu).</summary>
    public static string? DisplayId => _displayId;
    /// <summary>Strefa wykresu zmieniona — widoki przeliczają się na żywo.</summary>
    public static event Action? DisplayChanged;

    /// <summary>Ustawia strefę wykresu: null/pusty = strefa systemu; nieznane id = strefa systemu.</summary>
    public static void SetDisplay(string? id)
    {
        var tz = TryZone(id);
        var newId = tz is null ? null : id;
        tz ??= TimeZoneInfo.Local;
        if (newId == _displayId && tz.Id == _display.Id) return;
        _display = tz; _displayId = newId;
        DisplayChanged?.Invoke();
    }

    public static TimeZoneInfo? TryZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    /// <summary>Popularne strefy listy w zębatka (id IANA, nazwa w UI); null = strefa systemu.</summary>
    public static readonly (string? Id, string Name)[] Popular =
    [
        (null, "System"), ("Europe/Warsaw", "Warsaw / Prague"), ("Europe/London", "London"), ("America/New_York", "New York"),
        ("America/Chicago", "Chicago"), ("Asia/Tokyo", "Tokyo"), ("Australia/Sydney", "Sydney"), ("Etc/UTC", "UTC"),
    ];

    /// <summary>Strefy do list wyboru (id IANA, nazwa): popularne bez „System” + strefa <paramref name="current"/>, jeśli jej nie ma na liście (np. z ręcznie poprawionego pliku).</summary>
    public static (string Id, string Name)[] ZoneChoices(string? current)
    {
        var l = Popular.Where(p => p.Id is not null).Select(p => (p.Id!, p.Name)).ToList();
        if (!string.IsNullOrEmpty(current) && l.All(p => p.Item1 != current)) l.Add((current, current));
        return [.. l];
    }

    /// <summary>Krótki napis strefy do UI („Warsaw”, „New York”, „UTC”, „UTC+05:30”…).</summary>
    public static string LabelOf(TimeZoneInfo tz)
    {
        var iana = IanaOf(tz);
        if (iana is "Etc/UTC" or "UTC" or "Etc/GMT" or "Etc/UCT" or "Etc/Universal" || (tz.BaseUtcOffset == TimeSpan.Zero && !tz.SupportsDaylightSavingTime)) return "UTC";
        var slash = iana.LastIndexOf('/');
        if (slash > 0 && slash < iana.Length - 1 && !iana.StartsWith("Etc/", StringComparison.Ordinal)) return iana[(slash + 1)..].Replace('_', ' ');
        var o = tz.BaseUtcOffset;
        return "UTC" + (o < TimeSpan.Zero ? "-" : "+") + o.ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Id IANA strefy (strefa Windows → IANA dla regionu systemu, np. Central Europe + CZ = Europe/Prague).</summary>
    public static string IanaOf(TimeZoneInfo tz)
    {
        if (tz.HasIanaId) return tz.Id;
        string? region = null;
        try { region = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName; } catch (ArgumentException) { }
        if (region is not null && TimeZoneInfo.TryConvertWindowsIdToIanaId(tz.Id, region, out var r)) return r;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(tz.Id, out var i) ? i : tz.Id;
    }

    /// <summary>Krótki napis strefy wykresu.</summary>
    public static string DisplayLabel => LabelOf(_display);

    private static TimeZoneInfo Find(string iana, string windows)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(iana); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById(windows);
        }
    }

    public static readonly DateTime Epoch = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static DateTime ToUtc(long epochSeconds) => Epoch.AddSeconds(epochSeconds);

    /// <summary>Czas ścienny w Warszawie (Kind=Unspecified).</summary>
    public static DateTime ToWarsaw(long epochSeconds) => ToZone(epochSeconds, Warsaw);

    /// <summary>Czas ścienny w strefie wykresu (Kind=Unspecified).</summary>
    public static DateTime ToDisplay(long epochSeconds) => ToZone(epochSeconds, _display);

    public static DateTime ToZone(long epochSeconds, TimeZoneInfo tz)
    {
        var utc = ToUtc(epochSeconds);
        return DateTime.SpecifyKind(utc + tz.GetUtcOffset(utc), DateTimeKind.Unspecified);
    }

    /// <summary>Czas ścienny strefy → s epoch UTC; luka wiosenna = godzina później, godzina podwójna = wcześniejsza (letnia).</summary>
    public static long FromZone(DateTime local, TimeZoneInfo tz)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(local)) local = local.AddHours(1);
        var off = tz.IsAmbiguousTime(local) ? tz.GetAmbiguousTimeOffsets(local).Max() : tz.GetUtcOffset(local);
        return (long)((local - off) - Epoch).TotalSeconds;
    }

    public static DateTime ToNewYork(long epochSeconds)
    {
        var utc = ToUtc(epochSeconds);
        return DateTime.SpecifyKind(utc + NewYork.GetUtcOffset(utc), DateTimeKind.Unspecified);
    }

    /// <summary>Offset strefy w sekundach; kursor pamięta ostatnią godzinę UTC (zmiany offsetu wypadają na pełnych godzinach UTC).</summary>
    public struct OffsetCursor(TimeZoneInfo tz)
    {
        private long _hour = long.MinValue;
        private int _offset;

        public int At(long epochSeconds)
        {
            var h = M1Floor(epochSeconds, 3600);
            if (h != _hour)
            {
                _hour = h;
                _offset = (int)tz.GetUtcOffset(ToUtc(h * 3600)).TotalSeconds;
            }
            return _offset;
        }

        private static long M1Floor(long a, long b) { var q = a / b; return (a % b != 0 && a < 0) ? q - 1 : q; }
    }
}
