using System.IO;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 6e (zrzuty przy trade'ach + notatki): wejście i wyjście zapisują obraz powłoki do &lt;sesja&gt;/shots,
/// trades.json /2 niesie powiązania, aparat bez pozycji idzie do sesji, cofnięcie czyści pliki; notatka TRADE wspólna dla częściowych zamknięć,
/// szczegóły trade'u z miniaturami, podgląd pełnego zrzutu. <c>--snapshots &lt;katalog&gt; --set e6e</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need6e(bool ok, string what) { if (!ok) throw new InvalidOperationException("e6e: " + what); }

    private static void E6eSnapshots(ChartDataService svc, int? maxDays, string dir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        try { E6eBody(svc, maxDays, dir, Do); }
        catch (Exception ex) { CrashLog.Write("e6e checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
    }

    private static void E6eBody(ChartDataService svc, int? maxDays, string dir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var root = Path.Combine(Path.GetTempPath(), "vdr-snap-e6e-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new SessionStore(root);
        var t0 = UtcSec(2026, 8, 20, 13, 36, 0);   // 09:36 NY, 15:36 PL
        const long M = 60_000_000L;
        var us0 = t0 * 1_000_000L;

        var vm = E6Session(svc, store, TradingLayout(dom: false), maxDays, t0, "NQ 20.08 SIM e6e");
        var hub = vm.Charts.Trading; var rv = vm.Replay; var bk = hub.Broker!;
        var sdir = hub.SessionDir ?? throw new InvalidOperationException("e6e: brak katalogu sesji");
        var shell = E6Shell(vm);
        void Layout() { for (var i = 0; i < 2; i++) { shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout(); } }
        hub.Shots.Targets = () => { Layout(); return [shell]; };
        Need6e(hub.ShotsOn, "zrzuty domyślnie włączone");

        // 1) wejście 3 kontrakty → zrzut entry; dwa częściowe zamknięcia i Flatten → zrzuty exit
        rv.MoveForSnapshot(us0 + 1 * M);
        Need6e(hub.Run(d => d.QuickEntry("MNQ", 1, QuickPrice.Market, 3)).Ok, "szybkie wejście 3 MNQ");
        hub.Shots.FlushNow();
        var tid = bk.Trades.Single().Id;
        var entry = hub.Notebook.ShotsOf(tid).SingleOrDefault(s => s.Kind == ShotRecord.Entry);
        Need6e(entry is not null && File.Exists(TradeNotebook.FullPath(sdir, entry)), "plik zrzutu entry");
        Need6e(Path.GetFileName(entry!.File) == $"{tid}-{bk.Fills[^1].Id}-entry.png", "nazwa zrzutu entry: " + entry.File);
        var entryPath = TradeNotebook.FullPath(sdir, entry);
        File.Copy(entryPath, Path.Combine(dir, "Saved-entry-shot.png"), true);
        Need6e(new FileInfo(entryPath).Length > 20_000, "zrzut entry to obraz, nie pusty plik");

        rv.MoveForSnapshot(us0 + 3 * M); hub.Run(d => { d.Broker.CloseTrade(tid, 1); return new DeskResult(true, "25%"); }); hub.Shots.FlushNow();
        rv.MoveForSnapshot(us0 + 5 * M); hub.Run(d => { d.Broker.CloseTrade(tid, 1); return new DeskResult(true, "50%"); }); hub.Shots.FlushNow();
        hub.ManualShot(); hub.Shots.FlushNow();                                         // otwarta pozycja → ręczny do TRADE
        rv.MoveForSnapshot(us0 + 7 * M); hub.Run(d => d.Flatten("MNQ"));
        hub.Shots.FlushNow();
        var shots = hub.Notebook.ShotsOf(tid);
        Need6e(shots.Count(s => s.Kind == ShotRecord.ExitKind) == 3 && shots.Count(s => s.Kind == ShotRecord.Manual) == 1, $"3 zrzuty exit + 1 ręczny przy TRADE (jest {string.Join(", ", shots.Select(s => s.File))})");
        Need6e(shots.All(s => File.Exists(TradeNotebook.FullPath(sdir, s))), "wszystkie pliki na dysku");

        // 2) drugi trade (krótki) i aparat bez pozycji → sesja
        rv.MoveForSnapshot(us0 + 9 * M); hub.Run(d => d.QuickEntry("MNQ", -1, QuickPrice.Market, 1)); hub.Shots.FlushNow();
        rv.MoveForSnapshot(us0 + 12 * M); hub.Run(d => d.Flatten("MNQ"));
        hub.ManualShot();
        hub.Shots.FlushNow();
        Need6e(hub.Notebook.SessionShots().Count == 1, "aparat bez pozycji = zrzut sesji");
        hub.Save(force: true);
        var ex = SimStore.LoadExport(sdir)!;
        Need6e(ex.Format == SimStore.TradesFormat && ex.Trades.Count == 4 && ex.Trades.Where(r => r.TradeId == tid).All(r => r.Shots.Count == 5) && ex.Session.Shots.Count == 1, "trades.json /2 z powiązaniami");

        // 3) cofnięcie przed drugi trade: jego zrzuty i pliki znikają
        var tid2 = bk.History[^1].TradeId;
        var files2 = hub.Notebook.ShotsOf(tid2).Select(s => TradeNotebook.FullPath(sdir, s)).ToList();
        Need6e(files2.Count == 2 && files2.All(File.Exists), "drugi trade ma entry + exit");
        rv.MoveForSnapshot(us0 + 8 * M);
        Need6e(hub.Notebook.ShotsOf(tid2).Count == 0 && files2.All(f => !File.Exists(f)), "cofnięcie usuwa zrzuty i pliki znikniętego trade'u");
        Need6e(hub.Notebook.ShotsOf(tid).Count == 5 && hub.Notebook.SessionShots().Count == 1, "zrzuty istniejącego trade'u i sesji zostają");
        hub.Save(force: true);
        Need6e(SimStore.LoadExport(sdir)!.Trades.All(r => r.TradeId != tid2), "trades.json bez znikniętego trade'u");

        // ── B: notatki ──
        Need6e(!hub.Notebook.HasNote(tid) && hub.Notebook.SessionNote == "", "nic nie jest wymagane: bez notatek na starcie");
        MainShell HistoryShell(string? details, string? type = null)
        {
            vm.IsHistoryOpen = true; vm.HistoryHeight = 260;
            var s = E6Shell(vm);
            var table = FindIn<TradeHistoryTable>(s) ?? throw new InvalidOperationException("e6e: brak tabeli historii");
            if (details is not null) table.OpenDetails(details == "session" ? null : details);
            if (type is not null) table.Details.TypeForSnapshot(type);
            for (var i = 0; i < 2; i++) { s.Measure(new Size(1600, 900)); s.Arrange(new Rect(0, 0, 1600, 900)); s.UpdateLayout(); }
            return s;
        }
        // notatka wpisana w szczegółach jednego wiersza = wspólna dla 3 częściowych zamknięć
        HistoryShell(tid, "Scaled out 1/3 at +10 and +20, rest on the flatten.\nWaited for the reclaim of the PDL before entry.");
        Need6e(hub.Notebook.NoteOf(tid).StartsWith("Scaled out", StringComparison.Ordinal), "notatka zapisana w notatniku");
        var ex2 = SimStore.LoadExport(sdir)!;
        Need6e(ex2.Trades.Where(r => r.TradeId == tid).Select(r => r.Note).Distinct().Count() == 1 && ex2.Trades.Count(r => r.TradeId == tid) == 3 && ex2.Trades.First(r => r.TradeId == tid).Note.Length > 0, "trades.json: 3 wiersze TRADE z tą samą notatką");
        HistoryShell("session", "Quiet open, ranges tight.");
        Need6e(SimStore.LoadExport(sdir)!.Session.Note == "Quiet open, ranges tight.", "notatka sesji w trades.json");

        Do("History-note-icon.png", 1600, 900, () => HistoryShell(null));
        Do("Trade-details-thumbs-note.png", 1600, 900, () => HistoryShell(tid));
        var shotsT = hub.Notebook.ShotsOf(tid);
        var paths = shotsT.Select(x => TradeNotebook.FullPath(sdir, x)).ToList();
        var caps = shotsT.Select(TradeDetailsPane.Caption).ToList();
        Do("Shot-preview.png", 1600, 900, () =>
        {
            var pv = new ShotPreview(paths, caps, 0);
            pv.Go(1);
            Need6e(pv.Index == 1, "strzałka → następny zrzut");
            return pv;
        });

        // notatka przeżywa zamknięcie i ponowne otwarcie sesji
        rv.SaveCursor();
        var info = rv.Active!;
        hub.Close();
        rv.OpenForSnapshot(store.Load(info.Id) ?? info, maxDays);
        Need6e(hub.Notebook.NoteOf(tid).StartsWith("Scaled out", StringComparison.Ordinal) && hub.Notebook.SessionNote.Length > 0 && hub.Notebook.ShotsOf(tid).Count == 5, "notatki i zrzuty po ponownym otwarciu sesji");

        hub.Close();
    }
}
