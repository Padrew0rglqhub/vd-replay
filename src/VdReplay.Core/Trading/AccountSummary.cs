namespace VdReplay.Core.Trading;

/// <summary>
/// Account overview konta SIM (spec 05 §12 w wersji symulatora): tylko pola, które SIM naprawdę ma — bez marży, kredytu, swapów.
/// Ryzyko = strata, gdyby wszystkie SL otwartych trade'ów zostały trafione (SL w zysku = 0); prowizje = zamknięte + wejścia otwartych.
/// </summary>
public sealed record AccountSummary(
    double StartBalance, double Balance, double Equity, double OpenPnl, double RealizedPnl, double DayPnl,
    int Positions, int OpenTrades, int Orders, double RiskUsd, int UnprotectedTrades, double Commissions, int ClosedTrades)
{
    public static AccountSummary Of(SimBroker b)
    {
        double risk = 0, comm = 0; var naked = 0;
        foreach (var t in b.Trades)
        {
            comm += t.EntryCommission;
            if (t.Sl is { } sl) risk += Math.Max(0, (t.Entry - sl) * t.Side) * t.Qty * b.PointValue(t.Symbol);
            else naked++;
        }
        foreach (var h in b.History) comm += h.Commission;
        var positions = b.Trades.Select(t => t.Symbol.ToUpperInvariant()).Distinct().Count(s => b.Position(s).Qty != 0);
        return new AccountSummary(b.StartBalance, b.Balance, b.Equity, b.Unrealized, b.Realized,
            SimStats.DayPnl(b.History, b.Clock) + b.Unrealized, positions, b.Trades.Count, b.Orders.Count, risk, naked, comm, b.History.Count);
    }
}
