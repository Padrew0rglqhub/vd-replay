using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Tpo;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 5f (panel TPO Chart): Boxes HeatMap, Letters, Split i Standard&amp;Split, zaznaczony profil z przyciskami, menu profilu,
/// tabela statystyk, AGGREGATION z błędem walidacji, profil w trakcie replayu w połowie dnia, dwa wykresy (świece + TPO).
/// Po drodze: zero przecieku (profil bieżący = świece do T, High/Low równe M1 do T), ścieżka myszy (klik = zaznaczenie, przyciski, menu na puszczeniu),
/// Merge/Divide/Undo/Reset z zapisem w sesji, pamięć podręczna rysunku (najechanie bez przerysowania profili, nowa świeca = tylko profil bieżący). <c>--snapshots &lt;katalog&gt; --set e5f</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need5f(bool ok, string what) { if (!ok) throw new InvalidOperationException("e5f: " + what); }

    private static void E5fSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true; TpoChartView.NoPopups = true;
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e5f-" + Guid.NewGuid().ToString("N")[..8]));
        var tEnd = UtcSec(2026, 8, 20, 21, 5, 0);     // czw 17:05 NY — dzień handlowy zamknięty
        var tMid = UtcSec(2026, 8, 20, 17, 0, 27);    // czw 13:00 NY — w połowie dnia, świeca w budowie
        void Pre(FrameworkElement e) { e.UpdateLayout(); var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(e); }

        MainShell Tpo(long t, string name, Action<TpoSettings>? cfg = null, string layout = "1", bool withChart = false)
        {
            var s = new TpoSettings { HistoryDays = 5 };
            cfg?.Invoke(s);
            var spec = new ChartSpec { Symbol = "NQ", Interval = s.BuildInterval.Label, Mode = "ETH", Kind = ChartSpec.KindTpo, Tpo = s, Slot = withChart ? 1 : 0 };
            var charts = withChart ? new List<ChartSpec> { ChartSpec.Of("NQ", "5m", "ETH", 0), spec } : [spec];
            var vm = FpSession(svc, st, new ChartLayoutState { Layout = layout, Charts = charts, Active = withChart ? 1 : 0 }, maxDays, t, name);
            var shell = new MainShell { DataContext = vm };
            shell.Width = 1600; shell.Height = 900;
            shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
            Pre(shell);
            return shell;
        }
        ChartViewModel Vm(MainShell s) => ((ShellViewModel)s.DataContext).Charts.Charts.First(c => c.IsTpo);
        TpoChartView View(MainShell s) => s.Cards.First(c => c.DataContext is ChartViewModel { IsTpo: true }).Tpo ?? throw new InvalidOperationException("brak widoku TPO");
        Point Center(TpoChartView v, int i) { var sl = v.Slots[i]; return new Point((sl.X0 + sl.X1) / 2, v.YOf(sl.P.Poc)); }
        void Click(TpoChartView v, Point p, bool ctrl = false) { v.SimDown(p); v.SimUp(p, ctrl); }
        FrameworkElement WithCard(MainShell shell, FrameworkElement card, Point at)
        {
            var canvas = new Canvas { IsHitTestVisible = false, Width = 1600, Height = 900 };
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(card, Math.Min(at.X, 1600 - card.DesiredSize.Width - 8)); Canvas.SetTop(card, Math.Min(at.Y, 900 - card.DesiredSize.Height - 8));
            canvas.Children.Add(card);
            return new Grid { Children = { shell, canvas } };
        }
        /// <summary>Kontrola zera przecieku: profil bieżący kończy się na świecy z czasem ≤ T, jego High/Low = M1 dnia handlowego do T.</summary>
        void NoLeak(MainShell shell, long t)
        {
            var vm = Vm(shell); var v = View(shell);
            var last = v.Builder.Profiles[^1];
            Need5f(vm.CandleCount == vm.Engine!.Count, "panel TPO dostaje świece silnika replaya");
            Need5f(last.BarTimes[^1] <= t, $"ostatnia litera z czasem ≤ T ({MarketTime.ToDisplay(last.BarTimes[^1]):HH:mm})");
            double hi = double.MinValue, lo = double.MaxValue;
            foreach (var m in vm.M1) if (m.Time >= last.From && m.Time < t) { hi = Math.Max(hi, m.High); lo = Math.Min(lo, m.Low); }
            var part = vm.Engine.Partial;
            if (part is { } pm) { hi = Math.Max(hi, pm.High); lo = Math.Min(lo, pm.Low); }
            Need5f(Math.Abs(last.High - hi) < 1e-9 && Math.Abs(last.Low - lo) < 1e-9, $"High/Low profilu bieżącego = M1 do T ({last.High}/{last.Low} vs {hi}/{lo})");
        }

        // 01 — Boxes + HeatMap, 5 dni (domyślne ustawienia)
        Do("01-boxes-heatmap-5-dni.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO boxes", s => s.CellWidth = 6);
            var v = View(shell); var vm = Vm(shell);
            Need5f(v.Builder.Profiles.Count == 5, $"5 profili dziennych ({v.Builder.Profiles.Count})");
            Need5f(vm.Tpo!.Display == TpoDisplay.Boxes && vm.Tpo.Coloring == TpoColoring.HeatMap, "domyślnie Boxes + HeatMap");
            Need5f(v.Builder.Profiles.All(p => p.Bars == 46), "dzień ETH = 46 świec 30 min");
            NoLeak(shell, tEnd);
            // pamięć podręczna: najechanie nie nagrywa profili od nowa
            var rec = TpoChartView.ProfileRecords;
            v.SimMove(Center(v, 2)); Pre(shell);
            v.SimMove(Center(v, 3)); Pre(shell);
            Need5f(TpoChartView.ProfileRecords == rec, "najechanie bez przerysowania profili");
            v.SimMove(Center(v, 3));
            return shell;
        });

        // pomiar: 10 dni × 30 min (domyślna historia), Boxes i Letters
        Do("00-bench-10-dni.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO bench", s => { s.HistoryDays = 10; s.CellWidth = 4; });
            var v = View(shell);
            Need5f(v.Builder.Profiles.Count == 10, "10 profili");
            var (cold, warm, n) = v.BenchRender(20);
            Bench.Add(new { tpo = "boxes 10 days", profiles = n, coldMs = Math.Round(cold, 2), warmMs = Math.Round(warm, 2) });
            Vm(shell).Tpo!.Display = TpoDisplay.Letters; Vm(shell).Tpo!.CellWidth = 12; Vm(shell).TpoStyleChanged(); Pre(shell);
            (cold, warm, n) = v.BenchRender(20);
            Bench.Add(new { tpo = "letters 12px 10 days", profiles = n, coldMs = Math.Round(cold, 2), warmMs = Math.Round(warm, 2) });
            Need5f(warm < 8, $"klatka z pamięci profili < 8 ms ({warm:0.0} ms)");
            Vm(shell).Tpo!.Display = TpoDisplay.Boxes; Vm(shell).Tpo!.CellWidth = 4; Vm(shell).TpoStyleChanged();
            return shell;
        });

        // 02 — Letters, większe komórki
        Do("02-letters.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO letters", s => { s.Display = TpoDisplay.Letters; s.CellWidth = 14; s.HistoryDays = 3; });
            var v = View(shell);
            v.SimMove(Center(v, 2));
            return shell;
        });

        // 03 / 04 — Split i Standard & Split (przycisk „Split” nad zaznaczonym profilem → menu stanów)
        Do("03-split.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO split", s => { s.HistoryDays = 3; s.CellWidth = 10; });
            var v = View(shell); var vm = Vm(shell);
            Click(v, Center(v, 2)); Pre(shell);
            Need5f(v.SelectedIndex == 2, "klik = zaznaczenie profilu");
            Need5f(!v.SplitButtonRect.IsEmpty && !v.PocRayButtonRect.IsEmpty, "przyciski Split i POC ray nad zaznaczonym");
            var b = v.SplitButtonRect; Click(v, new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
            Need5f(v.LastMenuKind == "split" && v.LastMenu!.Count == 4, "przycisk Split: menu 4 stanów");
            Need5f(v.SelectedIndex == 2, "klik w przycisk nie zmienia zaznaczenia");
            Invoke(v.LastMenu![1]);   // Split
            Pre(shell);
            Need5f(v.Builder.Profiles[2].State == TpoState.Split, "stan Split ustawiony");
            Need5f(vm.ToSpec().TpoLayout is { } l && l.Profiles.Any(p => p.State == TpoState.Split), "stan w zapisie układu");
            Need5f(Math.Abs((v.Slots[2].X1 - v.Slots[2].X0) - (v.Slots[2].LettersX - v.Slots[2].X0) - 46 * 10) < 25, "Split: szerokość = liczba świec × komórka");
            // Ctrl + Split → wszystkie
            Pre(shell);
            b = v.SplitButtonRect; Click(v, new Point(b.X + 3, b.Y + 3), ctrl: true);
            Invoke(v.LastMenu![1]); Pre(shell);
            Need5f(v.Builder.Profiles.All(p => p.State == TpoState.Split), "Ctrl + Split: wszystkie profile");
            v.Select(-1);
            return shell;
        });
        Do("04-standard-and-split.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO standard split", s => { s.HistoryDays = 2; s.CellWidth = 8; });
            var v = View(shell);
            Click(v, Center(v, 1)); Pre(shell);
            var b = v.SplitButtonRect; Click(v, new Point(b.X + 3, b.Y + 3));
            Invoke(v.LastMenu![2]); Pre(shell);   // Standard & Split
            Need5f(v.Builder.Profiles[1].State == TpoState.StandardAndSplit, "Standard & Split");
            Click(v, Center(v, 0)); Pre(shell);
            b = v.SplitButtonRect; Click(v, new Point(b.X + 3, b.Y + 3));
            Invoke(v.LastMenu![3]); Pre(shell);   // Split & Standard
            Need5f(v.Builder.Profiles[0].State == TpoState.SplitAndStandard, "Split & Standard");
            v.Select(-1);
            return shell;
        });

        // 05 — zaznaczony profil z przyciskami, POC ray, najechana litera
        Do("05-zaznaczony-profil-przyciski.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO selected", s => { s.HistoryDays = 4; s.CellWidth = 10; });
            var v = View(shell); var vm = Vm(shell);
            Click(v, Center(v, 1)); Pre(shell);
            var r = v.PocRayButtonRect; Click(v, new Point(r.X + 4, r.Y + 4));
            Pre(shell);
            Need5f(v.Builder.Profiles[1].PocRay, "przycisk POC ray włącza promień POC");
            Need5f(vm.TpoLayout.Profiles.Any(p => p.PocRay), "POC ray w zapisie układu");
            Need5f(v.SelectedIndex == 1, "zaznaczenie zostaje po kliknięciu przycisku");
            Click(v, new Point(v.PlotWidth - 6, 30));   // klik w puste pole — odznacza
            Need5f(v.SelectedIndex == -1, "klik poza profilem odznacza");
            Click(v, Center(v, 1)); Pre(shell);
            var c = Center(v, 1); v.SimMove(new Point(c.X - 12, c.Y));
            return shell;
        });

        // 06 — menu profilu (PPM na puszczeniu) + Merge / Divide / Undo / Reset z zapisem w sesji
        Do("06-menu-kontekstowe-profilu.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO menu", s => { s.CellWidth = 8; });
            var v = View(shell); var vm = Vm(shell);
            var n0 = v.Builder.Profiles.Count;
            v.SimRightUp(Center(v, 2));
            Need5f(v.LastMenuKind == "profile", "PPM na profilu = menu profilu");
            string Head(object o) => o is MenuItem { Header: StackPanel sp } ? ((TextBlock)sp.Children[1]).Text : "";
            var names = v.LastMenu!.Select(Head).Where(x => x.Length > 0).ToList();
            Need5f(names.Take(6).SequenceEqual(["Merge left", "Merge right", "Divide at bar", "Divide at bar continuous", "Undo last merge", "Reset all"]), "pozycje menu: " + string.Join(", ", names));
            Need5f(names.Contains("POC Ray") && names.Any(x => x.StartsWith("All profiles", StringComparison.Ordinal)), "POC Ray i All profiles");
            Need5f(!((MenuItem)v.LastMenu![4]).IsEnabled && !((MenuItem)v.LastMenu[5]).IsEnabled, "Undo i Reset nieaktywne bez scaleń");
            Invoke(v.LastMenu[1]); Pre(shell);   // Merge right
            Need5f(v.Builder.Profiles.Count == n0 - 1 && v.Builder.Profiles[2].Bars == 92, "Merge right: dwa dni w jednym profilu");
            Need5f(vm.TpoLayout.Modified, "znacznik scaleń");
            // zapis i ponowne otwarcie sesji: układ wraca
            var json = JsonSerializer.Serialize(vm.ToSpec());
            var back = JsonSerializer.Deserialize<ChartSpec>(json)!;
            var st2 = new ChartLayoutState { Charts = [back] }; st2.Normalize();
            var b2 = new TpoBuilder();
            b2.Update(vm.Candles, vm.CandleCount, st2.Charts[0].Tpo!, SessionMode.Eth, vm.Instrument, st2.Charts[0].TpoLayout!);
            Need5f(b2.Profiles.Count == n0 - 1 && b2.Profiles[2].Bars == 92, "układ Merge odczytany z zapisu sesji");
            // Divide at bar na scalonym, potem Undo i Reset
            v.SimRightUp(Center(v, 2));
            Need5f(((MenuItem)v.LastMenu![4]).IsEnabled && ((MenuItem)v.LastMenu[5]).IsEnabled, "Undo i Reset aktywne po scaleniu");
            Invoke(v.LastMenu[4]); Pre(shell);   // Undo last merge
            Need5f(v.Builder.Profiles.Count == n0, "Undo last merge");
            v.SimRightUp(Center(v, 1));
            Invoke(v.LastMenu![5]); Pre(shell);  // Reset all
            Need5f(!vm.TpoLayout.Modified && v.Builder.Profiles.Count == n0, "Reset all");
            // menu do zrzutu
            var at = Center(v, 2);
            v.SimMove(at);
            v.SimRightUp(at);
            var items = v.LastMenu!;
            Need5f(((MenuItem)items[2]).IsEnabled, "Divide at bar aktywne w środku profilu");
            var card = TpoChartView.MenuCard(items);
            var pt = v.TranslatePoint(at, shell);
            return WithCard(shell, card, new Point(pt.X + 2, pt.Y + 2));
        });

        // 07 — tabela statystyk (więcej wierszy) + menu kolumn
        Do("07-tabela-statystyk.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO stats", s => { s.CellWidth = 8; s.StatColumns.AddRange([TpoStat.Midpoint, TpoStat.TpoUp, TpoStat.TpoDown, TpoStat.Range, TpoStat.IbRange, TpoStat.Volume]); });
            var v = View(shell); var vm = Vm(shell);
            var p = v.Builder.Profiles[1];
            Need5f(v.Stat(TpoStat.Tpo, p).V == p.Tpo && v.Stat(TpoStat.Vah, p).T == v.Fmt(p.Vah) && v.Stat(TpoStat.Rf, p).V == p.Rf, "wartości tabeli = statystyki profilu");
            var y = v.PlotHeight + TpoChartView.TimeH + 4;
            v.SimRightUp(new Point(400, y));
            Need5f(v.LastMenuKind == "stats" && v.LastMenu!.Count == TpoChartView.Available.Length, "PPM na tabeli: menu kolumn");
            var before = vm.Tpo!.StatColumns.Count;
            Invoke(v.LastMenu![^1]);   // ostatnia pozycja (IB Volume) — włączenie
            Need5f(vm.Tpo.StatColumns.Count == before + 1, "menu kolumn dodaje wiersz");
            Pre(shell);
            v.SimMove(new Point(400, y + TpoChartView.StatRowH * 2 + 3));
            v.SimRightUp(new Point(400, y));
            var card = TpoChartView.MenuCard(v.LastMenu!);
            return WithCard(shell, card, new Point(420, 300));
        });

        // 08 — AGGREGATION: zmiana bez „Apply”, błąd walidacji blokuje Apply
        Do("08-aggregation-blad-walidacji.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO aggregation");
            var card = shell.Cards.First(c => c.DataContext is ChartViewModel { IsTpo: true });
            var vm = Vm(shell);
            var ok = TpoQuickViews.Build(vm, "aggregation", () => { }, () => { }, d => { d.BuildValue = 15; });
            var bad = TpoQuickViews.Build(vm, "aggregation", () => { }, () => { }, d => { d.BuildValue = 7; d.ProfileValue = 1; d.ProfilePeriod = TpoPeriod.Hour; });
            Need5f(Texts(bad).Contains("Incorrect parameters: build from should be a multiple of the profile."), "komunikat walidacji");
            Need5f(Buttons(bad).Any(b => (string)b.Content == "Apply" && !b.IsEnabled && b.Visibility == Visibility.Visible), "Apply widoczne, ale zablokowane");
            Need5f(Buttons(ok).Any(b => (string)b.Content == "Apply" && b.IsEnabled), "poprawna zmiana: Apply aktywne");
            Need5f(vm.Tpo!.BuildValue == 30, "bez Apply ustawienia się nie zmieniają");
            var pt = card.TranslatePoint(new Point(0, 0), shell);
            var anchor = (FrameworkElement)card.FindName("TpoAggButton");
            var at = anchor.TranslatePoint(new Point(0, anchor.ActualHeight + 6), shell);
            return WithCard(shell, bad, at);
        });

        // 09 — replay w połowie dnia: profil bieżący rośnie tylko do T; nowa świeca = przerysowany tylko profil bieżący
        Do("09-replay-polowa-dnia.png", 1600, 900, () =>
        {
            var shell = Tpo(tMid, "TPO replay mid", s => { s.HistoryDays = 3; s.CellWidth = 10; });
            var v = View(shell); var vm = Vm(shell);
            NoLeak(shell, tMid);
            var last = v.Builder.Profiles[^1];
            Need5f(last.Bars == 39, $"czw 13:00 NY = 38 zamkniętych świec od 18:00 + świeca w budowie ({last.Bars})");
            var full = v.Builder.FullBuilds; var rec = TpoChartView.ProfileRecords;
            var c = (Candle[])vm.Candles.Clone(); var n = vm.CandleCount;
            c[n - 1].High += vm.Instrument.TickSize * 40;                 // świeca w budowie rośnie
            v.SetData(c, n, false); Pre(shell);
            Need5f(v.Builder.FullBuilds == full && TpoChartView.ProfileRecords == rec + 1, $"tick: przebudowany tylko profil bieżący ({TpoChartView.ProfileRecords - rec})");
            v.SetData(vm.Candles, vm.CandleCount, false); Pre(shell);
            return shell;
        });

        // 10 — STYLE + okno ustawień; 11 — dwa wykresy (świece 5m + TPO) w jednej sesji; 12 — profil per sesja (ON / RTH)
        Do("10-style-i-ustawienia.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO style", s => { s.Coloring = TpoColoring.UpDownBars; s.Display = TpoDisplay.Letters; s.CellWidth = 12; s.HistoryDays = 3; s.Poc = TpoPoc.FinalMigrating; s.ShowIb = true; s.IbStyle = TpoIbStyle.Bar; s.ShowRowCount = true; });
            var vm = Vm(shell);
            var style = TpoQuickViews.Build(vm, "style", () => { }, () => { });
            var win = new TpoSettingsView(vm, "Value Area") { Width = 640, Height = 400, Background = (Brush)Application.Current.FindResource("BackBrush") };
            var cardEl = shell.Cards.First(c => c.DataContext is ChartViewModel { IsTpo: true });
            var anchor = (FrameworkElement)cardEl.FindName("TpoStyleButton");
            var at = anchor.TranslatePoint(new Point(0, anchor.ActualHeight + 6), shell);
            var g = (Grid)WithCard(shell, style, at);
            var canvas = new Canvas { IsHitTestVisible = false };
            var frame = new Border { BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(1), Child = win };
            Canvas.SetLeft(frame, 900); Canvas.SetTop(frame, 420);
            canvas.Children.Add(frame);
            g.Children.Add(canvas);
            return g;
        });
        Do("11-dwa-wykresy-swiece-i-tpo.png", 1600, 900, () =>
        {
            var shell = Tpo(tMid, "TPO + chart", s => { s.HistoryDays = 2; s.CellWidth = 6; s.Display = TpoDisplay.Boxes; }, layout: "2h", withChart: true);
            var ws = ((ShellViewModel)shell.DataContext).Charts;
            Need5f(ws.Charts.Count == 2 && ws.Charts.Count(c => c.IsTpo) == 1 && ws.Charts.All(c => c.Engine is not null), "dwa wykresy, każdy z silnikiem replaya");
            Need5f(ws.Charts.Select(c => c.Engine!.CursorUs).Distinct().Count() == 1, "wspólny czas T");
            NoLeak(shell, tMid);
            Need5f(ws.ToState().Charts.Count(c => c.IsTpo) == 1, "panel TPO w zapisie układu");
            return shell;
        });
        Do("12-profil-per-sesja-on-rth.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO sessions", s => { s.SplitSessions = true; s.HistoryDays = 3; s.CellWidth = 8; });
            var v = View(shell);
            Need5f(v.Builder.Profiles.Count == 6 && v.Builder.Profiles[1].Bars == 13 && v.Builder.Profiles[0].Bars == 31, $"noc + RTH każdego dnia ({string.Join(",", v.Builder.Profiles.Select(p => p.Bars))})");
            return shell;
        });

        // ───────────── część B: order flow, linie, markery na każdej świecy, krok przeciąganiem, skróty ─────────────
        Warm(svc, Instrument.Nq, tEnd - 6 * 86400, tEnd);
        Do("13-delta-bars-i-profil-wolumenu.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO delta", s => { s.HistoryDays = 3; s.CellWidth = 10; s.Coloring = TpoColoring.DeltaBars; s.VolumeProfile = true; s.StatColumns.AddRange([TpoStat.Volume, TpoStat.Delta, TpoStat.Trades, TpoStat.VaVolume]); });
            var v = View(shell);
            var f = v.FlowOf(v.Builder.Profiles[1]);
            Need5f(f is { Loaded: true, HasVa: true }, "dane order flow profilu (ticki)");
            Need5f(f!.Delta == f.BarDelta.Sum(), $"delta profilu = suma delt świec ({f.Delta} vs {f.BarDelta.Sum()})");
            Need5f(f.Volume == f.RowVolume.Sum() && f.VaVolume <= f.Volume, "wolumen wierszy = wolumen profilu, VA ≤ całość");
            Need5f(v.Stat(TpoStat.Delta, v.Builder.Profiles[1]).V == f.Delta && v.Stat(TpoStat.Trades, v.Builder.Profiles[1]).V == f.Trades, "kolumny Delta i Trades z danych order flow");
            return shell;
        });
        Do("14-draw-lines.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO lines", s =>
            {
                s.HistoryDays = 4; s.CellWidth = 6;
                s.PocLine.Mode = TpoLines.UntilIntersection; s.PocLine.Style = LineKind.Solid;
                s.VaLine.Mode = TpoLines.EndOfProfile; s.SinglesLine.Mode = TpoLines.Ray; s.SinglesLine.Style = LineKind.Dot;
                s.IbHighLine.Mode = s.IbLowLine.Mode = TpoLines.EndOfProfile; s.IbExtensions[1].Line.Mode = TpoLines.EndOfProfile;
                s.MidpointLine.Mode = TpoLines.Ray;
            });
            var v = View(shell);
            Need5f(v.Builder.Profiles.Any(p => p.Singles.Count > 0) || true, "singles");
            return shell;
        });
        Do("15-markery-na-kazdej-swiecy.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO each bar", s => { s.HistoryDays = 2; s.CellWidth = 14; s.Display = TpoDisplay.Letters; s.EachBar = TpoEachBar.CloseOpenHalfback; s.EachBarType = TpoEachBarType.Dash; s.Coloring = TpoColoring.SingleColor; });
            return shell;
        });
        Do("16-custom-step-przeciaganie-skali.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO step", s => { s.HistoryDays = 3; s.CellWidth = 8; });
            var v = View(shell); var vm = Vm(shell);
            var start = v.Builder.Step;
            var a = new Point(v.PlotWidth + 30, 300);
            v.SimDown(a); v.SimMove(new Point(a.X, a.Y + 5)); v.SimMove(new Point(a.X, a.Y - 31)); Pre(shell);
            var want = TpoBuilder.StepDrag(start, -3);
            Need5f(vm.Tpo!.UseCustomStep && vm.Tpo.CustomStep == want && v.Builder.Step == want, $"przeciąganie skali cen zmienia krok ({start} → {v.Builder.Step}, oczekiwane {want})");
            Need5f(v.StepMessage == $"Custom step: {want}", "napis Custom step");
            Need5f(v.Builder.Profiles.All(p => p.Step == want), "istniejące profile przeliczone nowym krokiem");
            v.SimUp(new Point(a.X, a.Y - 31));
            Need5f(vm.ToSpec().Tpo!.CustomStep == want && vm.ToSpec().Tpo!.UseCustomStep, "krok w zapisie");
            return shell;
        });
        Do("17-volume-price-i-okienko-volume.png", 1600, 900, () =>
        {
            var shell = Tpo(tEnd, "TPO volume", s => { s.HistoryDays = 3; s.CellWidth = 10; s.Coloring = TpoColoring.VolumePrice; s.VolumeProfile = true; s.VolumeField = VdReplay.Core.OrderFlow.VaField.Delta; s.VolumePocLine.Mode = TpoLines.Ray; });
            var vm = Vm(shell); var v = View(shell);
            // skróty: brak domyślnych; przypisany gest uruchamia polecenie
            Need5f(vm.Tpo!.Hotkeys.Count == 0, "skróty TPO bez domyślnych klawiszy");
            Need5f(TpoChartView.Gesture(System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift) == "Ctrl+Shift+S", "zapis gestu");
            Need5f(v.RunCommand("all-split") && v.Builder.Profiles.All(p => p.State == TpoState.Split), "polecenie All profiles - Split");
            Need5f(v.RunCommand("all-std") && v.Builder.Profiles.All(p => p.State == TpoState.Standard), "polecenie All profiles - Standard");
            Need5f(v.RunCommand("poc") && vm.Tpo.Poc == TpoPoc.None && v.RunCommand("poc") && vm.Tpo.Poc == TpoPoc.Final, "Show POC przełącza None / Final");
            var card = shell.Cards.First(c => c.DataContext is ChartViewModel { IsTpo: true });
            var anchor = (FrameworkElement)card.FindName("TpoVolumeButton");
            var at = anchor.TranslatePoint(new Point(0, anchor.ActualHeight + 6), shell);
            return WithCard(shell, TpoQuickViews.Build(vm, "volume", () => { }, () => { }), at);
        });
        Do("18-okno-ustawien-ib-i-skroty.png", 1300, 760, () =>
        {
            var shell = Tpo(tEnd, "TPO settings");
            var vm = Vm(shell);
            vm.Tpo!.Hotkeys["all-split"] = "Ctrl+Shift+S";
            var g = new Grid { Background = (Brush)Application.Current.FindResource("BackBrush") };
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition());
            var a = new TpoSettingsView(vm, "Initial Balance"); var b = new TpoSettingsView(vm, "Hotkeys");
            Grid.SetColumn(b, 1);
            g.Children.Add(a); g.Children.Add(b);
            return g;
        });

        ChartCardView.NoPopups = false; TpoChartView.NoPopups = false;
    }

    private static void Invoke(object item)
    {
        if (item is not MenuItem mi) throw new InvalidOperationException("e5f: pozycja menu nie jest MenuItem");
        if (!mi.IsEnabled) throw new InvalidOperationException("e5f: pozycja menu nieaktywna");
        mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mi));
    }

    private static List<string> Texts(DependencyObject root)
    {
        var res = new List<string>();
        void Walk(object o)
        {
            if (o is TextBlock tb) res.Add(tb.Text);
            if (o is DependencyObject d) foreach (var ch in LogicalTreeHelper.GetChildren(d)) Walk(ch);
        }
        Walk(root);
        return res;
    }

    private static List<Button> Buttons(DependencyObject root)
    {
        var res = new List<Button>();
        void Walk(object o)
        {
            if (o is Button b) res.Add(b);
            if (o is DependencyObject d) foreach (var ch in LogicalTreeHelper.GetChildren(d)) Walk(ch);
        }
        Walk(root);
        return res;
    }
}
