using VdReplay.Core.Charting;

namespace VdReplay.Core.OrderFlow;

/// <summary>Step profile: okres liczony co N jednostek czasu (Period) albo jeden profil na sesję (Session).</summary>
public enum StepMode { Period, Session }

/// <summary>Sesja profilu sesyjnego: ETH = cały dzień handlowy, RTH = godziny instrumentu (jak przełącznik RTH wykresu), Custom = własne HH:mm w czasie polskim.</summary>
public enum StepSession { Eth, Rth, Custom }

/// <summary>
/// Okna sesji Step profile. Godziny RTH bierze z <see cref="Instrument"/> (te same, co przełącznik RTH wykresu: <see cref="CandleLocator"/>),
/// dzień handlowy ETH jest ten sam co świeca 1D (od 18:00 NY dnia poprzedniego). Strefy zawsze z DST: NY dla ETH/RTH, strefa wykresu (MarketTime.Display) dla Custom.
/// </summary>
public static class VaSessions
{
    /// <summary>Koniec sesji ETH w czasie NY (godzina przerwy technicznej; dzień handlowy zaczyna się o 18:00).</summary>
    public static readonly TimeSpan EthOpenPrev = TimeSpan.FromHours(18), EthClose = TimeSpan.FromHours(17);

    private static long ToSec(TimeZoneInfo tz, DateTime localWall)
    {
        var w = DateTime.SpecifyKind(localWall, DateTimeKind.Unspecified);
        return (long)(w - MarketTime.Epoch).TotalSeconds - (long)tz.GetUtcOffset(w).TotalSeconds;
    }

    /// <summary>Okna [From, To) sesji zachodzące na zakres [<paramref name="visFrom"/>, <paramref name="visTo"/>), rosnąco.</summary>
    public static List<(long From, long To)> Windows(StepSession session, Instrument inst, int customFromMin, int customToMin, long visFrom, long visTo)
    {
        var res = new List<(long, long)>();
        var tz = session == StepSession.Custom ? MarketTime.Display : MarketTime.NewYork;
        var d0 = (session == StepSession.Custom ? MarketTime.ToDisplay(visFrom) : MarketTime.ToNewYork(visFrom)).Date.AddDays(-1);
        var d1 = (session == StepSession.Custom ? MarketTime.ToDisplay(visTo) : MarketTime.ToNewYork(visTo)).Date.AddDays(1);
        for (var d = d0; d <= d1 && res.Count < 400; d = d.AddDays(1))
        {
            long a, b;
            switch (session)
            {
                case StepSession.Eth:
                    if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;   // dzień handlowy o dacie końca sob/nie nie istnieje
                    a = ToSec(tz, d.AddDays(-1) + EthOpenPrev); b = ToSec(tz, d + EthClose); break;
                case StepSession.Rth:
                    if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
                    a = ToSec(tz, d + inst.RthOpen); b = ToSec(tz, d + inst.RthClose); break;
                default:
                    a = ToSec(tz, d.AddMinutes(customFromMin));
                    b = ToSec(tz, (customToMin > customFromMin ? d : d.AddDays(1)).AddMinutes(customToMin)); break;
            }
            if (b > visFrom && a < visTo) res.Add((a, b));
        }
        return res;
    }

    /// <summary>
    /// Początek bieżącej sesji dla czasu <paramref name="sec"/> (czas ostatniej świecy): w godzinach RTH instrumentu = otwarcie RTH tego dnia,
    /// poza nimi = zamknięcie RTH (sesja nocna/ETH, po weekendzie liczona od piątkowego zamknięcia). Strefa NY z DST.
    /// </summary>
    public static long CurrentSessionStart(Instrument inst, long sec)
    {
        var d = MarketTime.ToNewYork(sec).Date;
        if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
        {
            var open = ToSec(MarketTime.NewYork, d + inst.RthOpen);
            var close = ToSec(MarketTime.NewYork, d + inst.RthClose);
            if (sec >= open && sec < close) return open;
            if (sec >= close) return close;
            d = d.AddDays(-1);
        }
        while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(-1);
        return ToSec(MarketTime.NewYork, d + inst.RthClose);
    }

    /// <summary>Czy chwila <paramref name="sec"/> (UTC, sekundy) jest w godzinach RTH instrumentu (te same okna co <see cref="Windows"/>); poza nimi to ETH.</summary>
    public static bool InRth(Instrument inst, long sec) => Windows(StepSession.Rth, inst, 0, 0, sec, sec + 1).Count > 0;

    public static string Hhmm(int minutes) => $"{Math.Clamp(minutes, 0, 1439) / 60:00}:{Math.Clamp(minutes, 0, 1439) % 60:00}";

    /// <summary>Parsuje „HH:mm” (też „H:mm”, „HHmm”); false = zły zapis.</summary>
    public static bool TryParseHhmm(string? text, out int minutes)
    {
        minutes = 0;
        var t = (text ?? "").Trim().Replace('.', ':');
        if (t.Length == 4 && !t.Contains(':')) t = t[..2] + ":" + t[2..];
        var p = t.Split(':');
        if (p.Length != 2 || !int.TryParse(p[0], out var h) || !int.TryParse(p[1], out var m) || h is < 0 or > 23 || m is < 0 or > 59) return false;
        minutes = h * 60 + m; return true;
    }

    public static string Label(StepSession s, int fromMin, int toMin) =>
        s switch { StepSession.Eth => "ETH", StepSession.Rth => "RTH", _ => $"{Hhmm(fromMin)}–{Hhmm(toMin)} {MarketTime.DisplayLabel}" };
}
