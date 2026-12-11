using System.IO;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Ai;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 6f (AI): okno zębatka AI z listą dostawców, asystent z rozmową z atrapy, okno kosztów AI journal, onboarding i rozmowa przy trade'zie.
/// Bez sieci i bez uruchamiania programów CLI: wykrywanie w PATH i dostawcy są podmienione. <c>--snapshots &lt;katalog&gt; --set e6f</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need6f(bool ok, string what) { if (!ok) throw new InvalidOperationException("e6f: " + what); }

    private static void E6fSnapshots(ChartDataService svc, int? maxDays, string dir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        try { E6fBody(svc, maxDays, dir, Do); }
        catch (Exception ex) { CrashLog.Write("e6f checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { AiService.Current.Override = null; AiSettingsView.Find = exe => CliDetect.Find(exe); }
    }

    private static void E6fBody(ChartDataService svc, int? maxDays, string dir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var root = Path.Combine(Path.GetTempPath(), "vdr-snap-e6f-" + Guid.NewGuid().ToString("N")[..8]);
        var settings = new AppSettings();
        var ai = AiService.Init(settings.Ai, root);
        Need6f(ai.Settings.AssistantOn && !ai.Settings.HasOwn, "asystent domyślnie włączony, własne AI niepodpięte");
        AiSettingsView.Find = exe => exe is "claude" or "codex" ? $"C:\\Users\\me\\AppData\\Roaming\\npm\\{exe}.cmd" : null;

        // ── A: zębatka AI ──
        ai.Settings.OwnKind = OwnKind.Cli; ai.Settings.CliPreset = "claude";
        Do("AI-settings-cli.png", 720, 1480, () => AiSettingsWindow.Frame(new AiSettingsView(ai), "AI settings", () => { }));
        ai.Settings.OwnKind = OwnKind.OpenAi; ai.Settings.ApiPreset = "groq"; ai.Settings.BaseUrl = ApiPresets.Get("groq")!.BaseUrl; ai.Settings.Model = ApiPresets.Get("groq")!.Model;
        ai.Settings.Key = "gsk-snapshot-key";
        Need6f(ai.Settings.KeyProtected is { Length: > 0 } kp && !kp.Contains("snapshot"), "klucz zapisany zaszyfrowany");
        Need6f(AiProviders.Own(ai.Settings, root) is OpenAiCompatProvider, "API z kluczem = własne AI");
        Do("AI-settings-api.png", 720, 1100, () => AiSettingsWindow.Frame(new AiSettingsView(ai), "AI settings", () => { }));

        // ── B: asystent (atrapa dostawcy) ──
        var fake = new FakeAi(r => r.Messages[^1].Text.Contains("QUESTION\nWhere", StringComparison.Ordinal)
            ? "On the 1m chart price is holding above the morning low around the last swing. Support: the low of the 15:20 candle. Resistance: the high of the 15:31 candle. A close back below support would break the higher-low structure."
            : "The last candles print higher lows with rising volume — a short-term uptrend. Watch whether the forming candle closes above the previous high.");
        ai.Override = own => fake;
        ai.Settings.OwnKind = OwnKind.None; ai.Settings.KeyProtected = null;
        var store = new SessionStore(Path.Combine(root, "data"));
        var t0 = UtcSec(2026, 8, 20, 13, 36, 0);
        var vm = E6Session(svc, store, AssistantLayout(), maxDays, t0, "NQ 20.08 AI", settings);
        var asst = vm.Charts.Extras.Values.OfType<AiAssistantViewModel>().Single();
        var ctx = asst.Context();
        var nowPl = TimeZoneInfo.ConvertTimeFromUtc(MarketTime.Epoch.AddSeconds(t0), MarketTime.Display);
        Need6f(ctx.Contains("Symbol: NQ") && ctx.Contains("Interval: 1m") && ctx.Contains(nowPl.ToString("yyyy-MM-dd HH:mm:ss")), "kontekst: symbol, interwał, czas PL:\n" + ctx);
        Need6f(AssistantContext.UpTo(vm.Charts.Active.Candles, t0 * 1_000_000L).All(c => c.Time <= t0), "zero świec po czasie replaya");
        asst.SendAsync("What is the short-term trend?").GetAwaiter().GetResult();
        asst.SendAsync("Where are support and resistance now?").GetAwaiter().GetResult();
        Need6f(asst.Lines.Count == 4 && !asst.Lines.Any(l => l.IsError), "rozmowa z atrapy: 2 pytania, 2 odpowiedzi");
        Need6f(fake.Last!.Messages.Count == 3 && fake.Last.Messages[^1].Text.StartsWith("CHART CONTEXT", StringComparison.Ordinal) && !fake.Last.Messages[0].Text.Contains("CHART CONTEXT"),
            "kontekst tylko przy bieżącym pytaniu");
        Need6f(fake.Last.System == AssistantContext.SystemPrompt && !fake.Last.HasImages, "asystent: tekst bez obrazów");
        Do("Assistant-conversation.png", 1600, 900, () => E6Shell(vm));
        ai.Settings.AssistantOn = false; ai.Touch();
        Do("Assistant-off.png", 1600, 900, () => E6Shell(vm));
        ai.Settings.AssistantOn = true;
        vm.Charts.Trading.Close();

        E6fJournal(svc, maxDays, root, settings, ai, Do);
    }

    /// <summary>Część C: AI journal przy trade'zie — bez własnego AI, okno kosztów, onboarding, rozmowa ze zrzutami, wstawienie do notatki, cofnięcie.</summary>
    private static void E6fJournal(ChartDataService svc, int? maxDays, string root, AppSettings settings, AiService ai, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var store = new SessionStore(Path.Combine(root, "data-j"));
        var t0 = UtcSec(2026, 8, 20, 13, 36, 0);
        const long M = 60_000_000L;
        var us0 = t0 * 1_000_000L;
        var vm = E6Session(svc, store, TradingLayout(dom: false), maxDays, t0, "NQ 20.08 AI journal", settings);
        var hub = vm.Charts.Trading; var rv = vm.Replay; var bk = hub.Broker!;
        var sdir = hub.SessionDir ?? throw new InvalidOperationException("e6f: brak katalogu sesji");
        var shell = E6Shell(vm);
        hub.Shots.Targets = () => { for (var i = 0; i < 2; i++) { shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout(); } return [shell]; };
        ai.ShowDialog = rv.ShowDialog;

        rv.MoveForSnapshot(us0 + 1 * M);
        Need6f(hub.Run(d => d.QuickEntry("MNQ", 1, QuickPrice.Market, 1)).Ok, "wejście MNQ");
        hub.Shots.FlushNow();
        var tid = bk.Trades.Single().Id;
        rv.MoveForSnapshot(us0 + 6 * M); hub.Run(d => d.Flatten("MNQ")); hub.Shots.FlushNow();
        hub.SetNote(tid, "Long from the PDL retest.");
        hub.Save(force: true);
        Need6f(hub.Notebook.ShotsOf(tid).Count == 2, "trade ma zrzut entry i exit");

        (MainShell Shell, TradeDetailsPane Pane) History()
        {
            vm.IsHistoryOpen = true; vm.HistoryHeight = 330;
            var s = E6Shell(vm);
            var table = FindIn<TradeHistoryTable>(s) ?? throw new InvalidOperationException("e6f: brak tabeli historii");
            table.OpenDetails(tid);
            table.Details.SetJournal(true);
            for (var i = 0; i < 2; i++) { s.Measure(new Size(1600, 900)); s.Arrange(new Rect(0, 0, 1600, 900)); s.UpdateLayout(); }
            return (s, table.Details);
        }

        // 1) bez własnego AI: krótka informacja i przycisk do ustawień (darmowy dostawca zablokowany)
        ai.Settings.OwnKind = OwnKind.None;
        Need6f(ai.Own(sdir) is null, "bez własnego AI journal nie ma dostawcy (darmowy zablokowany)");
        Do("Journal-not-connected.png", 1600, 900, () => History().Shell);

        // 2) własne AI (atrapa, czyta obrazy) → pierwsze włączenie = okno kosztów
        var turns = 0;
        var fake = new FakeAi(r =>
        {
            turns++;
            if (r.System.Contains("meeting this trader", StringComparison.Ordinal))
                return r.Messages.Count switch
                {
                    1 => "Hi! I'm your AI journal. After each trade I'll ask a few short questions so we can find your patterns later. What do you trade, and in what style?",
                    3 => "Got it — NQ intraday, levels from the previous sessions. What do you expect from journaling: spotting mistakes, finding your best setups, or something else?",
                    _ => "Thanks! Here is what I'll follow.\n\nPROFILE:\nTrades NQ/MNQ intraday from levels of previous sessions (PDH/PDL, value area).\nWants to find which setups repeat and work.\nModel: three questions after each trade — WHY the zone, HOW price reacted, WHEN the entry.\nShort questions, one at a time, max 2 follow-ups per step. English, no lectures.",
                };
            return r.Messages.Count switch
            {
                1 => "I can see the long from the morning low on the entry screenshot. WHY this zone — which levels made it?",
                _ => "Clear. Saving it.\n\nSUMMARY:\nWhy: previous day low + overnight low overlap.\nHow: two candles stalled at the zone, no follow-through lower.\nWhen: reclaim of PDL on a green candle with the biggest volume of the hour.",
            };
        }, images: true);
        ai.Override = own => fake;
        ai.Settings.OwnKind = OwnKind.Anthropic;
        Need6f(!ai.Settings.JournalCostAccepted && !ai.Settings.JournalReadsShots, "koszty niepotwierdzone, zrzuty domyślnie wył.");
        var (_, pane) = History();
        pane.Journal.AskCostForSnapshot();
        Need6f(rv.Dialog is AiCostDialog, "pierwsze włączenie: okno kosztów");
        Do("Journal-cost-dialog.png", 1600, 900, () => E6Shell(vm));
        ((AiCostDialog)rv.Dialog!).OkCommand.Execute(null);
        Need6f(ai.Settings.JournalCostAccepted && rv.Dialog is null, "koszty potwierdzone");

        // 3) onboarding: jedna rozmowa w ogóle, wynik = profil współpracy
        (_, pane) = History();
        Need6f(pane.Journal.Onboarding && !ai.HasProfile, "bez profilu: onboarding");
        pane.Journal.StartForSnapshot().GetAwaiter().GetResult();
        pane.Journal.SendForSnapshot("NQ and MNQ intraday. I trade levels from the previous sessions — PDH/PDL and the value area.").GetAwaiter().GetResult();
        Need6f(fake.Last!.System == JournalPrompts.OnboardingPrompt && !fake.Last.HasImages, "onboarding: prompt onboardingu, bez obrazów");
        Do("Journal-onboarding.png", 1600, 900, () => History().Shell);
        (_, pane) = History();
        pane.Journal.SendForSnapshot("Mostly finding which setups really work for me. Keep it short.").GetAwaiter().GetResult();
        Need6f(ai.HasProfile && ai.Profile.Contains("three questions", StringComparison.Ordinal) && File.Exists(ai.OnboardingPath), "profil współpracy zapisany w <data>/ai/profile.md");
        Need6f(!pane.Journal.Onboarding, "po onboardingu: rozmowa o trade'zie");

        // 4) rozmowa o trade'zie ze zrzutami (zmniejszonymi do 1280 px), podsumowanie → aiSummary
        ai.Settings.JournalReadsShots = true;
        (_, pane) = History();
        pane.Journal.StartForSnapshot().GetAwaiter().GetResult();
        var first = fake.Last!;
        Need6f(first.System.Contains("COLLABORATION PROFILE", StringComparison.Ordinal) && first.System.Contains("three questions", StringComparison.Ordinal), "prompt trade'u z profilem współpracy");
        var imgs = first.Messages[0].Images;
        Need6f(imgs.Count == 2 && imgs.All(i => i.MediaType == "image/jpeg" && System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(i.Data), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0].PixelWidth <= AiJournalView.ShotWidth),
            $"zrzuty entry/exit ≤ 1280 px (jest {imgs.Count})");
        Need6f(first.Messages[0].Text.Contains("TRADE DATA", StringComparison.Ordinal) && first.Messages[0].Text.Contains("Long from the PDL retest.", StringComparison.Ordinal), "dane trade'u i notatka w pierwszej wiadomości");
        pane.Journal.SendForSnapshot("PDL plus the overnight low, both around the same price.").GetAwaiter().GetResult();
        Need6f(fake.Last!.Messages[0].Images.Count == 0 && fake.Last.Messages[0].Text.Contains("shown earlier", StringComparison.Ordinal), "kolejne pytania bez ponownego wysyłania zrzutów");
        Need6f(hub.Notebook.AiSummaryOf(tid) is { } sum && sum.StartsWith("Why: previous day low", StringComparison.Ordinal), "SUMMARY → aiSummary");
        var chatPath = AiChatStore.PathOf(sdir, tid);
        Need6f(File.Exists(chatPath), "rozmowa zapisana w sessions/<id>/ai/<tradeId>.json");
        hub.Save(force: true);
        Need6f(SimStore.LoadExport(sdir)!.Trades.Single(r => r.TradeId == tid).AiSummary?.StartsWith("Why:", StringComparison.Ordinal) == true, "trades.json: aiSummary");
        Need6f(hub.Notebook.NoteOf(tid) == "Long from the PDL retest.", "notatka nietknięta bez kliknięcia");
        Do("Journal-trade.png", 1600, 900, () => History().Shell);
        (_, pane) = History();
        pane.Journal.InsertForSnapshot();
        Need6f(hub.Notebook.NoteOf(tid).StartsWith("Long from the PDL retest.\n\nAI journal:\nWhy:", StringComparison.Ordinal), "„Insert into note” dopisuje pod notatką usera");
        pane.SetJournal(false);
        Do("Journal-inserted-note.png", 1600, 900, () => { var (s, p) = History(); p.SetJournal(false); s.UpdateLayout(); return s; });

        // 5) cofnięcie przed trade: rozmowa i podsumowanie znikają razem z trade'em
        rv.MoveForSnapshot(us0);
        Need6f(!File.Exists(chatPath) && hub.Notebook.AiSummaryOf(tid) is null, "cofnięcie usuwa rozmowę AI i aiSummary");
        Need6f(turns >= 5, "atrapa odpowiedziała na wszystkie pytania");
        ai.Override = null; ai.ShowDialog = null;
        hub.Close();
    }

    internal static ChartLayoutState AssistantLayout() => new()
    {
        Active = 0,
        Charts = [new ChartSpec { Id = 1, Symbol = "NQ", Interval = "1m", Mode = "ETH" }],
        Panels = [new PanelSpec { Id = 2, Kind = PanelSpec.KindAiAssistant }],
        Windows = [new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.66, 1), Z = 1 }, new PanelNode { Id = 2, Rect = new PRect(0.66, 0, 0.34, 1), Z = 2 }],
    };

    /// <summary>Atrapa dostawcy AI: odpowiedź od razu (bez sieci), zapamiętuje ostatnie zapytanie.</summary>
    private sealed class FakeAi(Func<AiRequest, string> answer, bool images = false) : IAiProvider
    {
        public AiRequest? Last { get; private set; }
        public int Calls { get; private set; }
        public string Name => "Fake AI";
        public bool ReadsImages => images;
        public async IAsyncEnumerable<string> StreamAsync(AiRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Last = request; Calls++;
            await Task.CompletedTask;
            foreach (var w in answer(request).Split(' ')) yield return w + " ";
        }
    }
}
