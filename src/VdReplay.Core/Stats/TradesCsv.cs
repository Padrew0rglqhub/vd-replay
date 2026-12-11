using System.Globalization;
using System.Text;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Stats;

/// <summary>Eksport trade'ów sesji do CSV (dashboard → Export): jeden wiersz na zamknięcie, jak w trades.json, separator przecinek, kropka dziesiętna.</summary>
public static class TradesCsv
{
    public static readonly string[] Header =
        ["id", "tradeId", "symbol", "underlying", "side", "qty", "entry", "exit", "sl", "tp", "initialSl", "reason", "pnl", "r", "riskUsd", "commission",
         "entryUtc", "exitUtc", "entryLocal", "exitLocal", "durationSec", "note"];

    public static string Of(TradesExport e)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Header));
        foreach (var t in e.Trades)
        {
            string N(double? v) => v is { } x ? x.ToString("0.########", CultureInfo.InvariantCulture) : "";
            sb.AppendLine(string.Join(",", new[]
            {
                Q(t.Id), Q(t.TradeId), Q(t.Symbol), Q(t.Underlying), Q(t.Side), t.Qty.ToString(CultureInfo.InvariantCulture), N(t.Entry), N(t.Exit), N(t.Sl), N(t.Tp), N(t.InitialSl),
                Q(t.Reason), N(t.Pnl), N(t.R), N(t.RiskUsd), N(t.Commission), Q(t.EntryUtc), Q(t.ExitUtc), Q(t.EntryLocal), Q(t.ExitLocal), N(t.DurationSec), Q(t.Note),
            }));
        }
        return sb.ToString();
    }

    /// <summary>Pole CSV: w cudzysłowie, gdy ma przecinek, cudzysłów albo nową linię (cudzysłów podwojony).</summary>
    public static string Q(string? s)
    {
        s ??= "";
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
