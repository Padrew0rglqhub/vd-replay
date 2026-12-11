using System.Globalization;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Replay;

/// <summary>Czas strefy wykresu (<see cref="MarketTime.Display"/>, dawniej zawsze PL): wpisywanie daty/godziny startu i skoku oraz wyświetlanie czasu replaya.</summary>
public static class PlTime
{
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "d.M.yyyy", "dd.MM.yyyy", "yyyy/MM/dd"];
    private static readonly string[] TimeFormats = ["H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss", "H.mm"];

    /// <summary>Parsuje datę (RRRR-MM-DD lub DD.MM.RRRR) i godzinę (GG:MM[:SS]) w czasie polskim na µs epoch UTC.</summary>
    public static bool TryParse(string? date, string? time, out long utcUs, out string error)
    {
        utcUs = 0; error = "";
        if (!DateTime.TryParseExact((date ?? "").Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        { error = "Date: use YYYY-MM-DD"; return false; }
        if (!DateTime.TryParseExact((time ?? "").Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
        { error = "Time: use HH:MM"; return false; }
        var local = DateTime.SpecifyKind(d.Date + t.TimeOfDay, DateTimeKind.Unspecified);
        if (MarketTime.Display.IsInvalidTime(local)) { error = "That time does not exist (clock change)"; return false; }
        var off = MarketTime.Display.IsAmbiguousTime(local) ? MarketTime.Display.GetAmbiguousTimeOffsets(local).Min() : MarketTime.Display.GetUtcOffset(local);
        utcUs = ((local - off) - MarketTime.Epoch).Ticks / 10;
        return true;
    }

    public static DateTime ToLocal(long us) => MarketTime.ToDisplay(Math.DivRem(us, 1_000_000L, out var r) - (r < 0 ? 1 : 0));

    /// <summary>„Wed 12.08.2026 15:03:27” — dzień tygodnia po angielsku (jak reszta interfejsu), czas polski.</summary>
    public static string Format(long us) => ToLocal(us).ToString("ddd dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    public static (string Date, string Time) Split(long us)
    {
        var l = ToLocal(us);
        return (l.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), l.ToString("HH:mm", CultureInfo.InvariantCulture));
    }
}
