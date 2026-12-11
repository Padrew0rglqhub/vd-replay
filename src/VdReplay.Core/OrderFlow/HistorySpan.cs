using System.Text.Json.Serialization;
using VdReplay.Core.Charting;

namespace VdReplay.Core.OrderFlow;

/// <summary>Jednostka zakresu historii narzędzia: godziny, dni, tygodnie, miesiące (kalendarzowo w strefie wykresu <see cref="MarketTime.Display"/>).</summary>
public enum HistoryUnit { Hours, Days, Weeks, Months }

/// <summary>
/// „History” narzędzia analizy wolumenu: jak daleko wstecz od ostatnich danych wykresu narzędzie liczy i rysuje swoją nakładkę
/// (w replayu ostatnie dane = T). Starsza część wykresu to zwykłe świece; przewijanie w lewo poza granicę nie dociąga danych narzędzia.
/// <see cref="All"/> = bez ograniczenia (zachowanie sprzed wprowadzenia ustawienia).
/// </summary>
public sealed class HistorySpan
{
    public bool All { get; set; }
    public int Value { get; set; } = 1;
    public HistoryUnit Unit { get; set; } = HistoryUnit.Days;

    public HistorySpan() { }
    public HistorySpan(int value, HistoryUnit unit, bool all = false) { Value = value; Unit = unit; All = all; }

    public static HistorySpan Hours(int n) => new(n, HistoryUnit.Hours);
    public static HistorySpan Days(int n) => new(n, HistoryUnit.Days);
    public static HistorySpan Weeks(int n) => new(n, HistoryUnit.Weeks);
    public static HistorySpan Months(int n) => new(n, HistoryUnit.Months);
    public static HistorySpan Unlimited() => new(1, HistoryUnit.Days, all: true);

    public HistorySpan Clone() => new(Value, Unit, All);

    public bool Same(HistorySpan o) => All == o.All && (All || (Value == o.Value && Unit == o.Unit));

    public void Normalize()
    {
        if (!Enum.IsDefined(Unit)) Unit = HistoryUnit.Days;
        Value = Math.Clamp(Value, 1, Unit switch { HistoryUnit.Hours => 10_000, HistoryUnit.Days => 5_000, HistoryUnit.Weeks => 700, _ => 160 });
    }

    /// <summary>Opis do nagłówka sekcji / podpisów: „4 hours”, „1 day”, „All”.</summary>
    [JsonIgnore]
    public string Label => All ? "All" : $"{Value} {(Value == 1 ? Unit.ToString().ToLowerInvariant().TrimEnd('s') : Unit.ToString().ToLowerInvariant())}";

    /// <summary>
    /// Granica historii [s od epoki UTC] dla ostatnich danych <paramref name="refSec"/>: godziny to dokładne sekundy, dni/tygodnie/miesiące liczone kalendarzowo
    /// w strefie wykresu (<see cref="MarketTime.Display"/>, albo podanej), więc „1 day” to ta sama godzina na zegarze także przez zmianę czasu. <see cref="All"/> = <see cref="long.MinValue"/>.
    /// </summary>
    public long Boundary(long refSec) => Boundary(refSec, MarketTime.Display);

    public long Boundary(long refSec, TimeZoneInfo tz)
    {
        if (All) return long.MinValue;
        var v = Math.Max(1, Value);
        if (Unit == HistoryUnit.Hours) return refSec - v * 3600L;
        var local = MarketTime.ToZone(refSec, tz);
        var back = Unit switch
        {
            HistoryUnit.Days => SafeAdd(local, d => d.AddDays(-v)),
            HistoryUnit.Weeks => SafeAdd(local, d => d.AddDays(-7.0 * v)),
            _ => SafeAdd(local, d => d.AddMonths(-v)),
        };
        var unspecified = DateTime.SpecifyKind(back, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(unspecified)) unspecified = unspecified.AddHours(1);   // luka wiosennej zmiany czasu: najbliższa istniejąca godzina
        var utc = TimeZoneInfo.ConvertTimeToUtc(unspecified, tz);
        return (long)(utc - MarketTime.Epoch).TotalSeconds;
    }

    private static DateTime SafeAdd(DateTime d, Func<DateTime, DateTime> f)
    {
        try { return f(d); } catch (ArgumentOutOfRangeException) { return new DateTime(1971, 1, 1); }
    }

    /// <summary>Domyślne zakresy: CLUSTER 4 h, Big trades 1 d, Step profile 1 mies., Time statistics 1 d, Time histogram 1 d, VWAP 1 tydz., Delta/CVD 1 d.</summary>
    public static class Defaults
    {
        public static HistorySpan Cluster => Hours(4);
        public static HistorySpan Power => Days(1);
        public static HistorySpan Step => Months(1);
        public static HistorySpan TimeStats => Days(1);
        public static HistorySpan TimeHist => Days(1);
        public static HistorySpan Vwap => Weeks(1);
        public static HistorySpan Panes => Days(1);
    }
}

/// <summary>Granica historii względem ostatnich danych wykresu (wspólna dla wszystkich narzędzi, czysta logika bez WPF).</summary>
public static class HistoryWindow
{
    /// <summary>Odniesienie „ostatnich danych”: koniec ostatniej świecy, a w replayu najwyżej koniec minuty kursora T (to samo co dla profili Left/Right; stabilne w obrębie minuty).</summary>
    public static long Reference(long lastCandleEndSec, long? replayOpenMinuteSec) => VaPeriods.Reference(lastCandleEndSec, replayOpenMinuteSec);

    /// <summary>Granica czasu [s]; <see cref="long.MinValue"/> = bez ograniczenia.</summary>
    public static long Boundary(HistorySpan h, long refSec) => h.Boundary(refSec);

    /// <summary>
    /// Indeks pierwszej świecy objętej historią: pierwsza o czasie &gt;= granica, ale nigdy za ostatnią świecą (ostatnia świeca jest zawsze objęta).
    /// <paramref name="times"/> = czasy świec rosnąco, <paramref name="n"/> = liczba ważnych świec.
    /// </summary>
    public static int FirstIndex(Func<int, long> times, int n, HistorySpan h, long refSec)
    {
        if (n <= 0 || h.All) return 0;
        var b = h.Boundary(refSec);
        int lo = 0, hi = n;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (times(m) < b) lo = m + 1; else hi = m; }
        return Math.Min(lo, n - 1);
    }
}
