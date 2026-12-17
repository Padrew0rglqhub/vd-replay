using VdReplay.Core.Charting;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.Core.Trading;

// Tryb prop firmy: zasady challenge'u liczone na koncie SIM. Stan (szczyt, podłoga, blokada, status, zdarzenia) jedzie w tym samym
// dzienniku stanów co saldo — cofanie replaya przywraca go bez osobnego mechanizmu. Zero sieci: tylko liczenie na cenach replaya.
public sealed partial class SimBroker
{
    private const double MoneyEps = 1e-6;
    private PropRules? _propRules;
    private PropState? _prop;

    /// <summary>Zasady challenge'u (null = tryb prop wyłączony). Kopia — zmiana przez <see cref="StartProp"/> / <see cref="UpdatePropRules"/>.</summary>
    public PropRules? PropRules => _propRules?.Clone();
    /// <summary>Stan challenge'u (null = tryb wyłączony). Tylko do odczytu dla UI.</summary>
    public PropState? Prop => _prop;
    public bool PropOn => _propRules is not null;

    /// <summary>Włącza tryb prop i zaczyna challenge od zera: saldo = wielkość konta (albo obecne saldo startowe), historia czyszczona.</summary>
    public void StartProp(PropRules rules)
    {
        _propRules = rules.Clone();
        var clock = _clock;
        Reset(rules.AccountSize ?? StartBalance);
        _clock = clock;
    }

    /// <summary>Zmienia zasady bez resetu (wielkość konta musi zostać ta sama — inaczej <see cref="StartProp"/>).</summary>
    public void UpdatePropRules(PropRules rules)
    {
        if (_propRules is null) { StartProp(rules); return; }
        _propRules = rules.Clone();
        _prop ??= NewPropState();
        Commit(_clock);
    }

    /// <summary>Wyłącza tryb prop (konto i historia zostają).</summary>
    public void StopProp()
    {
        if (_propRules is null) return;
        _propRules = null; _prop = null;
        Commit(_clock);
    }

    /// <summary>Reset challenge'u: stan propa i saldo do startu (historia trade'ów znika).</summary>
    public void ResetChallenge()
    {
        if (_propRules is null) return;
        var clock = _clock;
        Reset(_propRules.AccountSize ?? StartBalance);
        _clock = clock;
    }

    private PropState NewPropState() => new() { DayStartBalance = Balance, Peak = StartBalance };

    // ---- liczby challenge'u ----

    /// <summary>Podłoga max loss (null = bez max loss).</summary>
    public double? PropFloor => _propRules is { MaxLoss: { } ml } r && _prop is { } p ? FloorOf(r, p.Peak, StartBalance, ml) : null;

    internal static double FloorOf(PropRules r, double peak, double start, double maxLoss)
    {
        if (r.Drawdown == DrawdownKind.Static) return start - maxLoss;
        var f = Math.Max(peak, start) - maxLoss;
        if (r.TrailingStopsAt is { } stop) f = Math.Min(f, Math.Max(stop, start - maxLoss));
        return f;
    }

    /// <summary>
    /// Cena underlyingu, przy której equity spadnie do podłogi max loss (linia na wykresie). Null, gdy brak podłogi, pozycji,
    /// pozycja netto = 0 albo otwarte są pozycje na innych underlyingach (cena zależałaby od dwóch rynków naraz).
    /// </summary>
    public double? PropFloorPrice(string underlying)
    {
        if (PropFloor is not { } floor || Trades.Count == 0) return null;
        double k = 0, c = 0;
        foreach (var t in Trades)
        {
            if (!string.Equals(_spec(t.Symbol).Underlying, Instrument.Canonical(underlying), StringComparison.OrdinalIgnoreCase)) return null;
            var w = t.Side * t.Qty * PointValue(t.Symbol);
            k += w; c += t.Entry * w;
        }
        if (Math.Abs(k) < 1e-12) return null;
        var p = (floor - Balance + c) / k;
        return double.IsFinite(p) && p > 0 ? p : null;
    }

    /// <summary>P/L bieżącego dnia handlowego: equity − saldo na starcie dnia.</summary>
    public double PropDayPnl => _prop is { } p ? Equity - p.DayStartBalance : 0;

    /// <summary>Dni handlowe z co najmniej jednym wykonaniem (dzień 17:00–17:00 NY).</summary>
    public int PropTradingDays => Fills.Select(f => SimStats.TradingDay(f.TimeUs)).Distinct().Count();

    /// <summary>Najlepszy dzień (zamknięte trade'y) i łączny zrealizowany zysk.</summary>
    public (double BestDay, double Total) PropDays()
    {
        var by = new Dictionary<long, double>();
        double total = 0;
        foreach (var h in History) { var d = SimStats.TradingDay(h.ExitUs); by[d] = by.GetValueOrDefault(d) + h.Pnl; total += h.Pnl; }
        return (by.Count > 0 ? by.Values.Max() : 0, total);
    }

    /// <summary>Consistency spełnione (bez reguły = tak; bez zysku = nie).</summary>
    public bool PropConsistencyOk
    {
        get
        {
            if (_propRules?.ConsistencyPercent is not { } pct) return true;
            var (best, total) = PropDays();
            return total > MoneyEps && best <= total * pct / 100.0 + MoneyEps;
        }
    }

    /// <summary>Kontrakt micro = najmniejsza wartość ticka wśród kontraktów underlyingu (MNQ/MES/MGC).</summary>
    public bool IsMicro(string symbol)
    {
        var s = _spec(symbol);
        var family = Contracts.ForUnderlying(s.Underlying);
        return family.Count > 1 && s.TickValue <= family.Min(c => c.TickValue) + 1e-12;
    }

    /// <summary>Koniec dnia handlowego <paramref name="day"/> (17:00 NY tej daty), µs.</summary>
    public static long DayEndUs(long day)
    {
        var local = MarketTime.Epoch.AddDays(day).Date.AddHours(17);
        return MarketTime.FromZone(local, MarketTime.NewYork) * 1_000_000L;
    }

    /// <summary>Czy chwila leży w godzinach handlu zasad (bez godzin = zawsze).</summary>
    public static bool InHours(PropRules r, long us)
    {
        if (!r.HasHours) return true;
        var t = TimeOnly.FromDateTime(MarketTime.ToNewYork(FloorSec(us)));
        var (a, b) = (r.HoursFrom!.Value, r.HoursTo!.Value);
        return a < b ? t >= a && t < b : t >= a || t < b;
    }

    /// <summary>Ostatnia chwila ≤ us, w której zegar NY wybił koniec godzin handlu.</summary>
    private static long HoursEndBefore(PropRules r, long us)
    {
        var ny = MarketTime.ToNewYork(FloorSec(us));
        var c = ny.Date + r.HoursTo!.Value.ToTimeSpan();
        if (c > ny) c = c.AddDays(-1);
        return MarketTime.FromZone(c, MarketTime.NewYork) * 1_000_000L;
    }

    private static long FloorSec(long us) => Math.DivRem(us, 1_000_000L, out var rem) - (rem < 0 ? 1 : 0);

    // ---- zlecenia ----

    /// <summary>Powód odrzucenia zlecenia przez zasady (null = wolno). <paramref name="replaceOrderId"/>: zmiana ilości istniejącego zlecenia.</summary>
    public string? PropRejectReason(string symbol, int side, int qty, long us, string? replaceOrderId = null)
    {
        if (_propRules is not { } r || _prop is not { } p) return null;
        if (p.Failed) return "Challenge failed - trading is blocked until Reset challenge or a replay rewind";
        if (p.LockUntilUs is { } lu && us < lu) return $"Daily loss limit hit - trading locked until {LockText(lu)}";
        if (!InHours(r, us)) return $"Outside trading hours ({r.HoursFrom:HH\\:mm}-{r.HoursTo:HH\\:mm} New York)";
        var micro = IsMicro(symbol);
        if ((micro ? r.MaxMicro : r.MaxMini) is not { } max) return null;
        var total = Exposure(micro, symbol, side, qty, replaceOrderId);
        return total > max ? $"Max {(micro ? "micro" : "mini")} contracts is {max} - this order would allow {total}" : null;
    }

    /// <summary>Najgorsza możliwa liczba kontraktów klasy (mini / micro): pozycja netto + zlecenia oczekujące w jedną stronę.</summary>
    private int Exposure(bool micro, string symbol, int side, int qty, string? replaceOrderId)
    {
        var symbols = Trades.Select(t => t.Symbol).Concat(Orders.Select(o => o.Symbol)).Append(symbol)
            .Where(s => IsMicro(s) == micro).Distinct(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        foreach (var s in symbols)
        {
            var net = Position(s).Qty;
            int buys = 0, sells = 0;
            foreach (var o in Orders)
            {
                if (!string.Equals(o.Symbol, s, StringComparison.OrdinalIgnoreCase)) continue;
                var q = o.Id == replaceOrderId ? qty : o.Qty;
                if (o.Side == 1) buys += q; else sells += q;
            }
            if (replaceOrderId is null && string.Equals(s, symbol, StringComparison.OrdinalIgnoreCase)) { if (side == 1) buys += qty; else sells += qty; }
            total += Math.Max(Math.Abs(net + buys), Math.Abs(net - sells));
        }
        return total;
    }

    private static string LockText(long us) =>
        MarketTime.ToDisplay(FloorSec(us)).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " " + MarketTime.DisplayLabel;

    // ---- ocena ----

    /// <summary>
    /// Przed nową ceną (stare ceny jeszcze obowiązują): przejście dnia handlowego (zakaz overnight, szczyt EOD, koniec blokady)
    /// i wyjście z godzin handlu. Zamknięcia po ostatniej cenie sprzed granicy, stemplowane granicą. True = stan się zmienił.
    /// </summary>
    private bool PropBefore(long us)
    {
        if (_propRules is not { } r || _prop is not { } p) return false;
        var day = SimStats.TradingDay(us);
        var changed = false;
        if (p.Day == long.MinValue) { PropInit(p, us); return false; }
        if (day > p.Day)
        {
            var end = Math.Max(DayEndUs(p.Day), p.LastUs);
            if (r.NoOvernight && Trades.Count > 0 && !p.Failed)
            {
                var n = FlattenAll(end, cancel: false);
                AddEvent(PropEventKind.OvernightClose, end, $"Position closed at the end of the trading day ({n} contract{(n == 1 ? "" : "s")})");
            }
            if (r.Drawdown == DrawdownKind.EodTrailing) p.Peak = Math.Max(p.Peak, Balance);
            if (p.LockUntilUs is { } lu) { p.LockUntilUs = null; if (!p.Failed) AddEvent(PropEventKind.Unlocked, lu, "New trading day - trading unlocked"); }
            p.Day = day;
            p.DayStartBalance = Balance;
            changed = true;
        }
        if (r.HasHours && !p.Failed && !InHours(r, us) && (Trades.Count > 0 || Orders.Count > 0))
        {
            var at = Math.Clamp(HoursEndBefore(r, us), Math.Max(p.LastUs, long.MinValue + 1), us);
            var n = FlattenAll(at, cancel: true);
            AddEvent(PropEventKind.HoursClose, at, n > 0 ? $"End of trading hours - position closed ({n} contract{(n == 1 ? "" : "s")}), orders cancelled" : "End of trading hours - orders cancelled");
            changed = true;
        }
        p.LastUs = Math.Max(p.LastUs, us);
        return changed;
    }

    /// <summary>Po nowej cenie / akcji: szczyt intraday, max loss (oblany), dzienny limit (blokada), zaliczenie. Idempotentne. True = stan się zmienił.</summary>
    private bool PropAfter(long us)
    {
        if (_propRules is not { } r || _prop is not { } p || p.Failed) return false;
        if (p.Day == long.MinValue) PropInit(p, us);
        p.LastUs = Math.Max(p.LastUs, us);
        var changed = false;
        var eq = Equity;
        if (r.MaxLoss is { } ml)
        {
            if (r.Drawdown == DrawdownKind.IntradayTrailing && eq > p.Peak + MoneyEps)
            {
                var before = FloorOf(r, p.Peak, StartBalance, ml);
                p.Peak = eq;
                changed |= FloorOf(r, p.Peak, StartBalance, ml) > before + MoneyEps;
            }
            var floor = FloorOf(r, p.Peak, StartBalance, ml);
            if (eq <= floor + MoneyEps)
            {
                FlattenAll(us, cancel: true);
                p.Failed = true;
                AddEvent(PropEventKind.Failed, us, $"Max loss hit - equity {Sizing.Money(eq)} reached the floor {Sizing.Money(floor)}. Challenge failed");
                return true;
            }
        }
        if (r.DailyLossLimit is { } dll && p.LockUntilUs is null && eq - p.DayStartBalance <= -dll + MoneyEps)
        {
            FlattenAll(us, cancel: true);
            p.LockUntilUs = DayEndUs(p.Day);
            AddEvent(PropEventKind.DailyLimit, us, $"Daily loss limit {Sizing.Money(dll)} hit - positions closed, locked until {LockText(p.LockUntilUs.Value)}");
            changed = true;
        }
        if (!p.Passed && r.ProfitTarget is { } tg && Balance - StartBalance >= tg - MoneyEps
            && PropTradingDays >= (r.MinTradingDays ?? 0) && PropConsistencyOk)
        {
            p.Passed = true;
            AddEvent(PropEventKind.Passed, us, $"Challenge passed - profit {Sizing.Money(Balance - StartBalance)}, {PropTradingDays} trading day(s)");
            changed = true;
        }
        return changed;
    }

    /// <summary>Pierwsza ocena challenge'u: dzień handlowy, saldo dnia i zdarzenie startu (z czasem replaya).</summary>
    private void PropInit(PropState p, long us)
    {
        p.Day = SimStats.TradingDay(us);
        p.DayStartBalance = Balance;
        p.LastUs = us;
        if (p.Events.Count == 0) AddEvent(PropEventKind.Started, us, $"Challenge started - account {Sizing.Money(StartBalance)}");
    }

    private void AddEvent(PropEventKind kind, long us, string text) => _prop?.Events.Add(new PropEvent { Kind = kind, Us = us, Text = text });

    /// <summary>Zamyka wszystkie pozycje po ostatniej cenie (i anuluje zlecenia). Zwraca liczbę zamkniętych kontraktów.</summary>
    private int FlattenAll(long us, bool cancel)
    {
        if (cancel) Orders.Clear();
        var n = 0;
        foreach (var t in Trades.ToList())
        {
            if (!TryGetMark(t.Symbol, out var price, out _)) continue;
            n += t.Qty;
            Exit(t, t.Qty, price, us, ExitReason.Prop);
        }
        return n;
    }
}
