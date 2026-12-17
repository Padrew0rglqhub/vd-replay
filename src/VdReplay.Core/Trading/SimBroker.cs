using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.Core.Trading;

// Symulator zleceń replaya (port SimBroker.ts ze starej platformy). Czysta logika: bez UI, bez zegara, bez sieci.
// Ceny przychodzą przez OnTick (dokładna kolejność) albo OnBar (fallback bez ticków, konserwatywnie). Czas = µs epoch UTC.
// Konwencja czasu jak w ReplayEngine: tick o czasie <= T jest już „zużyty” przy kursorze T.

public enum OrderType { Market, Limit, Stop }
/// <summary>Prop = zamknięcie przez zasady trybu prop (dzienny limit, max loss, koniec godzin / dnia).</summary>
public enum ExitReason { Sl, Tp, Manual, Reverse, Prop }

/// <summary>Zlecenie: Side 1 = kupno / long, -1 = sprzedaż / short. Price tylko dla limit/stop.</summary>
public sealed class SimOrder
{
    public string Id { get; set; } = "";
    public string Symbol { get; set; } = "";
    public int Side { get; set; }
    public OrderType Type { get; set; }
    public int Qty { get; set; }
    public double? Price { get; set; }
    public double? Sl { get; set; }
    public double? Tp { get; set; }
    public long PlacedUs { get; set; }
    public SimOrder Clone() => (SimOrder)MemberwiseClone();
}

/// <summary>Otwarta noga pozycji: każdy fill to osobny trade z własnym SL/TP.</summary>
public sealed class SimTrade
{
    public string Id { get; set; } = "";
    public string Symbol { get; set; } = "";
    public int Side { get; set; }
    public int Qty { get; set; }
    public double Entry { get; set; }
    public long EntryUs { get; set; }
    public double? Sl { get; set; }
    public double? Tp { get; set; }
    /// <summary>SL przy wejściu (albo pierwszy dodany po wejściu) — wyznacza 1R.</summary>
    public double? InitialSl { get; set; }
    /// <summary>Prowizja za wejście już zapłacona za pozostałą ilość.</summary>
    public double EntryCommission { get; set; }
    public string EntryFillId { get; set; } = "";
    public SimTrade Clone() => (SimTrade)MemberwiseClone();
}

/// <summary>Zamknięty trade (jeden wiersz na zamknięcie; częściowe zamknięcia osobno). Pnl netto po prowizjach wejścia i wyjścia.</summary>
public sealed class ClosedTrade
{
    public string Id { get; set; } = "";
    public string TradeId { get; set; } = "";
    public string Symbol { get; set; } = "";
    public int Side { get; set; }
    public int Qty { get; set; }
    public double Entry { get; set; }
    public long EntryUs { get; set; }
    public double Exit { get; set; }
    public long ExitUs { get; set; }
    public ExitReason Reason { get; set; }
    public double Pnl { get; set; }
    public double Commission { get; set; }
    /// <summary>Początkowe ryzyko w USD (null bez początkowego SL).</summary>
    public double? RiskUsd { get; set; }
    public double? R { get; set; }
    public string EntryFillId { get; set; } = "";
    public string ExitFillId { get; set; } = "";
    /// <summary>SL / TP w chwili wyjścia (do rysowania trade'u).</summary>
    public double? Sl { get; set; }
    public double? Tp { get; set; }
    /// <summary>SL przy wejściu (1R).</summary>
    public double? InitialSl { get; set; }
}

/// <summary>Wykonanie (do markerów na wykresie).</summary>
public sealed class SimFill
{
    public string Id { get; set; } = "";
    public string Symbol { get; set; } = "";
    public string TradeId { get; set; } = "";
    public int Side { get; set; }
    public int Qty { get; set; }
    public double Price { get; set; }
    public long TimeUs { get; set; }
    public bool IsEntry { get; set; }
}

public sealed class BrokerException(string message) : Exception(message);

/// <summary>Stan przywracany przy cofaniu. Historia i wykonania między cofnięciami tylko rosną — wystarczą ich długości.</summary>
public sealed class SimState
{
    public double Balance { get; set; }
    public List<SimOrder> Orders { get; set; } = [];
    public List<SimTrade> Trades { get; set; } = [];
    public int HistoryLen { get; set; }
    public int FillsLen { get; set; }
    /// <summary>Stan challenge'u prop (null = tryb wyłączony).</summary>
    public PropState? Prop { get; set; }
}

public sealed class JournalEntry
{
    public long At { get; set; }
    public SimState State { get; set; } = new();
}

/// <summary>Wszystko, co potrzebne do kontynuacji sesji (zapis z sesją, z dziennikiem — cofanie działa po wczytaniu).</summary>
public sealed class SimBrokerData
{
    public double StartBalance { get; set; }
    public double Balance { get; set; }
    public List<SimOrder> Orders { get; set; } = [];
    public List<SimTrade> Trades { get; set; } = [];
    public List<ClosedTrade> History { get; set; } = [];
    public List<SimFill> Fills { get; set; } = [];
    public List<JournalEntry> Journal { get; set; } = [];
    public int NextId { get; set; } = 1;
    /// <summary>Zasady i bieżący stan trybu prop (null = wyłączony; brak w starych plikach).</summary>
    public PropRules? PropRules { get; set; }
    public PropState? Prop { get; set; }
}

public sealed partial class SimBroker
{
    private const double Eps = 1e-9;
    private readonly Func<string, ContractSpec> _spec;
    private readonly Dictionary<string, (double Price, long Us)> _marks = new(StringComparer.OrdinalIgnoreCase);
    private List<JournalEntry> _journal = [];
    private int _nextId = 1;
    private long _clock = long.MinValue;

    public SimBroker(Func<string, ContractSpec> spec, double startBalance = 50_000)
    {
        _spec = spec;
        StartBalance = startBalance;
        Balance = startBalance;
        _journal.Add(new JournalEntry { At = long.MinValue, State = Snapshot() });
    }

    public double StartBalance { get; private set; }
    public double Balance { get; private set; }
    public List<SimOrder> Orders { get; private set; } = [];
    public List<SimTrade> Trades { get; private set; } = [];
    public List<ClosedTrade> History { get; private set; } = [];
    public List<SimFill> Fills { get; private set; } = [];
    /// <summary>Rośnie przy każdej zmianie stanu.</summary>
    public int Version { get; private set; }
    /// <summary>Po każdej zmianie stanu (zlecenie, fill, cofnięcie, wczytanie).</summary>
    public event Action? Changed;

    /// <summary>Czas replaya ostatniej zmiany konta (long.MinValue = nietknięte).</summary>
    public long LastChange => _journal[^1].At;
    public long Clock => _clock;

    /// <summary>Poślizg w tickach (okno Nowa sesja → More options): fill market/stop wejścia, SL i zamknięcia ręcznego gorszy o tyle ticków; limit i TP bez poślizgu.</summary>
    public int SlippageTicks { get; set; }

    private double Slip(string symbol) => SlippageTicks > 0 ? SlippageTicks * _spec(symbol).TickSize : 0;

    public ContractSpec Spec(string symbol) => _spec(symbol);
    public double PointValue(string symbol) => _spec(symbol).PointValue;

    /// <summary>Ostatnia znana cena underlyingu (symbol wykresu albo kontraktu).</summary>
    public bool TryGetMark(string symbol, out double price, out long us)
    {
        if (_marks.TryGetValue(symbol, out var m) || _marks.TryGetValue(_spec(symbol).Underlying, out m)) { price = m.Price; us = m.Us; return true; }
        price = 0; us = 0; return false;
    }

    public void Reset(double? startBalance = null)
    {
        StartBalance = startBalance ?? StartBalance;
        Balance = StartBalance;
        Orders = []; Trades = []; History = []; Fills = [];
        _marks.Clear();
        _prop = _propRules is null ? null : NewPropState();
        _journal = [new JournalEntry { At = long.MinValue, State = Snapshot() }];
        Emit();
    }

    /// <summary>Przywraca konto z chwili <paramref name="t"/>; wszystko, co stało się później, znika.</summary>
    public void Rewind(long t)
    {
        var i = _journal.Count - 1;
        while (i > 0 && _journal[i].At > t) i--;
        _clock = t;
        if (i == _journal.Count - 1) return;
        _journal.RemoveRange(i + 1, _journal.Count - i - 1);
        var st = _journal[i].State;
        Balance = st.Balance;
        Orders = st.Orders.Select(o => o.Clone()).ToList();
        Trades = st.Trades.Select(x => x.Clone()).ToList();
        if (History.Count > st.HistoryLen) History.RemoveRange(st.HistoryLen, History.Count - st.HistoryLen);
        if (Fills.Count > st.FillsLen) Fills.RemoveRange(st.FillsLen, Fills.Count - st.FillsLen);
        _prop = _propRules is null ? null : st.Prop?.Clone() ?? NewPropState();
        Emit();
    }

    /// <summary>Stan do zapisu (z dziennikiem). Zwraca kopię odciętą od brokera.</summary>
    public SimBrokerData ToData() => new()
    {
        StartBalance = StartBalance, Balance = Balance, NextId = _nextId,
        Orders = Orders.Select(o => o.Clone()).ToList(), Trades = Trades.Select(x => x.Clone()).ToList(),
        History = [.. History], Fills = [.. Fills],
        Journal = _journal.Select(j => new JournalEntry { At = j.At, State = CloneState(j.State) }).ToList(),
        PropRules = _propRules?.Clone(), Prop = _prop?.Clone(),
    };

    /// <summary>Kontynuuje zapisaną sesję.</summary>
    public void Load(SimBrokerData d)
    {
        StartBalance = d.StartBalance; Balance = d.Balance;
        Orders = d.Orders.Select(o => o.Clone()).ToList();
        Trades = d.Trades.Select(x => x.Clone()).ToList();
        History = [.. d.History]; Fills = [.. d.Fills];
        _nextId = Math.Max(1, d.NextId);
        _propRules = d.PropRules?.Clone();
        _prop = _propRules is null ? null : d.Prop?.Clone() ?? NewPropState();
        _journal = d.Journal.Count > 0 ? d.Journal.Select(j => new JournalEntry { At = j.At, State = CloneState(j.State) }).ToList() : [new JournalEntry { At = long.MinValue, State = Snapshot() }];
        _journal[0].At = long.MinValue;
        _marks.Clear();
        Emit();
    }

    /// <summary>Przesuwa zegar brokera do kursora replaya (nim stemplowane są akcje użytkownika).</summary>
    public void SetClock(long us) => _clock = us;

    // ---- zapytania ----

    /// <summary>Otwarty P/L tradu po bieżącej cenie (bez prowizji za wyjście).</summary>
    public double TradePnl(SimTrade t) =>
        TryGetMark(t.Symbol, out var p, out _) ? (p - t.Entry) * t.Side * t.Qty * PointValue(t.Symbol) : 0;

    public double Unrealized { get { var s = 0.0; foreach (var t in Trades) s += TradePnl(t); return s; } }
    public double Realized => Balance - StartBalance;
    public double Equity => Balance + Unrealized;

    /// <summary>Pozycja netto kontraktu (+long / -short) i średnia cena wejścia.</summary>
    public (int Qty, double AvgPrice) Position(string symbol)
    {
        int q = 0; double sum = 0;
        foreach (var t in Trades) if (string.Equals(t.Symbol, symbol, StringComparison.OrdinalIgnoreCase)) { q += t.Side * t.Qty; sum += t.Entry * t.Qty; }
        var n = 0; foreach (var t in Trades) if (string.Equals(t.Symbol, symbol, StringComparison.OrdinalIgnoreCase)) n += t.Qty;
        return (q, n > 0 ? sum / n : 0);
    }

    // ---- akcje ----

    /// <summary>Składa zlecenie; market wchodzi od razu po ostatniej cenie. Zwraca id zlecenia.</summary>
    public string PlaceOrder(string symbol, int side, OrderType type, int qty, double? price = null, double? sl = null, double? tp = null)
    {
        if (qty <= 0) throw new BrokerException("Quantity must be a positive whole number");
        if (side is not (1 or -1)) throw new BrokerException("Side must be buy or sell");
        if (!TryGetMark(symbol, out var mark, out var markUs)) throw new BrokerException("No price yet - start the replay");
        var stamp = Math.Max(_clock, markUs);
        if (_propRules is not null)
        {
            if (PropBefore(stamp)) Commit(stamp);
            if (PropRejectReason(symbol, side, qty, stamp) is { } why) throw new BrokerException(why);
        }
        var id = "o" + _nextId++;
        if (type == OrderType.Market)
        {
            ValidateBrackets(side, mark, sl, tp);
            Execute(new SimOrder { Id = id, Symbol = symbol, Side = side, Type = type, Qty = qty, Sl = sl, Tp = tp, PlacedUs = stamp }, mark, stamp, null);
            Commit(stamp);
            return id;
        }
        if (price is not { } p || !double.IsFinite(p)) throw new BrokerException("Enter the order price");
        var ok = type == OrderType.Limit ? (side == 1 ? p <= mark : p >= mark) : (side == 1 ? p > mark : p < mark);
        if (!ok) throw new BrokerException(type == OrderType.Limit ? "Limit on the wrong side of the price - it would be a market order" : "Stop on the wrong side of the price - it would be a market order");
        ValidateBrackets(side, p, sl, tp);
        Orders.Add(new SimOrder { Id = id, Symbol = symbol, Side = side, Type = type, Qty = qty, Price = p, Sl = sl, Tp = tp, PlacedUs = stamp });
        Commit(stamp);
        return id;
    }

    public void CancelOrder(string id)
    {
        if (Orders.RemoveAll(o => o.Id == id) > 0) Commit(_clock);
    }

    /// <summary>Anuluje zlecenia kontraktu: wszystkie / same limity / same stopy.</summary>
    public int CancelOrders(string symbol, OrderType? only = null)
    {
        var n = Orders.RemoveAll(o => string.Equals(o.Symbol, symbol, StringComparison.OrdinalIgnoreCase) && (only is null || o.Type == only));
        if (n > 0) Commit(_clock);
        return n;
    }

    /// <summary>Przesuwa cenę lub SL/TP zlecenia oczekującego. clearSl/clearTp usuwają poziom.</summary>
    public void ModifyOrder(string id, double? price = null, double? sl = null, double? tp = null, bool clearSl = false, bool clearTp = false, int? qty = null)
    {
        var o = Orders.FirstOrDefault(v => v.Id == id);
        if (o is null) return;
        var p = price ?? o.Price!.Value;
        var nsl = clearSl ? null : sl ?? o.Sl;
        var ntp = clearTp ? null : tp ?? o.Tp;
        if (price is not null && TryGetMark(o.Symbol, out var mark, out _))
        {
            var ok = o.Type == OrderType.Limit ? (o.Side == 1 ? p <= mark : p >= mark) : (o.Side == 1 ? p > mark : p < mark);
            if (!ok) throw new BrokerException(o.Type == OrderType.Limit ? "Limit on the wrong side of the price" : "Stop on the wrong side of the price");
        }
        ValidateBrackets(o.Side, p, nsl, ntp);
        if (qty is { } q)
        {
            if (q <= 0) throw new BrokerException("Quantity must be a positive whole number");
            if (q > o.Qty && PropRejectReason(o.Symbol, o.Side, q, _clock, o.Id) is { } why) throw new BrokerException(why);
            o.Qty = q;
        }
        o.Price = p; o.Sl = nsl; o.Tp = ntp;
        Commit(_clock);
    }

    /// <summary>Przesuwa SL/TP otwartego tradu (clear = usuń). SL może stać po dowolnej stronie wejścia (BE, trailing).</summary>
    public void ModifyTrade(string id, double? sl = null, double? tp = null, bool clearSl = false, bool clearTp = false)
    {
        var t = Trades.FirstOrDefault(v => v.Id == id);
        if (t is null) return;
        if (TryGetMark(t.Symbol, out var mark, out _)) ValidateBrackets(t.Side, mark, clearSl ? null : sl, clearTp ? null : tp, "the current price");
        if (clearSl) t.Sl = null;
        else if (sl is { } s) { t.Sl = s; t.InitialSl ??= s; }
        if (clearTp) t.Tp = null;
        else if (tp is { } p) t.Tp = p;
        Commit(_clock);
    }

    /// <summary>Zamyka trade (lub jego część) po bieżącej cenie.</summary>
    public void CloseTrade(string id, int? qty = null)
    {
        var t = Trades.FirstOrDefault(v => v.Id == id);
        if (t is null || !TryGetMark(t.Symbol, out var p, out var us)) return;
        var stamp = Math.Max(_clock, us);
        Exit(t, Math.Min(qty ?? t.Qty, t.Qty), p, stamp, ExitReason.Manual);
        Commit(stamp);
    }

    /// <summary>Zamyka wszystkie trade'y i anuluje wszystkie zlecenia kontraktu.</summary>
    public void Flatten(string symbol)
    {
        var stamp = _clock;
        Orders.RemoveAll(o => string.Equals(o.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
        if (TryGetMark(symbol, out var p, out var us))
        {
            stamp = Math.Max(_clock, us);
            foreach (var t in Trades.Where(v => string.Equals(v.Symbol, symbol, StringComparison.OrdinalIgnoreCase)).ToList()) Exit(t, t.Qty, p, stamp, ExitReason.Manual);
        }
        Commit(stamp);
    }

    // ---- dane rynkowe ----

    /// <summary>Ustawia cenę bez dopasowania (np. ostatnia widoczna cena po otwarciu sesji).</summary>
    public void SetMark(string underlying, double price, long us)
    {
        _marks[Instrument.Canonical(underlying)] = (price, us);
        _clock = us;
    }

    /// <summary>Jedna transakcja. Najpierw wyjścia, potem wejścia; fill z tego ticka nie wychodzi na tym samym ticku.</summary>
    public void OnTick(string underlying, long us, double price)
    {
        var propChanged = _propRules is not null && PropBefore(us);
        _marks[Instrument.Canonical(underlying)] = (price, us);
        _clock = us;
        if (Trades.Count == 0 && Orders.Count == 0) { if (propChanged || (_propRules is not null && PropAfter(us))) Commit(us); return; }
        var changed = propChanged;
        for (var i = 0; i < Trades.Count;)
        {
            var t = Trades[i];
            if (!IsOn(t.Symbol, underlying)) { i++; continue; }
            var lng = t.Side == 1;
            if (t.Sl is { } sl && (lng ? price <= sl : price >= sl)) Exit(t, t.Qty, price, us, ExitReason.Sl);
            else if (t.Tp is { } tp && (lng ? price >= tp : price <= tp)) Exit(t, t.Qty, price, us, ExitReason.Tp);
            else { i++; continue; }
            changed = true;
        }
        for (var i = 0; i < Orders.Count;)
        {
            var o = Orders[i];
            if (IsOn(o.Symbol, underlying) && Triggered(o, price, price))
            {
                Orders.RemoveAt(i);
                Execute(o, price, us, null);
                changed = true;
            }
            else i++;
        }
        if (changed || (_propRules is not null && PropAfter(us))) Commit(us);
    }

    /// <summary>
    /// Cała świeca M1, gdy brak ticków. Konserwatywnie: SL i TP w jednej świecy = SL; luka przez poziom = fill po otwarciu;
    /// na świecy wejścia może trafić tylko SL. Fille stemplowane początkiem minuty (marker na tej świecy), znane od jej końca.
    /// </summary>
    public void OnBar(string underlying, in M1Bar bar)
    {
        var t0 = bar.Time * 1_000_000L;
        var known = t0 + 60_000_000L;
        var changed = _propRules is not null && PropBefore(t0);
        _clock = known;
        for (var i = 0; i < Trades.Count;)
        {
            var t = Trades[i];
            if (!IsOn(t.Symbol, underlying)) { i++; continue; }
            var lng = t.Side == 1;
            var slGap = t.Sl is { } s1 && (lng ? bar.Open <= s1 : bar.Open >= s1);
            var tpGap = t.Tp is { } p1 && (lng ? bar.Open >= p1 : bar.Open <= p1);
            if (slGap) Exit(t, t.Qty, bar.Open, t0, ExitReason.Sl);
            else if (tpGap) Exit(t, t.Qty, bar.Open, t0, ExitReason.Tp);
            else if (t.Sl is { } s2 && (lng ? bar.Low <= s2 : bar.High >= s2)) Exit(t, t.Qty, s2, t0, ExitReason.Sl);
            else if (t.Tp is { } p2 && (lng ? bar.High >= p2 : bar.Low <= p2)) Exit(t, t.Qty, p2, t0, ExitReason.Tp);
            else { i++; continue; }
            changed = true;
        }
        for (var i = 0; i < Orders.Count;)
        {
            var o = Orders[i];
            if (!IsOn(o.Symbol, underlying) || !Triggered(o, bar.Low, bar.High)) { i++; continue; }
            Orders.RemoveAt(i);
            var gap = Triggered(o, bar.Open, bar.Open);
            Execute(o, gap ? bar.Open : o.Price!.Value, t0, bar);
            changed = true;
        }
        _marks[Instrument.Canonical(underlying)] = (bar.Close, known);
        if (changed || (_propRules is not null && PropAfter(known))) Commit(known);
    }

    // ---- wnętrze ----

    private bool IsOn(string symbol, string underlying) =>
        string.Equals(symbol, underlying, StringComparison.OrdinalIgnoreCase) || string.Equals(_spec(symbol).Underlying, Instrument.Canonical(underlying), StringComparison.OrdinalIgnoreCase);

    /// <summary>Fill: najpierw zmniejsza trade'y przeciwnej strony (FIFO), reszta otwiera nowy trade.</summary>
    private void Execute(SimOrder o, double price, long us, M1Bar? bar)
    {
        if (o.Type != OrderType.Limit) price += o.Side * Slip(o.Symbol);   // market i stop: poślizg przeciw nam (limit — bez)
        var qty = o.Qty;
        foreach (var t in Trades.Where(v => string.Equals(v.Symbol, o.Symbol, StringComparison.OrdinalIgnoreCase) && v.Side != o.Side).ToList())
        {
            if (qty == 0) break;
            var n = Math.Min(qty, t.Qty);
            Exit(t, n, price, us, ExitReason.Reverse);
            qty -= n;
        }
        if (qty == 0) return;
        var commission = _spec(o.Symbol).Commission * qty;
        Balance -= commission;
        var fillId = "f" + _nextId++;
        var nt = new SimTrade { Id = "t" + _nextId++, Symbol = o.Symbol, Side = o.Side, Qty = qty, Entry = price, EntryUs = us, Sl = o.Sl, Tp = o.Tp, InitialSl = o.Sl, EntryCommission = commission, EntryFillId = fillId };
        Trades.Add(nt);
        Fills.Add(new SimFill { Id = fillId, Symbol = o.Symbol, TradeId = nt.Id, Side = o.Side, Qty = qty, Price = price, TimeUs = us, IsEntry = true });
        // świeca wejścia bez ticków: kolejność w świecy nieznana — zakładamy, że stop padł po wejściu
        if (bar is { } b && nt.Sl is { } sl && (nt.Side == 1 ? b.Low <= sl : b.High >= sl)) Exit(nt, nt.Qty, sl, us, ExitReason.Sl);
    }

    /// <summary>Zamyka qty tradu.</summary>
    private void Exit(SimTrade t, int qty, double price, long us, ExitReason reason)
    {
        if (reason is ExitReason.Sl or ExitReason.Manual) price -= t.Side * Slip(t.Symbol);   // stop i zamknięcie rynkowe: poślizg (TP = limit — bez)
        var spec = _spec(t.Symbol);
        var pv = spec.PointValue;
        var entryCommission = t.EntryCommission * qty / t.Qty;
        var exitCommission = spec.Commission * qty;
        var gross = (price - t.Entry) * t.Side * qty * pv;
        var pnl = gross - entryCommission - exitCommission;
        Balance += gross - exitCommission; // prowizja za wejście zapłacona przy wejściu
        double? risk = t.InitialSl is { } isl ? Math.Abs(t.Entry - isl) * qty * pv : null;
        var fillId = "f" + _nextId++;
        History.Add(new ClosedTrade
        {
            Id = "c" + _nextId++, TradeId = t.Id, Symbol = t.Symbol, Side = t.Side, Qty = qty, Entry = t.Entry, EntryUs = t.EntryUs,
            Exit = price, ExitUs = us, Reason = reason, Pnl = pnl, Commission = entryCommission + exitCommission,
            RiskUsd = risk, R = risk is { } rk && rk > Eps ? pnl / rk : null, EntryFillId = t.EntryFillId, ExitFillId = fillId,
            Sl = t.Sl, Tp = t.Tp, InitialSl = t.InitialSl,
        });
        Fills.Add(new SimFill { Id = fillId, Symbol = t.Symbol, TradeId = t.Id, Side = -t.Side, Qty = qty, Price = price, TimeUs = us, IsEntry = false });
        t.EntryCommission -= entryCommission;
        t.Qty -= qty;
        if (t.Qty == 0) Trades.Remove(t);
    }

    private SimState Snapshot() => new()
    {
        Balance = Balance, Orders = Orders.Select(o => o.Clone()).ToList(), Trades = Trades.Select(x => x.Clone()).ToList(),
        HistoryLen = History.Count, FillsLen = Fills.Count, Prop = _prop?.Clone(),
    };

    private static SimState CloneState(SimState s) => new()
    {
        Balance = s.Balance, Orders = s.Orders.Select(o => o.Clone()).ToList(), Trades = s.Trades.Select(x => x.Clone()).ToList(),
        HistoryLen = s.HistoryLen, FillsLen = s.FillsLen, Prop = s.Prop?.Clone(),
    };

    private void Commit(long at)
    {
        _clock = Math.Max(_clock, at);
        if (_propRules is not null) PropAfter(_clock);
        _journal.Add(new JournalEntry { At = _clock, State = Snapshot() });
        Emit();
    }

    private void Emit()
    {
        Version++;
        Changed?.Invoke();
    }

    /// <summary>Czy zlecenie oczekujące wyzwala się gdziekolwiek w przedziale [low, high].</summary>
    private static bool Triggered(SimOrder o, double low, double high)
    {
        var p = o.Price!.Value;
        return o.Type switch
        {
            OrderType.Limit => o.Side == 1 ? low <= p : high >= p,
            OrderType.Stop => o.Side == 1 ? high >= p : low <= p,
            _ => false,
        };
    }

    /// <summary>SL po stronie straty, TP po stronie zysku względem ceny odniesienia.</summary>
    private static void ValidateBrackets(int side, double reference, double? sl, double? tp, string where = "the entry")
    {
        if (sl is { } s && (side == 1 ? s >= reference : s <= reference)) throw new BrokerException($"SL on the wrong side of {where}");
        if (tp is { } t && (side == 1 ? t <= reference : t >= reference)) throw new BrokerException($"TP on the wrong side of {where}");
    }
}
