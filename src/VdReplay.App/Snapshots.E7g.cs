using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using VdReplay.App.Views.Dashboard;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using VdReplay.Core.Stats;
using VdReplay.Core.Trading;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i pomiary e7g (<c>--snapshots &lt;katalog&gt; --set e7g</c>): dashboard pustego usera, z kilkoma sesjami (syntetyczne trade'y,
/// sesja prop, stara sesja bez historii), rozwinięty wiersz, szerokość 1280 px, kopia prawdziwych sesji usera (tylko odczyt → %TEMP%),
/// Deep analysis i pomiar otwarcia dashboardu przy 50 sesjach. Wszystko w katalogach tymczasowych.
/// </summary>
public static partial class Snapshots
{
    private static void Need7g(bool ok, string what) { if (!ok) throw new InvalidOperationException("e7g: " + what); }

    private static readonly JsonSerializerOptions E7gJson = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private static void E7gSnapshots(string dataDir, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vdr-snap-e7g-" + Guid.NewGuid().ToString("N")[..8]);
        DashboardView.WindowsUser = "Trader";
        try { E7gBody(dataDir, tmp, Do); }
        catch (Exception ex) { CrashLog.Write("e7g checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } }
    }

    private static (ShellViewModel Vm, DashboardView View) E7gDash(string data, AppSettings? settings = null)
    {
        settings ??= new AppSettings();
        var ws = new ChartWorkspace();
        var rv = new ReplayViewModel(ws, null, new SessionStore(data), settings);
        var vm = new ShellViewModel(ws, rv);
        var v = new DashboardView { BackgroundMfe = false, DataContext = vm };
        vm.IsSessionScreen = true;
        return (vm, v);
    }

    private static void E7gBody(string realData, string tmp, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        // ── 1. pusty start nowego usera ──
        var empty = Path.Combine(tmp, "empty");
        Directory.CreateDirectory(empty);
        Do("01-dashboard-empty.png", 1600, 1200, () => E7gDash(empty).View);

        // ── 2. kilka sesji ──
        var data = Path.Combine(tmp, "demo");
        var ids = E7gDemo(data);
        var (vm, view) = E7gDash(data);
        Need7g(view.Lib!.Load().Count == ids.Count, "wszystkie sesje demo wczytane");
        Do("02-dashboard-sessions.png", 1600, 1340, () => view);
        Do("03-dashboard-expanded.png", 1600, 2320, () => { var (_, v) = E7gDash(data); v.Expand(ids[0]); return v; });
        Do("04-dashboard-1280.png", 1280, 1400, () => E7gDash(data).View);
        Do("05-dashboard-theme.png", 1600, 1340, () => E7gDash(data).View);   // motyw z --theme (zrzut w trzech motywach = trzy uruchomienia)
        Do("06-expanded-trades.png", 1600, 1700, () => { var (_, v) = E7gDash(data); v.Expand(ids[1]); v.SelectTab(ids[1], 1); return v; });
        Do("07-expanded-prop.png", 1600, 1500, () => { var (_, v) = E7gDash(data); v.Expand(ids[2]); v.SelectTab(ids[2], 3); return v; });

        // ── 3. kopia prawdziwych sesji usera (źródło tylko do odczytu) ──
        var userSessions = Path.Combine(realData, "sessions");
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VdReplay", "sessions");
        var src = Directory.Exists(appData) ? appData : userSessions;
        if (Directory.Exists(src))
        {
            var copy = Path.Combine(tmp, "real");
            foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(src, f);
                var dst = Path.Combine(copy, "sessions", rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(f, dst);
            }
            Do("08-dashboard-real-copy.png", 1600, 1340, () => E7gDash(copy).View);
        }

        // ── 4. pomiar: 50 sesji ──
        var many = Path.Combine(tmp, "many");
        E7gDemo(many, 50);
        var sw = Stopwatch.StartNew();
        var (_, mv) = E7gDash(many);   // pierwsze pokazanie = wczytanie wszystkich sesji z dysku (zimna biblioteka)
        var host = new System.Windows.Controls.Grid { Width = 1600, Height = 2000, Children = { mv } };
        host.Measure(new Size(1600, 2000)); host.Arrange(new Rect(0, 0, 1600, 2000)); host.UpdateLayout();
        var cold = sw.ElapsedMilliseconds;
        sw.Restart();
        mv.Refresh();
        host.Measure(new Size(1600, 2000)); host.Arrange(new Rect(0, 0, 1600, 2000)); host.UpdateLayout();
        var warm = sw.ElapsedMilliseconds;
        sw.Restart();
        var (_, mv2) = E7gDash(many);   // nowa biblioteka (pusta pamięć podręczna), pliki już raz czytane przez system
        var host2 = new System.Windows.Controls.Grid { Width = 1600, Height = 2000, Children = { mv2 } };
        host2.Measure(new Size(1600, 2000)); host2.Arrange(new Rect(0, 0, 1600, 2000)); host2.UpdateLayout();
        var cold2 = sw.ElapsedMilliseconds;
        Need7g(cold2 < 1000 && warm < 1000, $"otwarcie dashboardu przy 50 sesjach < 1 s (nowa biblioteka {cold2} ms, ponowne {warm} ms)");
        Bench.Add(new { name = "dashboard-50-sessions", coldMs = cold, coldSecondLibraryMs = cold2, warmMs = warm, buildColdMs = mv.LastBuildMs, sessions = 50 });
        CrashLog.Info($"e7g bench: dashboard 50 sessions cold {cold} ms, cold (new library) {cold2} ms, warm {warm} ms");
        E7gDeep(view, ids, Do);
        E7gNewSession(tmp, Do);
    }

    /// <summary>e7g-2 (<c>--set e7g2</c>): okno Nowa sesja i ikony bez dashboardów i pomiarów (szybki zestaw).</summary>
    private static void E7g2Snapshots(Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vdr-snap-e7g2-" + Guid.NewGuid().ToString("N")[..8]);
        try { E7gNewSession(tmp, Do); E7gIcons(Do); }
        catch (Exception ex) { CrashLog.Write("e7g2 checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } }
    }

    /// <summary>Część E: arkusz wszystkich ikon (Tabler, Icons.xaml) w stanach normal / hover / accent / disabled i górny pasek.</summary>
    private static void E7gIcons(Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var keys = Application.Current.Resources.MergedDictionaries.SelectMany(d => d.Keys.OfType<string>()).Where(k => k.StartsWith("Icon", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal).ToList();
        Need7g(keys.Count >= 60, "ikony w słowniku: " + keys.Count);
        Do("19-icons-sheet.png", 1200, 760, () =>
        {
            var wrap = new System.Windows.Controls.WrapPanel { Margin = new Thickness(16) };
            string[] inks = ["TextSoftBrush", "TextBrush", "AccentBrush", "DownBrush"];
            foreach (var k in keys)
            {
                var cell = new System.Windows.Controls.StackPanel { Width = 140, Margin = new Thickness(0, 0, 0, 14) };
                var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                foreach (var ink in inks) row.Children.Add(new Theme.Icon { Data = (System.Windows.Media.Geometry)Application.Current.FindResource(k), Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0), Foreground = (System.Windows.Media.Brush)Application.Current.FindResource(ink) });
                cell.Children.Add(row);
                cell.Children.Add(new System.Windows.Controls.TextBlock { Text = k[4..], FontSize = 10.5, Margin = new Thickness(0, 4, 0, 0), Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("MutedBrush") });
                wrap.Children.Add(cell);
            }
            return new System.Windows.Controls.Border { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Child = wrap };
        });
        Do("20-topbar.png", 1600, 36, () => new Views.TopBarView { DataContext = new ShellViewModel() });
    }

    /// <summary>Część D: okno Nowa sesja (Basics, losowy start + blind, Prop firm, More options, Custom end) — dni z danymi syntetyczne.</summary>
    private static void E7gNewSession(string tmp, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var data = Path.Combine(tmp, "newsession");
        Directory.CreateDirectory(data);
        var days = new SortedSet<DateOnly>();
        for (var d = new DateOnly(2023, 1, 2); d <= new DateOnly(2026, 11, 27); d = d.AddDays(1)) if (SessionDays.IsWeekday(d)) days.Add(d);
        new PropTemplates(data).Save("My 50K eval", new PropRules { AccountSize = 50_000, ProfitTarget = 3000, MaxLoss = 2000, Drawdown = DrawdownKind.EodTrailing, DailyLossLimit = 1000, ConsistencyPercent = 40, MinTradingDays = 5, MaxMini = 4, MaxMicro = 40 });
        NewSessionRequest? created = null;
        NewSessionDialog Dlg(int seed = 3) => new(new NewSessionContext
        {
            Symbol = "NQ", Days = _ => days, DataDir = data, Workspaces = ["Main", "Orderflow 2x2"], ActiveWorkspace = "Main",
            Create = r => { created = r; return Task.CompletedTask; }, Random = new Random(seed), BlindSessions = 2,
        });
        FrameworkElement Host(NewSessionDialog d) => new System.Windows.Controls.Grid { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Children = { new Views.NewSessionView { DataContext = d } } };

        Do("14-new-session-basics.png", 1100, 1000, () => { var d = Dlg(); d.Name = "IB breakout #13"; d.TagsText = "IB breakout, London"; return Host(d); });
        Do("15-new-session-random-blind.png", 1100, 1000, () =>
        {
            var d = Dlg(); d.RandomStart();
            Need7g(d.Blind && d.RandomPicked && d.StartText.StartsWith("Hidden", StringComparison.Ordinal), "losowy start włącza blind i ukrywa datę");
            Need7g(d.Day is { } x && x <= days.Max.AddDays(-7), "losowy dzień nie z ostatnich dni");
            var r = d.Build();
            Need7g(r is { Blind: true } && r.Name == "NQ blind #3", "nazwa blind bez daty: " + r?.Name);
            return Host(d);
        });
        Do("16-new-session-prop.png", 1100, 1000, () =>
        {
            var d = Dlg(); d.SetKind(SessionKind.PropFirm); d.SetPage(2); d.LoadTemplate("My 50K eval");
            var r = d.Build();
            Need7g(r?.Prop is { MaxLoss: 2000, AccountSize: 50_000, Drawdown: DrawdownKind.EodTrailing } && r.Balance == 50_000, "Prop firm: zasady z szablonu i saldo = wielkość konta");
            return Host(d);
        });
        Do("17-new-session-more.png", 1100, 1000, () =>
        {
            var d = Dlg(); d.SetPage(1); d.CommissionText = "0.62"; d.SlippageText = "1";
            var r = d.Build();
            Need7g(r is { Commission: 0.62, SlippageTicks: 1, MaxContracts: 10, RthSkip: true }, "More options: prowizja, poślizg, max kontraktów, RTH skip");
            return Host(d);
        });
        Do("18-new-session-custom-end.png", 1100, 1000, () =>
        {
            var d = Dlg(); d.SetStartFrom(StartFrom.Exact); d.ExactTimeText = "03:00"; d.SetEndCustom(true); d.EndCalendar.Select(d.Day!.Value.AddDays(14));
            var r = d.Build();
            Need7g(r is { EndUs: not null } && r.EndUs > r.StartUs && MarketTime.ToNewYork(r.StartUs / 1_000_000).Hour == 3, "Exact time 03:00 NY i Custom end");
            d.SavePreset("NQ London 03:00");
            Need7g(d.Presets.Count == 1 && d.Presets[0].StartFrom == StartFrom.Exact, "preset zapisany");
            return Host(d);
        });
        // preset wczytany w nowym oknie + utworzenie (bez otwierania wykresu)
        var n = Dlg(); n.LoadPreset("NQ London 03:00");
        Need7g(n.StartFrom == StartFrom.Exact && n.ExactTimeText == "03:00", "preset wczytany");
        n.CreateAsync().GetAwaiter().GetResult();
        Need7g(created is { Symbol: "MNQ" }, "Create session przekazuje żądanie");
    }

    /// <summary>Sesje demo z trade'ami: 6 nazwanych (z prop i starą bez historii) albo <paramref name="count"/> generowanych. Zwraca id w kolejności tworzenia.</summary>
    private static List<string> E7gDemo(string data, int count = 0)
    {
        var store = new SessionStore(data);
        var rnd = new Random(7);
        var specs = count > 0
            ? Enumerable.Range(0, count).Select(i => ($"Session {i + 1}", i % 3 == 0 ? "ES" : i % 3 == 1 ? "NQ" : "MGC", 20 + i % 15, i % 7 == 0, false, i)).ToList()
            : [("IB breakout #12", "NQ", 48, false, false, 0), ("Gold London open", "MGC", 31, false, false, 1), ("VA rejection ES", "ES", 64, true, false, 3),
               ("Absorption fades", "NQ", 41, false, false, 8), ("CPI days only", "NQ", 18, false, true, 20), ("Opening drive", "ES", 0, false, false, 2)];
        var ids = new List<string>();
        var t0 = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
        foreach (var (name, sym, n, prop, old, ageDays) in specs)
        {
            var start = t0.AddDays(-rnd.Next(0, 300));
            var startUs = start.ToUnixTimeMilliseconds() * 1000 + 13 * 3_600_000_000L;
            var s = store.Create(name, sym, startUs, ChartInterval.M5, SessionMode.Eth);
            var trades = new List<TradeRow>();
            var mfe = new Dictionary<string, double>();
            var day = start.Date;
            var bal = 50_000.0;
            var k = 0;
            while (trades.Count < n)
            {
                day = day.AddDays(1);
                if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
                if (rnd.NextDouble() < 0.3) continue;
                var per = rnd.Next(1, 4);
                for (var j = 0; j < per && trades.Count < n; j++)
                {
                    var nyMin = 9 * 60 + 30 + rnd.Next(0, 390);
                    if (rnd.NextDouble() < 0.15) nyMin = rnd.Next(2 * 60, 9 * 60);   // poza RTH (Londyn / Azja)
                    var ny = new DateTime(day.Year, day.Month, day.Day, nyMin / 60, nyMin % 60, rnd.Next(0, 60));
                    var entryUs = MarketTime.FromZone(ny, MarketTime.NewYork) * 1_000_000L;
                    var dur = (long)(rnd.Next(90, 2400) * 1_000_000L);
                    var side = rnd.NextDouble() < 0.56 ? 1 : -1;
                    var u = rnd.NextDouble();
                    var r = u < 0.55 ? Math.Round(0.5 + rnd.NextDouble() * 2.8, 2) : u < 0.6 ? 0 : -Math.Round(0.4 + rnd.NextDouble() * 0.7, 2);
                    var entry = 20_000 + rnd.Next(0, 4000) * 0.25;
                    const double risk = 10, riskUsd = 200;
                    var id = $"t{++k}";
                    var pnl = Math.Round(r * riskUsd, 2);
                    var row = new TradeRow
                    {
                        Id = "c" + k, TradeId = id, Symbol = sym == "NQ" ? "MNQ" : sym == "ES" ? "MES" : "MGC", Underlying = sym, Side = side > 0 ? "long" : "short", Qty = 2,
                        Entry = entry, Exit = entry + side * r * risk, InitialSl = entry - side * risk, Sl = entry - side * risk, Reason = r < 0 ? "sl" : "tp", Pnl = pnl, R = r, RiskUsd = riskUsd,
                        EntryUs = entryUs, ExitUs = entryUs + dur, DurationSec = dur / 1e6,
                        EntryUtc = SimStore.IsoUtc(entryUs), ExitUtc = SimStore.IsoUtc(entryUs + dur), EntryPl = SimStore.IsoPl(entryUs), ExitPl = SimStore.IsoPl(entryUs + dur),
                        Note = rnd.NextDouble() < 0.1 ? "Clean break of IB high, held above VWAP." : "",
                    };
                    trades.Add(row);
                    bal += pnl;
                    if (!old) mfe[id] = Math.Round((r > 0 ? r + rnd.NextDouble() * 1.5 : rnd.NextDouble() * 1.4) * risk, 2);
                }
            }
            var cursor = trades.Count > 0 ? trades.Max(t => t.ExitUs) + 3_600_000_000L : startUs + 40 * 3_600_000_000L;
            s.CursorUs = cursor;
            s.Tags = name.Contains("CPI") ? ["news", "cpi"] : ["setup"];
            if (!old)
            {
                var a = new SessionActivity();
                a.AddCovered(startUs, cursor);
                a.AddTicks(sym, (long)((cursor - startUs) / 1e6 * (sym == "NQ" ? 9 : sym == "ES" ? 6 : 2)));
                var today = DateTime.Today;
                for (var d = 0; d < 240; d++)
                    if (rnd.NextDouble() < 0.18 || d < 12 - (ids.Count % 3)) a.AddActive(today.AddDays(-d - ageDays % 3), rnd.Next(1200, 9000) * (d < 30 ? 1.6 : 1));
                s.Activity = a;
            }
            store.Save(s, allowCursorBack: true);
            var dir = Path.Combine(store.Root, s.Id);
            var ex = new TradesExport
            {
                Format = SimStore.TradesFormat,
                Session = new() { Id = s.Id, Name = name, Note = name.StartsWith("IB", StringComparison.Ordinal) ? "IB breakout only on days with a narrow IB. Skip FOMC." : "" },
                Account = new() { StartBalance = 50_000, Balance = bal },
                Trades = trades,
                Prop = prop ? new PropExport
                {
                    Rules = new PropRules { AccountSize = 50_000, ProfitTarget = 3000, MaxLoss = 2000, Drawdown = DrawdownKind.IntradayTrailing, DailyLossLimit = 1000, MaxMini = 5, MaxMicro = 50 },
                    Status = bal - 50_000 >= 3000 ? "passed" : "active", Passed = bal - 50_000 >= 3000, Profit = Math.Round(bal - 50_000, 2), TradingDays = trades.Select(t => SimStats.TradingDay(t.EntryUs)).Distinct().Count(),
                } : null,
            };
            File.WriteAllText(Path.Combine(dir, SimStore.TradesFile), JsonSerializer.Serialize(ex, E7gJson));
            if (mfe.Count > 0) MfeCalc.Save(dir, mfe);
            // „Last opened”: różne daty (Save ustawia teraz)
            var p = Path.Combine(dir, "session.json");
            var info = JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(p))!;
            info.ModifiedUtc = DateTime.UtcNow.AddDays(-ageDays).AddHours(-ids.Count);
            info.CreatedUtc = DateTime.UtcNow.AddDays(-ageDays - 40 - ids.Count * 9);
            File.WriteAllText(p, JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
            ids.Add(s.Id);
        }
        return ids;
    }

    /// <summary>Zrzuty Deep analysis (część C): sesja w R i w $, dzień z listą trade'ów, wszystkie sesje.</summary>
    private static void E7gDeep(DashboardView view, List<string> ids, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var all = view.Lib!.Load();
        var first = all.First(e => e.Id == ids[0]);
        Do("09-deep-analysis.png", 1600, 2330, () => DeepAnalysisView.Frame(new DeepAnalysisView(first, [first], 0, null)));
        Do("10-deep-analysis-usd.png", 1600, 2330, () => { var d = new DeepAnalysisView(first, [first], 0, null); d.SetMetric(true); Need7g(d.Usd, "metryka $"); return DeepAnalysisView.Frame(d); });
        Do("11-deep-analysis-day.png", 1600, 1000, () => { var d = new DeepAnalysisView(first, [first], 0, null); d.PickBusiestDay(); return DeepAnalysisView.Frame(d); });
        Do("12-deep-analysis-all.png", 1600, 2330, () => DeepAnalysisView.Frame(new DeepAnalysisView(null, all, 0, null)));
    }
}
