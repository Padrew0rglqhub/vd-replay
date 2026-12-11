using VdReplay.Core.Data;

namespace VdReplay.Core.Charting;

/// <summary>Wiersz watchlisty w czasie replaya: ostatnia cena i zmiana od otwarcia sesji (ETH, 18:00 Nowy Jork) — tylko z zamkniętych minut.</summary>
public readonly record struct WatchQuote(double Last, double Change, double ChangePct, long BarTime);

public static class WatchQuotes
{
    /// <summary>
    /// Notowanie w chwili <paramref name="tSec"/> (epoch s UTC): ostatnia minuta zakończona najpóźniej w T (zero przecieku przyszłości),
    /// zmiana od ceny otwarcia pierwszej minuty sesji ETH zawierającej T. null = brak danych do T.
    /// <paramref name="tSec"/> = null → ostatnia minuta w danych (poza sesją replaya).
    /// </summary>
    public static WatchQuote? At(M1Bar[] m1, long? tSec)
    {
        if (m1.Length == 0) return null;
        int idx;
        if (tSec is { } t)
        {
            // ostatni indeks z Time + 60 <= t
            int lo = 0, hi = m1.Length - 1; idx = -1;
            while (lo <= hi) { var mid = (lo + hi) >> 1; if (m1[mid].Time + 60 <= t) { idx = mid; lo = mid + 1; } else hi = mid - 1; }
            if (idx < 0) return null;
        }
        else idx = m1.Length - 1;
        var bar = m1[idx];
        var start = SessionStart(bar.Time);
        var first = idx;
        { int lo = 0, hi = idx; while (lo <= hi) { var mid = (lo + hi) >> 1; if (m1[mid].Time >= start) { first = mid; hi = mid - 1; } else lo = mid + 1; } }
        var open = m1[first].Open;
        var ch = bar.Close - open;
        return new WatchQuote(bar.Close, ch, open == 0 ? 0 : ch / open * 100, bar.Time);
    }

    /// <summary>Początek sesji ETH (18:00 czasu Nowego Jorku) zawierającej chwilę <paramref name="sec"/>.</summary>
    public static long SessionStart(long sec)
    {
        var ny = MarketTime.ToNewYork(sec);
        var day = ny.Date;
        if (ny.TimeOfDay < TimeSpan.FromHours(18)) day = day.AddDays(-1);
        var local = DateTime.SpecifyKind(day.AddHours(18), DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, MarketTime.NewYork);
        return (long)(utc - MarketTime.Epoch).TotalSeconds;
    }
}
