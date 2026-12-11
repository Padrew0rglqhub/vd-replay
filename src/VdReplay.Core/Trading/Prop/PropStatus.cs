using System.Globalization;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Trading.Prop;

public enum PropPhase { Active, Locked, Passed, Failed }

/// <summary>
/// Pasek statusu propa w liczbach (UI, MCP, trades.json): odległość do max loss i podłoga, zostały dzienny limit, postęp do celu,
/// dni X/min, consistency, status. <see cref="Warn"/> = któryś bufor &lt; 25%.
/// </summary>
public sealed record PropStatus(
    PropPhase Phase, string StatusText, long? LockUntilUs, bool Passed,
    double? Floor, double? ToMaxLoss, double? MaxLoss,
    double? DailyLeft, double? DailyLimit,
    double Profit, double? Target,
    int Days, int? MinDays,
    double? BestDayPercent, double? ConsistencyLimit, bool ConsistencyOk,
    bool Warn)
{
    public const double WarnShare = 0.25;

    public static PropStatus? Of(SimBroker b)
    {
        if (b.PropRules is not { } r || b.Prop is not { } p) return null;
        var eq = b.Equity;
        double? floor = b.PropFloor, toMl = floor is { } f ? Math.Max(0, eq - f) : null;
        double? dailyLeft = r.DailyLossLimit is { } dll ? Math.Max(0, dll + b.PropDayPnl) : null;
        if (p.LockUntilUs is not null && dailyLeft is not null) dailyLeft = 0;
        var (best, total) = b.PropDays();
        double? bestPct = total > 1e-6 ? best / total * 100 : null;
        var phase = p.Failed ? PropPhase.Failed : p.LockUntilUs is { } lu && b.Clock < lu ? PropPhase.Locked : p.Passed ? PropPhase.Passed : PropPhase.Active;
        var warn = phase == PropPhase.Active || phase == PropPhase.Passed
            ? (toMl is { } a && r.MaxLoss is { } ml && ml > 0 && a < ml * WarnShare) || (dailyLeft is { } d && r.DailyLossLimit is { } dl && dl > 0 && d < dl * WarnShare)
            : false;
        var text = phase switch
        {
            PropPhase.Failed => "Failed",
            PropPhase.Locked => "Locked until " + MarketTime.ToDisplay(p.LockUntilUs!.Value / 1_000_000L).ToString("HH:mm", CultureInfo.InvariantCulture),
            PropPhase.Passed => "Passed",
            _ => "Active",
        };
        return new PropStatus(phase, text, p.LockUntilUs, p.Passed, floor, toMl, r.MaxLoss, dailyLeft, r.DailyLossLimit,
            b.Balance - b.StartBalance, r.ProfitTarget, b.PropTradingDays, r.MinTradingDays, bestPct, r.ConsistencyPercent, b.PropConsistencyOk, warn);
    }
}

/// <summary>Sekcja „prop” w trades.json: zasady, status, zdarzenia z czasem UTC i lokalnym (null = tryb wyłączony).</summary>
public sealed class PropExport
{
    public PropRules Rules { get; set; } = new();
    public string Status { get; set; } = "";
    public bool Passed { get; set; }
    public bool Failed { get; set; }
    public double? Floor { get; set; }
    /// <summary>Odległość equity do podłogi, zostały dzienny limit, zysk (saldo − start), dni handlowe, najlepszy dzień jako % zysku.</summary>
    public double? ToMaxLoss { get; set; }
    public double? DailyLeft { get; set; }
    public double Profit { get; set; }
    public int TradingDays { get; set; }
    public double? BestDayPercent { get; set; }
    public string? LockedUntilUtc { get; set; }
    public List<PropEventRow> Events { get; set; } = [];

    public static PropExport? Of(SimBroker b)
    {
        if (b.PropRules is not { } r || b.Prop is not { } p || PropStatus.Of(b) is not { } s) return null;
        return new PropExport
        {
            Rules = r, Status = s.Phase.ToString().ToLowerInvariant(), Passed = p.Passed, Failed = p.Failed,
            Floor = s.Floor is { } f ? Math.Round(f, 2) : null,
            ToMaxLoss = s.ToMaxLoss is { } a ? Math.Round(a, 2) : null, DailyLeft = s.DailyLeft is { } d ? Math.Round(d, 2) : null,
            Profit = Math.Round(s.Profit, 2), TradingDays = s.Days, BestDayPercent = s.BestDayPercent is { } bp ? Math.Round(bp, 1) : null,
            LockedUntilUtc = p.LockUntilUs is { } lu ? SimStore.IsoUtc(lu) : null,
            Events = p.Events.Select(PropEventRow.Of).ToList(),
        };
    }
}

public sealed class PropEventRow
{
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public long Us { get; set; }
    public string Utc { get; set; } = "";
    public string Local { get; set; } = "";
    public string TimeZone { get; set; } = "";

    public static PropEventRow Of(PropEvent e) => new()
    {
        Kind = char.ToLowerInvariant(e.Kind.ToString()[0]) + e.Kind.ToString()[1..], Text = e.Text, Us = e.Us,
        Utc = SimStore.IsoUtc(e.Us), Local = SimStore.IsoLocal(e.Us), TimeZone = MarketTime.IanaOf(MarketTime.Display),
    };
}
