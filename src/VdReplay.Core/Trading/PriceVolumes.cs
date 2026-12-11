using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Trading;

/// <summary>
/// Wolumen na cenie bieżącej sesji (dzień CME od 17:00 Nowy Jork) dla DOM-u, z podziałem po agresorze: Bid = sprzedaż po bid (agresor S),
/// Ask = kupno po ask (agresor K). Tylko transakcje — księgi zleceń w archiwum nie ma. Liczone przyrostowo przy ruchu kursora do przodu,
/// od nowa po cofnięciu albo nowej sesji. Dzień ticków nieobecny w pamięci jest pomijany (<see cref="Complete"/> false — wolumen od pierwszego
/// dostępnego ticka). Bez dociągania dni: magazyn ticków trzyma 3 dni i wczytanie starszego wyrzuciłoby dzień replaya.
/// </summary>
public sealed class PriceVolumes
{
    private readonly Dictionary<long, (long Bid, long Ask)> _map = [];
    private long _fromUs = long.MinValue, _toUs = long.MinValue;

    public double Tick { get; private set; } = 0.25;
    public IReadOnlyDictionary<long, (long Bid, long Ask)> ByTick => _map;
    public bool Complete { get; private set; } = true;
    /// <summary>Ostatnia transakcja do T: cena, wolumen, czas (µs), strona agresora (1 kupno, 2 sprzedaż).</summary>
    public (double Price, long Volume, long Us, byte Aggressor)? Last { get; private set; }
    public long MaxLevel { get; private set; }
    public int Version { get; private set; }

    public long Key(double price) => (long)Math.Round(price / Tick);
    public double PriceOf(long key) => Math.Round(key * Tick, 10);

    /// <summary>Początek dnia handlowego CME (17:00 NY) zawierającego <paramref name="us"/>.</summary>
    public static long SessionStartUs(long us)
    {
        var sec = Math.DivRem(us, 1_000_000L, out var rem) - (rem < 0 ? 1 : 0);
        var ny = MarketTime.ToNewYork(sec);
        var day = ny.Hour >= 17 ? ny.Date : ny.Date.AddDays(-1);
        var start = DateTime.SpecifyKind(day.AddHours(17), DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(start, MarketTime.NewYork);
        return (utc - MarketTime.Epoch).Ticks / 10;
    }

    /// <summary>Doprowadza wolumeny do kursora <paramref name="us"/>.</summary>
    public void Sync(ITickDayProvider? ticks, double tick, long us)
    {
        var start = SessionStartUs(us);
        if (Math.Abs(tick - Tick) > 1e-12 || start != _fromUs || us < _toUs)
        {
            _map.Clear(); MaxLevel = 0; Last = null;
            Tick = tick; _fromUs = start; _toUs = start - 1; Complete = true;
        }
        if (ticks is null) { Complete = false; _toUs = us; return; }
        if (us == _toUs) return;
        var from = _toUs;
        var days = ticks.Days;
        var d0 = ReplayEngine.UtcDay(from + 1);
        var d1 = ReplayEngine.UtcDay(us);
        var any = false;
        foreach (var d in days)
        {
            if (string.CompareOrdinal(d, d0) < 0) continue;
            if (string.CompareOrdinal(d, d1) > 0) break;
            if (!ticks.TryGet(d, out var td)) { Complete = false; continue; }
            var tt = td.TimeUs; var n = td.Count;
            int lo = 0, hi = n;
            while (lo < hi) { var m = (lo + hi) >> 1; if (tt[m] <= from) lo = m + 1; else hi = m; }
            for (var k = lo; k < n && tt[k] <= us; k++)
            {
                var key = Key(td.Price[k]);
                var v = _map.GetValueOrDefault(key);
                if (td.Aggressor[k] == TickDay.AggrSell) v.Bid += td.Volume[k]; else v.Ask += td.Volume[k];
                _map[key] = v;
                if (v.Bid + v.Ask > MaxLevel) MaxLevel = v.Bid + v.Ask;
                Last = (td.Price[k], td.Volume[k], tt[k], td.Aggressor[k]);
                any = true;
            }
        }
        _toUs = us;
        if (any) Version++;
    }
}
