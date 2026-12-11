using System.Globalization;

namespace VdReplay.Core.Trading;

// Logika BRAIN Trade Panel (port z VDterminal: BrainMath / BrainProposal / BrainTradeEngine) przepięta na SimBroker. Bez widoku.

/// <summary>Rachunki panelu: strata na kontrakt (ticki × wartość ticka), kontrakty z ryzyka, podział celów (metoda największej reszty).</summary>
public static class Sizing
{
    public static double MoneyPerContract(ContractSpec s, double from, double to) => Math.Round(Math.Abs(to - from) / s.TickSize, 6) * s.TickValue;

    public static double RiskAmount(bool percent, double risk, double balance) => !percent ? risk : balance > 0 ? balance * risk / 100.0 : 0;

    /// <summary>Kontrakty = ⌊ryzyko / strata na kontrakt⌋, przycięte sufitem (0 = bez sufitu); nigdy ujemne.</summary>
    public static int Contracts(ContractSpec s, double entry, double sl, double riskAmount, int cap)
    {
        if (double.IsNaN(entry) || double.IsNaN(sl) || entry == sl) return 0;
        var loss = MoneyPerContract(s, entry, sl);
        if (loss <= 0) return 0;
        var n = Math.Floor(riskAmount / loss + 1e-9);
        if (cap > 0) n = Math.Min(n, cap);
        return (int)Math.Max(0, n);
    }

    /// <summary>Wagi celów w %: ręczne (znormalizowane do 100) albo po równo.</summary>
    public static double[] Weights(int count, IReadOnlyList<double>? manual)
    {
        if (count <= 0) return [];
        var w = new double[count];
        if (manual is null || manual.Count != count || manual.Sum() <= 0) { Array.Fill(w, 100.0 / count); return w; }
        var sum = manual.Sum();
        for (var i = 0; i < count; i++) w[i] = manual[i] / sum * 100.0;
        return w;
    }

    /// <summary>Rozdziela <paramref name="total"/> kontraktów wg procentów tak, by suma = total.</summary>
    public static int[] Distribute(int total, IReadOnlyList<double> percent)
    {
        var n = percent.Count;
        var q = new int[n]; var rest = new double[n]; var given = 0;
        for (var i = 0; i < n; i++)
        {
            var exact = total * percent[i] / 100.0;
            q[i] = (int)Math.Floor(exact + 1e-9); rest[i] = exact - q[i]; given += q[i];
        }
        var order = Enumerable.Range(0, n).OrderByDescending(i => rest[i]).ToArray();
        for (var k = 0; k < total - given && k < n; k++) q[order[k]]++;
        return q;
    }

    /// <summary>Cena z tyloma miejscami po przecinku, ile ma tick (0,25 → 2, 0,1 → 1).</summary>
    public static string FormatPrice(ContractSpec s, double p) => p.ToString("F" + Decimals(s.TickSize), CultureInfo.InvariantCulture);
    public static int Decimals(double tick) { var d = 0; while (d < 6 && Math.Abs(tick * Math.Pow(10, d) - Math.Round(tick * Math.Pow(10, d))) > 1e-9) d++; return d; }
    public static string Money(double v) => (v < 0 ? "-$" : "$") + Math.Abs(v).ToString("#,0", CultureInfo.InvariantCulture);
    public static string MoneySigned(double v) => (v < 0 ? "-$" : "+$") + Math.Abs(v).ToString("#,0.00", CultureInfo.InvariantCulture);
}

public enum ProposalLine { Entry, Sl, Tp }

/// <summary>Policzone liczby propozycji (panel i plakietki na wykresie).</summary>
public sealed record ProposalView(int Contracts, double Risk, double Target, double Rr, int[] TargetQty, IReadOnlyList<(ProposalLine Kind, int Index, double Price, string Text)> Lines);

/// <summary>
/// Propozycja pozycji (BRAIN „Position Tool”): wejście, SL i do 5 celów, przeciągane myszą. LONG/SHORT niczego nie składa — tylko tworzy propozycję.
/// Wejście „zakotwiczone” jedzie za ceną (MKT); ręczne przeciągnięcie wejścia przesuwa CAŁĄ pozycję i robi z niej zlecenie z ceną (LMT).
/// </summary>
public sealed class TradeProposal
{
    public const int MaxTargets = 5;
    private readonly List<double> _targets = [];
    private readonly List<double> _manual = [];

    public ContractSpec? Spec { get; private set; }
    public int Side { get; private set; }
    public double Entry { get; private set; } = double.NaN;
    public double Sl { get; private set; } = double.NaN;
    public bool Anchored { get; private set; } = true;
    public IReadOnlyList<double> Targets => _targets;
    public bool ManualSplit { get; private set; }
    public bool Active => Side != 0 && Spec is not null && !double.IsNaN(Entry) && !double.IsNaN(Sl);
    public bool IsLong => Side == 1;
    public event Action? Changed;

    public double Round(double p) => Contracts.RoundToTick(p, Spec?.TickSize ?? 0.25);

    public void Start(ContractSpec spec, int side, double price, int stopTicks = 40, double targetR = 2)
    {
        if (double.IsNaN(price) || price <= 0) return;
        Spec = spec; Side = side; Anchored = true;
        var d = stopTicks * spec.TickSize;
        Entry = Round(price);
        Sl = Round(side == 1 ? Entry - d : Entry + d);
        _targets.Clear();
        _targets.Add(Round(side == 1 ? Entry + d * targetR : Entry - d * targetR));
        ManualSplit = false; _manual.Clear();
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (Side == 0 && _targets.Count == 0) return;
        Side = 0; Entry = Sl = double.NaN; Anchored = true; _targets.Clear(); ManualSplit = false; _manual.Clear();
        Changed?.Invoke();
    }

    /// <summary>Wejście zakotwiczone jedzie za ceną rynku; SL i cele stoją.</summary>
    public void Follow(double market)
    {
        if (!Active || !Anchored || double.IsNaN(market) || market <= 0) return;
        var p = Round(market);
        if (Math.Abs(p - Entry) < 1e-9) return;
        Entry = p;
        Changed?.Invoke();
    }

    /// <summary>Przeciągnięcie wejścia: przesuwa całą pozycję (odległości SL/TP zostają) i robi z niej zlecenie z ceną.</summary>
    public void MoveEntry(double price)
    {
        if (!Active || double.IsNaN(price)) return;
        var p = Round(price); var d = p - Entry;
        if (Math.Abs(d) < 1e-9 && !Anchored) return;
        Entry = p; Sl = Round(Sl + d);
        for (var i = 0; i < _targets.Count; i++) _targets[i] = Round(_targets[i] + d);
        Anchored = false;
        Changed?.Invoke();
    }

    public bool MoveSl(double price)
    {
        if (!Active || double.IsNaN(price)) return false;
        var p = Round(price);
        if (IsLong ? p >= Entry : p <= Entry) return false;
        Sl = p; Changed?.Invoke(); return true;
    }

    public bool MoveTarget(int i, double price)
    {
        if (!Active || i < 0 || i >= _targets.Count || double.IsNaN(price)) return false;
        var p = Round(price);
        if (IsLong ? p <= Entry : p >= Entry) return false;
        _targets[i] = p; Changed?.Invoke(); return true;
    }

    /// <summary>Kolejny cel o 1R dalej niż ostatni (maks. 5).</summary>
    public bool AddTarget()
    {
        if (!Active || _targets.Count >= MaxTargets) return false;
        var d = Math.Abs(Entry - Sl);
        var last = _targets.Count > 0 ? _targets[^1] : Entry;
        _targets.Add(Round(IsLong ? last + d : last - d));
        SyncManual(); Changed?.Invoke(); return true;
    }

    public void RemoveTarget(int i)
    {
        if (i < 0 || i >= _targets.Count || _targets.Count == 1) return;
        _targets.RemoveAt(i);
        if (ManualSplit && i < _manual.Count) _manual.RemoveAt(i);
        SyncManual(); Changed?.Invoke();
    }

    public double[] Weights() => Sizing.Weights(_targets.Count, ManualSplit ? _manual : null);

    /// <summary>Suwak celu: pierwsze ruszenie = tryb ręczny (start od równego), waga 1–100, reszta normalizowana do 100.</summary>
    public void SetWeight(int i, double percent)
    {
        if (i < 0 || i >= _targets.Count) return;
        if (!ManualSplit) { _manual.Clear(); for (var k = 0; k < _targets.Count; k++) _manual.Add(100.0 / _targets.Count); ManualSplit = true; }
        SyncManual();
        _manual[i] = Math.Clamp(percent, 1, 100);
        Changed?.Invoke();
    }

    public void ResetSplit() { ManualSplit = false; _manual.Clear(); Changed?.Invoke(); }

    private void SyncManual()
    {
        if (!ManualSplit) return;
        var avg = _manual.Count > 0 ? _manual.Average() : 100.0 / Math.Max(1, _targets.Count);
        while (_manual.Count < _targets.Count) _manual.Add(avg);
        while (_manual.Count > _targets.Count) _manual.RemoveAt(_manual.Count - 1);
    }

    /// <summary>Liczby i plakietki dla ryzyka (kwota) i sufitu kontraktów.</summary>
    public ProposalView? Describe(double riskAmount, int cap)
    {
        if (!Active || Spec is not { } s) return null;
        var n = Sizing.Contracts(s, Entry, Sl, riskAmount, cap);
        var risk = n > 0 ? Sizing.MoneyPerContract(s, Entry, Sl) * n : 0;
        var w = Weights();
        var qty = n > 0 ? Sizing.Distribute(n, w) : new int[_targets.Count];
        double target = 0;
        for (var i = 0; i < _targets.Count; i++) target += Sizing.MoneyPerContract(s, Entry, _targets[i]) * n * (w[i] / 100.0);
        var rr = risk > 0 ? target / risk : 0;
        var lines = new List<(ProposalLine, int, double, string)>
        {
            (ProposalLine.Entry, 0, Entry, (IsLong ? "LONG " : "SHORT ") + (Anchored ? "MKT " : "LMT ") + Sizing.FormatPrice(s, Entry) + (n > 0 ? $" · {n} {s.Symbol}" : "")),
            (ProposalLine.Sl, 0, Sl, "SL " + Sizing.FormatPrice(s, Sl) + (n > 0 ? " · -" + Sizing.Money(risk) : "")),
        };
        for (var i = 0; i < _targets.Count; i++)
        {
            var money = Sizing.MoneyPerContract(s, Entry, _targets[i]) * qty[i];
            lines.Add((ProposalLine.Tp, i, _targets[i], "TP" + (_targets.Count > 1 ? (i + 1).ToString(CultureInfo.InvariantCulture) : "") + " " + Sizing.FormatPrice(s, _targets[i]) + (n > 0 ? $" · +{Sizing.Money(money)} · {qty[i]}" : "")));
        }
        return new ProposalView(n, risk, target, rr, qty, lines);
    }
}

/// <summary>Ustawienia panelu (zapis w ustawieniach aplikacji). Sufit kontraktów TRADE = 10 (po incydencie z myszą z 22.07).</summary>
public sealed class TradeSettings
{
    public bool Percent { get; set; }
    public double Risk { get; set; } = 200;
    public double[] Tiles { get; set; } = [100, 150, 200, 300, 400];
    public double[] TilesPercent { get; set; } = [0.25, 0.5, 1, 1.5, 2];
    public int MaxContracts { get; set; } = 10;
    public int QuickQuantity { get; set; } = 1;
    /// <summary>Tryb prop: linia podłogi drawdownu na wykresie przy otwartej pozycji (domyślnie wył.).</summary>
    public bool PropFloorLine { get; set; }
    public double[] CurrentTiles => Percent ? TilesPercent : Tiles;
}

public enum QuickPrice { Ask, Bid, Market }
public sealed record DeskResult(bool Ok, string Message);

/// <summary>Wiersz listy zleceń panelu: wejście (LMT / STP) albo ochrona otwartego trade'u (SL / TP). LevelId = id do przesuwania (wykres, DOM).</summary>
public sealed record OrderRow(string LevelId, string Kind, int Side, double Price, int Qty, string Text, string Amount);

public enum LevelKind { ProposalEntry, ProposalSl, ProposalTp, OrderEntry, OrderSl, OrderTp, PositionEntry, PositionSl, PositionTp }

/// <summary>Linia na wykresie / drabince: rodzaj, cena, plakietka, id poziomów do przesunięcia (puste = nieprzesuwalna). Pnl = otwarty P/L (wejście pozycji).</summary>
public sealed record LevelLine(LevelKind Kind, double Price, string Text, IReadOnlyList<string> Ids, int Side, double Pnl = 0);

public enum BoxKind { Proposal, Order, Position, Closed }

/// <summary>Poziom pudełka: cena, plakietka, id do przeciągania (puste = nieprzesuwalny), krzyżyk = usuwalny.</summary>
public sealed record BoxLevel(LevelKind Kind, double Price, string Text, IReadOnlyList<string> Ids, bool Removable = false);

/// <summary>
/// Pudełko w stylu Price targets: strefa ryzyka entry↔najdalszy SL, strefa celu entry↔najdalszy TP, plakietki per poziom. StartUs = 0 → bieżąca
/// świeca (propozycja); EndUs = 0 → bieżąca świeca (rośnie z replayem). Head = plakietka przy wejściu (P/L, wynik).
/// </summary>
public sealed record TradeBox(BoxKind Kind, int Side, long StartUs, long EndUs, BoxLevel Entry, IReadOnlyList<BoxLevel> Stops, IReadOnlyList<BoxLevel> Targets, string Head, double Pnl);

/// <summary>
/// Akcje Trade panelu na symulatorze. TRADE: kontrakty z ryzyka i SL (sufit), wejście MKT (zakotwiczone) albo z ceną; każdy cel = osobne zlecenie
/// z własnym SL/TP (w SIM każdy fill to osobny trade), SL/TP działają dopiero po otwarciu. Bezpiecznik: poziom &gt; 10% od wejścia = odmowa.
/// Blokady 60 s z BRAIN tu nie ma (replay — patrz raport).
/// </summary>
public sealed class TradeDesk(SimBroker broker, TradeSettings settings)
{
    public const double MaxDistance = 0.10;
    public SimBroker Broker { get; } = broker;
    public TradeSettings Settings { get; } = settings;
    public double RiskAmount => Sizing.RiskAmount(Settings.Percent, Settings.Risk, Broker.Balance);

    private static DeskResult Ok(string m) => new(true, m);
    private static DeskResult Fail(string m) => new(false, m);

    private IEnumerable<SimTrade> TradesOf(string c) => Broker.Trades.Where(t => string.Equals(t.Symbol, c, StringComparison.OrdinalIgnoreCase));

    public DeskResult Trade(TradeProposal p)
    {
        if (!p.Active || p.Spec is not { } s) return Fail("Pick LONG / SHORT and set entry and SL on the chart");
        var view = p.Describe(RiskAmount, Settings.MaxContracts);
        if (view is null || view.Contracts <= 0) return Fail("0 contracts - SL too far for this risk");
        foreach (var lvl in p.Targets.Append(p.Sl))
            if (Math.Abs(lvl - p.Entry) / p.Entry > MaxDistance)
                return Fail($"REJECTED: level {Sizing.FormatPrice(s, lvl)} is >10% from the entry {Sizing.FormatPrice(s, p.Entry)}");
        if (!Broker.TryGetMark(s.Symbol, out var mark, out var markUs)) return Fail("No price yet - start the replay");
        var total = Settings.MaxContracts > 0 ? Math.Min(view.Contracts, Settings.MaxContracts) : view.Contracts;
        // tryb prop: cała paczka (wszystkie cele) sprawdzona przed pierwszym zleceniem — bez połowy bracketu
        if (Broker.PropRejectReason(s.Symbol, p.Side, total, Math.Max(Broker.Clock, markUs)) is { } why) return Fail("Rejected: " + why);
        var type = OrderType.Market;
        double? price = null;
        if (!p.Anchored)
        {
            price = p.Entry;
            // przeciągnięte wejście po stronie pasywnej = LMT; po aktywnej (wybicie) = STP — w SIM limit po złej stronie byłby marketem
            type = (p.IsLong ? p.Entry <= mark : p.Entry >= mark) ? OrderType.Limit : OrderType.Stop;
        }
        int[] qty = p.Targets.Count > 1 ? Sizing.Distribute(total, p.Weights()) : [total];
        var sent = 0;
        try
        {
            for (var i = 0; i < qty.Length; i++)
            {
                if (qty[i] <= 0) continue;
                Broker.PlaceOrder(s.Symbol, p.Side, type, qty[i], price, p.Sl, p.Targets.Count > 0 ? p.Targets[i] : null);
                sent += qty[i];
            }
        }
        catch (BrokerException ex) { return Fail("Rejected: " + ex.Message); }
        p.Clear();
        return Ok(type == OrderType.Market ? $"Filled: {sent} {s.Symbol} + SL/TP" : $"{(type == OrderType.Limit ? "Limit" : "Stop")} {sent} {s.Symbol} - SL/TP after the fill");
    }

    /// <summary>Szybkie wejście: ilość ręczna (nie z ryzyka). ASK/BID = limit po ostatniej cenie (brak księgi — patrz raport), MKT = rynkowe.</summary>
    public DeskResult QuickEntry(string contract, int side, QuickPrice how, int qty)
    {
        if (qty <= 0) return Fail("Quantity must be greater than zero");
        if (!Broker.TryGetMark(contract, out var mark, out _)) return Fail("No price yet - start the replay");
        try
        {
            if (how == QuickPrice.Market) { Broker.PlaceOrder(contract, side, OrderType.Market, qty); return Ok($"{(side == 1 ? "Bought" : "Sold")} {qty} {contract} MKT"); }
            Broker.PlaceOrder(contract, side, OrderType.Limit, qty, mark);
            return Ok($"{(side == 1 ? "Buy" : "Sell")} limit {qty} @ {Sizing.FormatPrice(Broker.Spec(contract), mark)}");
        }
        catch (BrokerException ex) { return Fail(ex.Message); }
    }

    /// <summary>Klik w drabinkę / wykres: limit po stronie pasywnej, stop po aktywnej.</summary>
    /// <summary>Rodzaj zlecenia z ceną (DOM, menu wykresu): kupno poniżej / sprzedaż powyżej bieżącej ceny = limit, w drugą stronę = stop (cena równa = limit).</summary>
    public static OrderType KindAt(int side, double price, double mark) => (side == 1 ? price <= mark : price >= mark) ? OrderType.Limit : OrderType.Stop;

    public DeskResult PlaceAt(string contract, int side, double price, int qty)
    {
        if (!Broker.TryGetMark(contract, out var mark, out _)) return Fail("No price yet - start the replay");
        var type = KindAt(side, price, mark);
        try { Broker.PlaceOrder(contract, side, type, qty, price); }
        catch (BrokerException ex) { return Fail(ex.Message); }
        return Ok($"{(side == 1 ? "Buy" : "Sell")} {(type == OrderType.Limit ? "limit" : "stop")} {qty} @ {Sizing.FormatPrice(Broker.Spec(contract), price)}");
    }

    /// <summary>Zamyka 25 / 50 / 75% pozycji (pełne kontrakty, min. 1) — najpierw trade'y z najdalszym TP (bliższe cele zostają).</summary>
    public DeskResult ClosePart(string contract, double share)
    {
        var trades = TradesOf(contract).ToList();
        var q = trades.Sum(t => t.Qty);
        if (q == 0) return Fail("No position to close");
        var close = (int)Math.Floor(q * share + 1e-9);
        if (close < 1) close = 1;
        var left = close;
        foreach (var t in trades.OrderByDescending(t => t.Tp is { } tp ? Math.Abs(tp - t.Entry) : double.MaxValue).ToList())
        {
            if (left == 0) break;
            var n = Math.Min(left, t.Qty);
            Broker.CloseTrade(t.Id, n);
            left -= n;
        }
        return Ok($"Closed {close} of {q}");
    }

    /// <summary>SL → cena wejścia dla trade'ów, które mają SL.</summary>
    public DeskResult BreakEven(string contract)
    {
        var trades = TradesOf(contract).Where(t => t.Sl is not null).ToList();
        if (!TradesOf(contract).Any()) return Fail("No position");
        if (trades.Count == 0) return Fail("The position has no stop - nothing to move");
        try { foreach (var t in trades) Broker.ModifyTrade(t.Id, sl: t.Entry); }
        catch (BrokerException) { return Fail("SL → BE not possible: the price is not past the entry"); }
        return Ok("SL → BE " + Sizing.FormatPrice(Broker.Spec(contract), trades[0].Entry));
    }

    public DeskResult Flatten(string contract)
    {
        var any = TradesOf(contract).Any() || Broker.Orders.Any(o => string.Equals(o.Symbol, contract, StringComparison.OrdinalIgnoreCase));
        if (!any) return Fail("Nothing to flatten");
        Broker.Flatten(contract);
        return Ok("Flat " + contract);
    }

    /// <summary>Reverse: anuluje zlecenia kontraktu i składa rynkowe przeciwnej strony o 2× pozycji (FIFO zamyka, reszta otwiera odwrotną).</summary>
    public DeskResult Reverse(string contract)
    {
        var (q, _) = Broker.Position(contract);
        if (q == 0) return Fail("No position to reverse");
        Broker.CancelOrders(contract);
        try { Broker.PlaceOrder(contract, q > 0 ? -1 : 1, OrderType.Market, 2 * Math.Abs(q)); }
        catch (BrokerException ex) { return Fail(ex.Message); }
        return Ok($"Reversed to {(q > 0 ? "SHORT" : "LONG")} {Math.Abs(q)}");
    }

    public DeskResult Cancel(string contract, OrderType? only = null)
    {
        var n = Broker.CancelOrders(contract, only);
        return n > 0 ? Ok($"Cancelled {n}") : Fail("No orders to cancel");
    }

    /// <summary>Usuwa poziom: zlecenie (o:), SL/TP zlecenia (osl:/otp:) albo SL/TP trade'u (sl:/tp:).</summary>
    public DeskResult Remove(string levelId)
    {
        var (k, id) = Split(levelId);
        try
        {
            switch (k)
            {
                case "o": Broker.CancelOrder(id); break;
                case "osl": Broker.ModifyOrder(id, clearSl: true); break;
                case "otp": Broker.ModifyOrder(id, clearTp: true); break;
                case "sl": Broker.ModifyTrade(id, clearSl: true); break;
                case "tp": Broker.ModifyTrade(id, clearTp: true); break;
                default: return Fail("Unknown level");
            }
        }
        catch (BrokerException ex) { return Fail(ex.Message); }
        return Ok("Removed");
    }

    /// <summary>
    /// Przesuwa poziomy (przeciągnięcie na wykresie / drabince). Przesunięcie wejścia zlecenia przesuwa też jego SL/TP.
    /// Bezpiecznik: poziom &gt; 10% od ceny odniesienia = odmowa.
    /// </summary>
    public DeskResult Move(IReadOnlyList<string> ids, double price)
    {
        try
        {
            foreach (var levelId in ids)
            {
                var (k, id) = Split(levelId);
                if (k is "o" or "osl" or "otp")
                {
                    var o = Broker.Orders.FirstOrDefault(v => v.Id == id);
                    if (o is null) continue;
                    var p = Contracts.RoundToTick(price, Broker.Spec(o.Symbol).TickSize);
                    if (Math.Abs(p - o.Price!.Value) / o.Price.Value > MaxDistance) return Fail("REJECTED: level is >10% from the order");
                    if (k == "o")
                    {
                        var d = p - o.Price.Value;
                        Broker.ModifyOrder(id, price: p, sl: o.Sl + d, tp: o.Tp + d);
                    }
                    else if (k == "osl") Broker.ModifyOrder(id, sl: p);
                    else Broker.ModifyOrder(id, tp: p);
                }
                else if (k is "sl" or "tp")
                {
                    var t = Broker.Trades.FirstOrDefault(v => v.Id == id);
                    if (t is null) continue;
                    var p = Contracts.RoundToTick(price, Broker.Spec(t.Symbol).TickSize);
                    if (Math.Abs(p - t.Entry) / t.Entry > MaxDistance) return Fail("REJECTED: level is >10% from the entry");
                    if (k == "sl") Broker.ModifyTrade(id, sl: p); else Broker.ModifyTrade(id, tp: p);
                }
            }
        }
        catch (BrokerException ex) { return Fail(ex.Message); }
        return Ok("Moved");
    }

    private static (string Kind, string Id) Split(string levelId)
    {
        var i = levelId.IndexOf(':');
        return i < 0 ? ("", levelId) : (levelId[..i], levelId[(i + 1)..]);
    }

    /// <summary>Lista zleceń panelu: wejścia oczekujące i ochrona otwartych trade'ów kontraktu.</summary>
    public IReadOnlyList<OrderRow> OrderRows(string contract)
    {
        var s = Broker.Spec(contract);
        var rows = new List<OrderRow>();
        foreach (var o in Broker.Orders.Where(o => string.Equals(o.Symbol, contract, StringComparison.OrdinalIgnoreCase)))
        {
            var kind = o.Type == OrderType.Limit ? "LMT" : "STP";
            rows.Add(new("o:" + o.Id, kind, o.Side, o.Price!.Value, o.Qty, $"{(o.Side == 1 ? "BUY" : "SELL")} {kind} {o.Qty} @ {Sizing.FormatPrice(s, o.Price.Value)}",
                o.Sl is { } sl ? "-" + Sizing.Money(Sizing.MoneyPerContract(s, o.Price.Value, sl) * o.Qty) : ""));
        }
        foreach (var t in TradesOf(contract))
        {
            if (t.Sl is { } sl) rows.Add(new("sl:" + t.Id, "SL", -t.Side, sl, t.Qty, $"SL {t.Qty} @ {Sizing.FormatPrice(s, sl)}", Sizing.MoneySigned((sl - t.Entry) * t.Side * t.Qty * s.PointValue)));
            if (t.Tp is { } tp) rows.Add(new("tp:" + t.Id, "TP", -t.Side, tp, t.Qty, $"TP {t.Qty} @ {Sizing.FormatPrice(s, tp)}", Sizing.MoneySigned((tp - t.Entry) * t.Side * t.Qty * s.PointValue)));
        }
        return rows;
    }

    /// <summary>
    /// Linie dla wykresu / drabinki underlyingu: propozycja, zlecenia z SL/TP, pozycje z SL/TP. Poziomy tego samego rodzaju na tej samej cenie są
    /// sklejane (jedna linia, suma ilości, przeciąganie rusza wszystkie).
    /// </summary>
    public IReadOnlyList<LevelLine> Lines(string underlying, TradeProposal? proposal)
    {
        var res = new List<LevelLine>();
        if (proposal is { Active: true, Spec: { } ps } && string.Equals(ps.Underlying, underlying, StringComparison.OrdinalIgnoreCase)
            && proposal.Describe(RiskAmount, Settings.MaxContracts) is { } v)
        {
            foreach (var (kind, i, price, text) in v.Lines)
                res.Add(new(kind switch { ProposalLine.Entry => LevelKind.ProposalEntry, ProposalLine.Sl => LevelKind.ProposalSl, _ => LevelKind.ProposalTp },
                    price, text, [kind switch { ProposalLine.Entry => "p:e", ProposalLine.Sl => "p:sl", _ => "p:tp" + i }], proposal.Side));
        }
        var groups = new Dictionary<(LevelKind, double, string, string), (List<string> Ids, int Qty, int Side, double Money)>();
        void Add(LevelKind k, double price, string sym, string id, int qty, int side, double money, string tag = "")
        {
            var key = (k, Math.Round(price, 8), sym, tag);
            if (!groups.TryGetValue(key, out var g)) g = ([], 0, side, 0);
            g.Ids.Add(id); g.Qty += qty; g.Money += money;
            groups[key] = g;
        }
        foreach (var o in Broker.Orders)
        {
            var s = Broker.Spec(o.Symbol);
            if (!string.Equals(s.Underlying, underlying, StringComparison.OrdinalIgnoreCase)) continue;
            Add(LevelKind.OrderEntry, o.Price!.Value, o.Symbol, "o:" + o.Id, o.Qty, o.Side, 0, o.Type == OrderType.Stop ? "STP" : "LMT");
            if (o.Sl is { } sl) Add(LevelKind.OrderSl, sl, o.Symbol, "osl:" + o.Id, o.Qty, o.Side, (sl - o.Price.Value) * o.Side * o.Qty * s.PointValue);
            if (o.Tp is { } tp) Add(LevelKind.OrderTp, tp, o.Symbol, "otp:" + o.Id, o.Qty, o.Side, (tp - o.Price.Value) * o.Side * o.Qty * s.PointValue);
        }
        foreach (var t in Broker.Trades)
        {
            var s = Broker.Spec(t.Symbol);
            if (!string.Equals(s.Underlying, underlying, StringComparison.OrdinalIgnoreCase)) continue;
            Add(LevelKind.PositionEntry, t.Entry, t.Symbol, "t:" + t.Id, t.Qty, t.Side, Broker.TradePnl(t));
            if (t.Sl is { } sl) Add(LevelKind.PositionSl, sl, t.Symbol, "sl:" + t.Id, t.Qty, t.Side, (sl - t.Entry) * t.Side * t.Qty * s.PointValue);
            if (t.Tp is { } tp) Add(LevelKind.PositionTp, tp, t.Symbol, "tp:" + t.Id, t.Qty, t.Side, (tp - t.Entry) * t.Side * t.Qty * s.PointValue);
        }
        foreach (var ((k, price, sym, tag), g) in groups)
        {
            var s = Broker.Spec(sym);
            var px = Sizing.FormatPrice(s, price);
            var text = k switch
            {
                LevelKind.OrderEntry => $"{(g.Side == 1 ? "BUY" : "SELL")} {tag} x{g.Qty} {sym} @ {px}",
                LevelKind.PositionEntry => $"{(g.Side == 1 ? "LONG" : "SHORT")} x{g.Qty} {sym} @ {px} · {Sizing.MoneySigned(g.Money)}",
                LevelKind.OrderSl or LevelKind.PositionSl => $"SL x{g.Qty} @ {px} · {Sizing.MoneySigned(g.Money)}",
                _ => $"TP x{g.Qty} @ {px} · {Sizing.MoneySigned(g.Money)}",
            };
            var ids = k == LevelKind.PositionEntry ? [] : g.Ids;
            res.Add(new(k, price, text, ids, g.Side, k == LevelKind.PositionEntry ? g.Money : 0));
        }
        return res;
    }

    private static string RText(double entry, double stop, double price, int side)
    {
        var risk = Math.Abs(entry - stop);
        return risk > 1e-9 ? " · " + ((price - entry) * side / risk).ToString("0.0", CultureInfo.InvariantCulture) + "R" : "";
    }

    private static string RSigned(double r) => (r >= 0 ? "+" : "") + r.ToString("0.0", CultureInfo.InvariantCulture) + "R";

    /// <summary>Poziomy tej samej ceny sklejone (suma ilości i kwot, wszystkie id); kolejność: od wejścia na zewnątrz.</summary>
    private static List<BoxLevel> Merge(IEnumerable<(double Price, string Id, int Qty, double Money)> items, LevelKind kind, double entry, double stop, int side,
        ContractSpec s, string label, bool movable)
    {
        var res = new List<BoxLevel>();
        var g = items.GroupBy(x => Math.Round(x.Price, 8)).OrderBy(x => Math.Abs(x.Key - entry)).ToList();
        for (var i = 0; i < g.Count; i++)
        {
            var qty = g[i].Sum(x => x.Qty); var money = g[i].Sum(x => x.Money);
            var name = label + (g.Count > 1 && label == "TP" ? (i + 1).ToString(CultureInfo.InvariantCulture) : "");
            var text = $"{name} x{qty} @ {Sizing.FormatPrice(s, g[i].Key)} · {Sizing.MoneySigned(money)}" + (label == "TP" ? RText(entry, stop, g[i].Key, side) : "");
            res.Add(new(kind, g[i].Key, text, movable ? g[i].Select(x => x.Id).ToList() : [], movable));
        }
        return res;
    }

    /// <summary>
    /// Pudełka wykresu underlyingu: propozycja, zlecenia oczekujące, otwarte pozycje i zamknięte trade'y sesji. Trade'y z jednego TRADE (ten sam
    /// kontrakt, strona, cena i czas wejścia) i zlecenia z jednego TRADE (ten sam kontrakt, strona, typ, cena i czas złożenia) = jedno pudełko.
    /// </summary>
    public IReadOnlyList<TradeBox> Boxes(string underlying, TradeProposal? proposal)
    {
        var res = new List<TradeBox>();
        bool Mine(string sym) => string.Equals(Broker.Spec(sym).Underlying, underlying, StringComparison.OrdinalIgnoreCase);
        foreach (var g in Broker.History.Where(h => Mine(h.Symbol)).GroupBy(h => (h.Symbol, h.Side, Math.Round(h.Entry, 8), h.EntryUs)))
        {
            var f = g.First(); var s = Broker.Spec(f.Symbol);
            var pnl = g.Sum(x => x.Pnl); var risk = g.Sum(x => x.RiskUsd ?? 0);
            var stop = f.InitialSl ?? f.Sl ?? f.Entry;
            var stops = g.Where(x => (x.InitialSl ?? x.Sl) is not null).Select(x => (x.InitialSl ?? x.Sl)!.Value).Distinct().Select(p => new BoxLevel(LevelKind.PositionSl, p, "", [])).ToList();
            var tps = g.Where(x => x.Tp is not null).Select(x => x.Tp!.Value).Distinct().Select(p => new BoxLevel(LevelKind.PositionTp, p, "", [])).ToList();
            var head = $"{(f.Side == 1 ? "LONG" : "SHORT")} x{g.Sum(x => x.Qty)} {f.Symbol} · {Sizing.MoneySigned(pnl)}" + (risk > 1e-9 ? " · " + RSigned(pnl / risk) : "");
            res.Add(new(BoxKind.Closed, f.Side, f.EntryUs, g.Max(x => x.ExitUs), new(LevelKind.PositionEntry, f.Entry, head, []), stops, tps, head, pnl));
        }
        foreach (var g in Broker.Orders.Where(o => Mine(o.Symbol)).GroupBy(o => (o.Symbol, o.Side, o.Type, Math.Round(o.Price!.Value, 8), o.PlacedUs)))
        {
            var f = g.First(); var s = Broker.Spec(f.Symbol); var e = f.Price!.Value;
            var stop = g.FirstOrDefault(x => x.Sl is not null)?.Sl ?? e;
            var stops = Merge(g.Where(x => x.Sl is not null).Select(x => (x.Sl!.Value, "osl:" + x.Id, x.Qty, (x.Sl!.Value - e) * x.Side * x.Qty * s.PointValue)), LevelKind.OrderSl, e, stop, f.Side, s, "SL", true);
            var tps = Merge(g.Where(x => x.Tp is not null).Select(x => (x.Tp!.Value, "otp:" + x.Id, x.Qty, (x.Tp!.Value - e) * x.Side * x.Qty * s.PointValue)), LevelKind.OrderTp, e, stop, f.Side, s, "TP", true);
            var text = $"{(f.Side == 1 ? "BUY" : "SELL")} {(f.Type == OrderType.Stop ? "STP" : "LMT")} x{g.Sum(x => x.Qty)} {f.Symbol} @ {Sizing.FormatPrice(s, e)}";
            res.Add(new(BoxKind.Order, f.Side, f.PlacedUs, 0, new(LevelKind.OrderEntry, e, text, g.Select(x => "o:" + x.Id).ToList(), true), stops, tps, text, 0));
        }
        foreach (var g in Broker.Trades.Where(t => Mine(t.Symbol)).GroupBy(t => (t.Symbol, t.Side, Math.Round(t.Entry, 8), t.EntryUs)))
        {
            var f = g.First(); var s = Broker.Spec(f.Symbol); var e = f.Entry;
            var stop = f.InitialSl ?? f.Sl ?? e;
            var stops = Merge(g.Where(x => x.Sl is not null).Select(x => (x.Sl!.Value, "sl:" + x.Id, x.Qty, (x.Sl!.Value - e) * x.Side * x.Qty * s.PointValue)), LevelKind.PositionSl, e, stop, f.Side, s, "SL", true);
            var tps = Merge(g.Where(x => x.Tp is not null).Select(x => (x.Tp!.Value, "tp:" + x.Id, x.Qty, (x.Tp!.Value - e) * x.Side * x.Qty * s.PointValue)), LevelKind.PositionTp, e, stop, f.Side, s, "TP", true);
            var pnl = g.Sum(Broker.TradePnl);
            var risk = g.Sum(x => Math.Abs(e - (x.InitialSl ?? x.Sl ?? e)) * x.Qty * s.PointValue);
            var text = $"{(f.Side == 1 ? "LONG" : "SHORT")} x{g.Sum(x => x.Qty)} {f.Symbol} @ {Sizing.FormatPrice(s, e)} · {Sizing.MoneySigned(pnl)}" + (risk > 1e-9 ? " · " + RSigned(pnl / risk) : "");
            res.Add(new(BoxKind.Position, f.Side, f.EntryUs, 0, new(LevelKind.PositionEntry, e, text, []), stops, tps, text, pnl));
        }
        if (proposal is { Active: true, Spec: { } ps } && string.Equals(ps.Underlying, underlying, StringComparison.OrdinalIgnoreCase)
            && proposal.Describe(RiskAmount, Settings.MaxContracts) is { } v)
        {
            BoxLevel? entry = null; var stops = new List<BoxLevel>(); var tps = new List<BoxLevel>();
            foreach (var (kind, i, price, text) in v.Lines)
                switch (kind)
                {
                    case ProposalLine.Entry: entry = new(LevelKind.ProposalEntry, price, text + (v.Rr > 0 ? " · R:R " + v.Rr.ToString("0.00", CultureInfo.InvariantCulture) : ""), ["p:e"]); break;
                    case ProposalLine.Sl: stops.Add(new(LevelKind.ProposalSl, price, text, ["p:sl"])); break;
                    default: tps.Add(new(LevelKind.ProposalTp, price, text + RText(proposal.Entry, proposal.Sl, price, proposal.Side), ["p:tp" + i], proposal.Targets.Count > 1)); break;
                }
            res.Add(new(BoxKind.Proposal, proposal.Side, 0, 0, entry!, stops, tps, entry!.Text, 0));
        }
        return res;
    }
}
