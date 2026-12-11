using System.IO;
using System.Text.Json;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole e7c (<c>--snapshots &lt;katalog&gt; --set e7c</c>): okno Prop mode z szablonami, pasek statusu propa w stanach
/// Active / ostrzeżenie (&lt; 25% bufora, z linią podłogi na wykresie) / Locked (dzienny limit) / Failed (max loss) i historia ze zdarzeniami.
/// Szablony i sesje w katalogu tymczasowym — prawdziwe &lt;data&gt; nie jest dotykane.
/// </summary>
public static partial class Snapshots
{
    private static void Need7c(bool ok, string what) { if (!ok) throw new InvalidOperationException("e7c: " + what); }

    private static void E7cSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var keepDir = TradingHub.DataDir;
        var tmp = Path.Combine(Path.GetTempPath(), "vdr-snap-e7c-" + Guid.NewGuid().ToString("N")[..8]);
        TradingHub.DataDir = tmp;
        try { E7cBody(svc, maxDays, tmp, Do); }
        catch (Exception ex) { CrashLog.Write("e7c checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { TradingHub.DataDir = keepDir; }
    }

    private static void E7cBody(ChartDataService svc, int? maxDays, string tmp, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var store = new SessionStore(Path.Combine(tmp, "sessions"));
        var t0 = UtcSec(2026, 8, 20, 13, 36, 0);   // 09:36 NY
        const long M = 60_000_000L;
        var us0 = t0 * 1_000_000L;
        var vm = E6Session(svc, store, TradingLayout(dom: false), maxDays, t0, "NQ 20.08 PROP");
        var hub = vm.Charts.Trading; var rv = vm.Replay;
        Need7c(hub.HasSession && hub.Mark("NQ") is not null, "sesja SIM z ceną NQ");

        // ── zasady + szablony usera (zero wbudowanych) ──
        var rules = new PropRules
        {
            AccountSize = 50_000, ProfitTarget = 3000, MaxLoss = 2000, Drawdown = DrawdownKind.IntradayTrailing, TrailingStopsAt = 50_100,
            DailyLossLimit = 1000, ConsistencyPercent = 50, MinTradingDays = 5, MaxMini = 2, MaxMicro = 20,
            HoursFrom = new TimeOnly(9, 30), HoursTo = new TimeOnly(16, 0), NoOvernight = true,
        };
        var cat = hub.Templates!;
        Need7c(cat.All.Count == 0, "brak wbudowanych szablonów");
        cat.Save("My 50k evaluation", rules);
        cat.Save("Funded 100k", new PropRules { AccountSize = 100_000, MaxLoss = 3000, Drawdown = DrawdownKind.EodTrailing, DailyLossLimit = 2000, MaxMini = 4 });
        Need7c(File.Exists(Path.Combine(tmp, PropTemplates.Folder, "My 50k evaluation.json")), "plik szablonu w <data>/prop-templates");
        Need7c(hub.StartProp(rules) && hub.PropOn && hub.Broker!.StartBalance == 50_000, "start challenge'u");
        var bk = hub.Broker!;

        Do("01-prop-mode-form.png", 640, 1240, () =>
        {
            var v = new PropModeView(hub) { Confirm = _ => true };
            Need7c(v.Draft.MaxLoss == 2000 && v.Draft.Drawdown == DrawdownKind.IntradayTrailing, "formularz pokazuje zasady konta");
            return AiSettingsWindow.Frame(v, "Prop mode", () => { });
        });

        // ── pozycja ze stratą po 5 min (strona dobrana cofnięciem: ta, która traci) ──
        const int Qty = 4;
        var side = 1;
        double loss = 0;
        foreach (var s in new[] { 1, -1 })
        {
            rv.MoveForSnapshot(us0 + M);
            Need7c(hub.Run(d => d.QuickEntry("MNQ", s, QuickPrice.Market, Qty)).Ok, "wejście MKT " + Qty);
            rv.MoveForSnapshot(us0 + 6 * M);
            loss = -bk.Unrealized;
            if (loss > 20) { side = s; break; }
            rv.MoveForSnapshot(us0 + M / 2);   // cofnięcie: pozycja znika
            Need7c(bk.Trades.Count == 0, "cofnięcie zdejmuje pozycję");
        }
        Need7c(loss > 20 && bk.Trades.Count > 0, $"pozycja ze stratą (strata {loss:0.00})");
        Need7c(PropStatus.Of(bk)!.Phase == PropPhase.Active && !PropStatus.Of(bk)!.Warn, "Active bez ostrzeżenia");
        Do("02-bar-active.png", 1600, 900, () => E6Shell(vm));

        // ── ostrzeżenie: dzienny limit i max loss tak, że zostało ~15-20% bufora; linia podłogi na wykresie ──
        var warn = rules.Clone();
        warn.DailyLossLimit = Math.Ceiling(loss / 0.85); warn.MaxLoss = Math.Ceiling(loss / 0.8); warn.Drawdown = DrawdownKind.Static; warn.TrailingStopsAt = null;
        Need7c(hub.UpdatePropRules(warn), "zasady ostrzeżenia");
        hub.Settings.PropFloorLine = true; hub.TouchSettings();
        var ws = PropStatus.Of(bk)!;
        Need7c(ws.Phase == PropPhase.Active && ws.Warn, $"ostrzeżenie < 25% (do max loss {ws.ToMaxLoss}, dziennie {ws.DailyLeft})");
        Need7c(bk.PropFloorPrice("NQ") is { } fp && Math.Abs(fp - hub.Mark("NQ")!.Value) < 50, "cena podłogi blisko rynku (linia na wykresie)");
        Do("03-bar-warning-floor-line.png", 1600, 900, () => E6Shell(vm));
        hub.Settings.PropFloorLine = false;

        // ── Locked: dzienny limit mniejszy niż strata → zamknięcie, anulowanie, blokada do 17:00 NY ──
        var lockR = warn.Clone(); lockR.DailyLossLimit = Math.Floor(loss * 0.8); lockR.MaxLoss = null;
        hub.UpdatePropRules(lockR);
        var ls = PropStatus.Of(bk)!;
        Need7c(ls.Phase == PropPhase.Locked && bk.Trades.Count == 0 && bk.History[^1].Reason == ExitReason.Prop, "Locked: pozycja zamknięta przez zasady");
        Need7c(!hub.Run(d => d.QuickEntry("MNQ", side, QuickPrice.Market, 1)).Ok && hub.Message.Contains("Daily loss limit"), "Locked: zlecenie odrzucone z komunikatem");
        Do("04-bar-locked.png", 1600, 900, () => { vm.IsHistoryOpen = true; vm.HistoryHeight = 220; return E6Shell(vm); });

        // ── Failed: cofnięcie przed blokadę (stan propa wraca), max loss statyczny mniejszy niż strata ──
        rv.MoveForSnapshot(us0 + 3 * M);
        Need7c(PropStatus.Of(bk)!.Phase != PropPhase.Locked && bk.Trades.Count > 0, "cofnięcie zdejmuje blokadę i przywraca pozycję");
        var failR = rules.Clone(); failR.DailyLossLimit = null; failR.Drawdown = DrawdownKind.Static; failR.MaxLoss = Math.Floor(loss * 0.8); failR.TrailingStopsAt = null;
        hub.UpdatePropRules(failR);
        rv.MoveForSnapshot(us0 + 6 * M);
        var fs = PropStatus.Of(bk)!;
        Need7c(fs.Phase == PropPhase.Failed && bk.Trades.Count == 0 && bk.Prop!.Events.Any(e => e.Kind == PropEventKind.Failed), "Failed po max loss");
        rv.SaveCursor();
        var dir = Path.Combine(store.Root, rv.Active!.Id);
        var trades = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, SimStore.TradesFile))).RootElement;
        Need7c(trades.GetProperty("prop").GetProperty("status").GetString() == "failed" && trades.GetProperty("trades").GetArrayLength() == bk.History.Count, "trades.json: sekcja prop + trades bez zmian");
        Do("05-bar-failed-history-event.png", 1600, 900, () => { vm.IsHistoryOpen = true; vm.HistoryHeight = 220; return E6Shell(vm); });
        vm.IsHistoryOpen = false;
        hub.Close();
    }
}
