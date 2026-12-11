using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>
/// Zrzuty etapu 5b (narzędzia rysowania, fala 1): lewy pasek, menu Drawing tools, wszystkie narzędzia narysowane ścieżką myszy, zaznaczony obiekt z paskiem,
/// okienka zębatka (Fibonacci, Rectangle), Ruler w trakcie pomiaru, te same rysunki na dwóch interwałach. Po drodze kontrole: maszyna stanów, magnes, trafienia,
/// przeciąganie (mysz i strzałki), blokada, Delete/Esc/PPM, zapis i wczytanie, cache rysunku. <c>--snapshots &lt;katalog&gt; --set e5b</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need5(bool ok, string what) { if (!ok) throw new InvalidOperationException("e5b: " + what); }

    private static void E5bSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;   // okienka (Text po postawieniu) nie otwierają się na ekranie przy zrzutach — karta zapisuje tylko prośbę
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e5b-" + Guid.NewGuid().ToString("N")[..8]));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);   // 09:52 NY
        void Pre(FrameworkElement e) { var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(e); }
        MainShell S(string name, int visible = 150, string iv = "5m") { var s = OptSession(svc, st, maxDays, t, visible, _ => { }, name, iv); Pre(s); return s; }
        ChartViewModel Vm(MainShell s) => ((ShellViewModel)s.DataContext).Charts.Active;

        // klik w świecę i cenę (ścieżka myszy: wciśnięcie + puszczenie w tym samym miejscu)
        void Click(CandleChart p, Point at) { p.SimDown(at); p.SimUp(at); }
        void Drag(CandleChart p, Point a, Point b) { p.SimDown(a); p.SimMove(new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2)); p.SimMove(b); p.SimUp(b); }
        Point Off(Point p, double dx, double dy) => new(p.X + dx, p.Y + dy);

        /// <summary>Wszystkie narzędzia fali 1 postawione myszą (bez Ruler — tymczasowy); zwraca indeks ostatniej świecy.</summary>
        int DrawAll(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t);
            int Count() => vm.Drawings.Count;
            DrawingObject Last() => vm.Drawings[^1];

            // Horizontal line: klik 3 px nad High świecy → magnes stawia dokładnie na High
            vm.ArmTool(DrawingTools.HLine);
            Need5(p.ActiveDrawTool == DrawingTools.HLine, "pasek → wykres: narzędzie nie dotarło");
            Click(p, Off(p.ScreenOf(L - 100, c[L - 100].High), 0, -3));
            Need5(Count() == 1 && Last().Points[0].P == c[L - 100].High, $"Horizontal line + magnes: {Last().Points[0].P} != High {c[L - 100].High}");
            Need5(vm.DrawTool is null && p.ActiveDrawTool is null, "po narysowaniu narzędzie powinno wrócić do kursora (Stay off)");
            // Vertical line
            vm.ArmTool(DrawingTools.VLine);
            Click(p, p.ScreenOf(L - 140, c[L - 140].High + 40));
            Need5(Count() == 2 && Last().Points[0].T == c[L - 140].Time + 150, "Vertical line: punkt na środku świecy");
            // Line: klik-klik (Low → High)
            vm.ArmTool(DrawingTools.Line);
            Click(p, p.ScreenOf(L - 146, c[L - 146].Low)); p.SimMove(p.ScreenOf(L - 130, c[L - 130].High));
            Click(p, p.ScreenOf(L - 118, c[L - 118].High));
            Need5(Count() == 3 && Last().Points.Count == 2 && Last().Points[0].P == c[L - 146].Low && Last().Points[1].P == c[L - 118].High, "Line klik-klik + magnes");
            // Rectangle: wciśnij-przeciągnij-puść
            vm.ArmTool(DrawingTools.Rect);
            Drag(p, p.ScreenOf(L - 54, c[L - 54].High + 6), p.ScreenOf(L - 38, c[L - 38].Low - 6));
            Need5(Count() == 4 && Last().Tool == DrawingTools.Rect && Last().Points[1].T > Last().Points[0].T, "Rectangle przeciągnięciem");
            // Circle
            vm.ArmTool(DrawingTools.Circle);
            var mid = (c[L - 26].High + c[L - 26].Low) / 2;
            vm.DrawingPrefs.Magnet = false;   // okrąg o zadanym promieniu stawiamy bez magnesu (środek nie może skoczyć na O/H/L/C)
            Click(p, p.ScreenOf(L - 26, mid)); Click(p, Off(p.ScreenOf(L - 26, mid), 46, 0));
            vm.DrawingPrefs.Magnet = true;
            Need5(Count() == 5 && Last().Tool == DrawingTools.Circle, "Circle");
            // Fibonacci retracement: szczyt → dołek spadku (0% przy dołku, 100% przy szczycie)
            vm.ArmTool(DrawingTools.FibRetracement);
            var hi = Enumerable.Range(L - 95, 16).MaxBy(i => c[i].High); var lo = Enumerable.Range(L - 68, 12).MinBy(i => c[i].Low);
            Click(p, p.ScreenOf(hi, c[hi].High)); Click(p, p.ScreenOf(lo, c[lo].Low));
            Need5(Count() == 6 && Last().Points[0].P == c[hi].High && Last().Points[1].P == c[lo].Low, "Fibonacci + magnes");
            // Up / Down arrow
            vm.ArmTool(DrawingTools.UpArrow); Click(p, p.ScreenOf(L - 110, c[L - 110].Low));
            vm.ArmTool(DrawingTools.DownArrow); Click(p, p.ScreenOf(L - 104, c[L - 104].High));
            Need5(Count() == 8 && vm.Drawings[^2].Points[0].P == c[L - 110].Low, "Up/Down arrow");
            // Text: po puszczeniu karta dostaje prośbę o okienko zębatka (Text wpisuje się tam)
            ChartCardView.LastSettingsRequest = 0;
            vm.ArmTool(DrawingTools.Text); Click(p, p.ScreenOf(L - 128, c[L - 128].High + 30));
            Need5(Count() == 9 && ChartCardView.LastSettingsRequest == Last().Id, "Text: okienko ustawień po puszczeniu myszy");
            Last().Style.Text = "London high" + "\n" + "swept"; p.DrawingEdited();
            // Price targets: wejście na Close, stop pod Low; cel = 2R
            vm.ArmTool(DrawingTools.PriceTargets);
            var e0 = c[L - 14].Close;
            Click(p, p.ScreenOf(L - 14, e0)); Click(p, Off(p.ScreenOf(L - 3, c[L - 14].Low - 8), 0, 0));
            var pt = Last();
            Need5(Count() == 10 && pt.Points.Count == 3 && Math.Abs(pt.Points[2].P - (e0 + 2 * (e0 - pt.Points[1].P))) < 0.26, "Price targets: cel 2R");
            Pre(shell);
            return L;
        }

        // 1. lewy pasek (narzędzie Line aktywne, magnes włączony)
        Do("01-pasek-lewy.png", 1600, 900, () =>
        {
            var shell = S("pasek");
            Vm(shell).ArmTool(DrawingTools.Line);
            var bar = shell.ChartCard.DrawBar!;
            Need5(bar.Buttons.Any(b => Equals(b.Tag, DrawingTools.Line) && b.Foreground == Application.Current.FindResource("AccentBrush")), "aktywne narzędzie podświetlone na pasku");
            Need5(DrawingTools.DefaultFavorites.All(f => bar.Buttons.Any(b => Equals(b.Tag, f))), "ulubione na pasku");
            return shell;
        });
        Do("01-pasek-lewy-zoom.png", 300, 900, () => { var sh = S("pasek zoom"); Vm(sh).ArmTool(DrawingTools.Line); Pre(sh); return Zoom(sh, new Rect(236, 60, 150, 450), 2); });

        // 2. pełne menu Drawing tools (całe, bez przewijania) i menu otwarte przy pasku
        Do("02-menu-pelne.png", 300, 2000, () =>
        {
            var vm = Vm(S("menu"));
            vm.DrawingPrefs.ToggleFavorite(DrawingTools.Text); vm.DrawingPrefsChanged();   // gwiazdka dodaje Text do ulubionych
            Need5(vm.DrawingPrefs.IsFavorite(DrawingTools.Text), "gwiazdka");
            var card = DrawingViews.Menu(vm, () => { }, 5000);
            return new Grid { Background = (Brush)Application.Current.FindResource("BackBrush"), Children = { card }, VerticalAlignment = VerticalAlignment.Top };
        });
        Do("03-menu-przy-pasku.png", 1600, 900, () =>
        {
            var shell = S("menu przy pasku");
            var vm = Vm(shell);
            var card = DrawingViews.Menu(vm, () => { }, 700);
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var bar = shell.ChartCard.DrawBar!;
            var anchor = bar.Buttons.First(b => Equals(b.Tag, "menu"));
            var pt = anchor.TranslatePoint(new Point(anchor.ActualWidth + 6, 0), shell);
            var canvas = new Canvas { IsHitTestVisible = false };
            Canvas.SetLeft(card, pt.X); Canvas.SetTop(card, Math.Max(8, Math.Min(pt.Y - 200, 900 - card.DesiredSize.Height - 8)));
            canvas.Children.Add(card);
            return new Grid { Width = 1600, Height = 900, Children = { shell, canvas } };
        });

        // 3. wszystkie narzędzia narysowane myszą + kontrole interakcji
        Do("04-wszystkie-narzedzia.png", 1600, 900, () =>
        {
            var shell = S("wszystkie");
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = DrawAll(shell);
            p.SelectDrawing(0); Pre(shell);

            // cache: najechanie myszą i gumowa nitka nie przebudowują rysunku wykresu
            var ver = p.BaseVersion;
            foreach (var x in new[] { 300.0, 420, 640, 900 }) p.SimMove(new Point(x, 300));
            vm.ArmTool(DrawingTools.Line); p.SimDown(new Point(500, 400)); p.SimUp(new Point(500, 400));
            foreach (var x in new[] { 520.0, 560, 610 }) p.SimMove(new Point(x, 360));
            Need5(p.BaseVersion == ver, $"hover/gumowa nitka przebudowały rysunek ({p.BaseVersion - ver}x)");
            // PPM anuluje rysowanie (bez obiektu), Esc też
            var n = vm.Drawings.Count;
            p.SimRightUp();
            Need5(vm.Drawings.Count == n && vm.DrawTool is null && p.ActiveDrawTool is null, "PPM anuluje");
            vm.ArmTool(DrawingTools.Rect); p.SimDown(new Point(500, 400)); p.SimUp(new Point(500, 400));
            Need5(p.SimKey(Key.Escape) && vm.Drawings.Count == n && vm.DrawTool is null, "Esc anuluje");
            Pre(shell);
            return shell;
        });

        // 4. zaznaczony prostokąt z paskiem obiektu; przeciąganie całości (mysz + strzałki), punktu, blokada, Delete
        Do("05-zaznaczony-obiekt-pasek.png", 1600, 900, () =>
        {
            var shell = S("zaznaczony");
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = DrawAll(shell);
            var rect = vm.Drawings.First(d => d.Tool == DrawingTools.Rect);
            var before = rect.Points.ToList();
            var a = p.ScreenOf(L - 46, (rect.Points[0].P + rect.Points[1].P) / 2);   // środek wypełnionego prostokąta
            p.SimDown(a);
            Need5(p.PrimaryDrawing == rect, "klik w wypełnienie zaznacza prostokąt");
            var verDown = p.BaseVersion;
            p.SimMove(Off(a, 0.5, 0)); p.SimMove(Off(a, p.BarWidth * 2, 0));   // +2 świece
            var verDrag = p.BaseVersion;
            Need5(CandleChart.DragKey(Key.Right) && CandleChart.DragKey(Key.Up), "strzałki w trakcie przeciągania");
            p.SimMove(Off(a, p.BarWidth * 2, 0));
            Need5(p.BaseVersion == verDrag, "przeciąganie odświeża tylko nakładkę");
            p.SimUp(Off(a, p.BarWidth * 2, 0));
            var ax = new TimeAxis(c, vm.CandleCount, 300);
            Need5(Math.Abs(ax.Index(rect.Points[0].T) - ax.Index(before[0].T) - 3) < 1e-6, $"przesunięcie o 2 świece myszą + 1 strzałką: {ax.Index(rect.Points[0].T) - ax.Index(before[0].T)}");
            Need5(Math.Abs(rect.Points[0].P - before[0].P - 0.25) < 1e-9, "strzałka w górę = +1 tick");
            Need5(verDrag > verDown, "początek przeciągania przenosi obiekt na nakładkę");
            // punkt: prawy dolny róg ciągnięty o 2 świece
            vm.DrawingPrefs.Magnet = false;   // bez magnesu: róg idzie dokładnie o 2 świece (magnes mógłby wybrać sąsiednią)
            var corner = p.HandleScreen(rect, 1);
            p.SimDown(corner); p.SimMove(Off(corner, p.BarWidth * 2, 0)); p.SimUp(Off(corner, p.BarWidth * 2, 0));
            Need5(Math.Abs(ax.Index(rect.Points[1].T) - ax.Index(before[1].T) - 5) < 1e-6 && Math.Abs(ax.Index(rect.Points[0].T) - ax.Index(before[0].T) - 3) < 1e-6, $"przeciąganie uchwytu rusza tylko ten punkt: d0 {ax.Index(rect.Points[0].T) - ax.Index(before[0].T)}, d1 {ax.Index(rect.Points[1].T) - ax.Index(before[1].T)}");
            // Horizontal line przeciągana za uchwyt zmienia tylko cenę
            var hl = vm.Drawings.First(d => d.Tool == DrawingTools.HLine);
            var hT = hl.Points[0].T;
            vm.DrawingPrefs.Magnet = true;
            var hp = p.HandleScreen(hl, 0);
            p.SimDown(hp); p.SimMove(Off(hp, 40, 30)); p.SimUp(Off(hp, 40, 30));
            Need5(hl.Points[0].T == hT && hl.Points[0].P != c[L - 100].High, "Horizontal line: przeciąganie tylko w cenie");
            // blokada: zablokowany obiekt nie rusza się
            hl.Locked = true; p.DrawingEdited(); Pre(shell);
            var hp2 = p.HandleScreen(hl, 0);
            var lockedP = hl.Points[0].P;
            p.SimDown(hp2); p.SimMove(Off(hp2, 0, 50)); p.SimUp(Off(hp2, 0, 50));
            Need5(hl.Points[0].P == lockedP && p.PrimaryDrawing == hl, "Lock location");
            // Delete usuwa zaznaczony
            var n = vm.Drawings.Count;
            Need5(p.SimKey(Key.Delete) && vm.Drawings.Count == n - 1 && !vm.Drawings.Contains(hl), "Delete");
            // zaznaczenie prostokąta → pasek obiektu przy nim
            p.SimDown(a); p.SimUp(a);
            Pre(shell); System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
            Need5(shell.ChartCard.ObjectBarView is { } ob && Equals(ob.Tag, rect.Id), "pasek obiektu");
            return shell;
        });
        Do("05-zaznaczony-obiekt-pasek-zoom.png", 1000, 560, () =>
        {
            var shell = S("zaznaczony zoom");
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            DrawAll(shell);
            var rect = vm.Drawings.First(d => d.Tool == DrawingTools.Rect);
            p.SelectDrawing(rect.Id); Pre(shell);
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
            var b = p.SelectionBounds()!.Value;
            var pt = p.TranslatePoint(new Point(b.Left, b.Top), shell);
            return Zoom(shell, new Rect(Math.Max(0, pt.X - 200), Math.Max(0, pt.Y - 120), 500, 280), 2);
        });

        // 5. okienka zębatka: Fibonacci i Rectangle (te same co z paska obiektu)
        FrameworkElement SettingsOver(string tool, string name)
        {
            var shell = S(name);
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            DrawAll(shell);
            var d = vm.Drawings.First(x => x.Tool == tool);
            p.SelectDrawing(d.Id); Pre(shell);
            var card = DrawingViews.Settings(vm, p, d, () => { });
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var b = p.SelectionBounds()!.Value;
            var pt = p.TranslatePoint(new Point(b.Right + 20, 40), shell);
            var canvas = new Canvas { IsHitTestVisible = false };
            Canvas.SetLeft(card, Math.Min(pt.X, 1600 - card.DesiredSize.Width - 90)); Canvas.SetTop(card, 40);
            canvas.Children.Add(card);
            return new Grid { Width = 1600, Height = 900, Children = { shell, canvas } };
        }
        Do("06-okienko-fibonacci.png", 1600, 900, () => SettingsOver(DrawingTools.FibRetracement, "fib settings"));
        Do("07-okienko-rectangle.png", 1600, 900, () => SettingsOver(DrawingTools.Rect, "rect settings"));
        Do("07b-okienko-price-targets.png", 1600, 900, () => SettingsOver(DrawingTools.PriceTargets, "pt settings"));

        // 6. Ruler w trakcie pomiaru (pierwszy klik postawiony, kursor dalej) i po pomiarze (tymczasowy: nie trafia do rysunków)
        Do("08-ruler-w-trakcie.png", 1600, 900, () =>
        {
            var shell = S("ruler", 90);
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t);
            var lo = Enumerable.Range(L - 40, 30).MinBy(i => c[i].Low); var hi = Enumerable.Range(lo + 1, L - lo).MaxBy(i => c[i].High);
            vm.ArmTool(DrawingTools.Ruler);
            Click(p, p.ScreenOf(lo, c[lo].Low));
            p.SimMove(Off(p.ScreenOf(hi, c[hi].High), 2, 3));
            Need5(vm.Drawings.Count == 0, "Ruler nie jest zapisywanym rysunkiem");
            var st2 = vm.Candles.Skip(lo).Take(hi - lo + 1).Sum(k => k.Volume);
            Bench.Add(new { e5b_ruler = new { from = c[lo].Low, to = c[hi].High, bars = hi - lo, volume = st2 } });
            return shell;
        });
        Do("09-ruler-po-pomiarze.png", 1600, 900, () =>
        {
            var shell = S("ruler done", 90);
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t);
            var lo = Enumerable.Range(L - 40, 30).MinBy(i => c[i].Low); var hi = Enumerable.Range(lo + 1, L - lo).MaxBy(i => c[i].High);
            vm.ArmTool(DrawingTools.Ruler);
            Click(p, p.ScreenOf(lo, c[lo].Low)); Click(p, p.ScreenOf(hi, c[hi].High));
            Need5(p.RulerObject is { } r && vm.Drawings.Count == 0, "Ruler po pomiarze zostaje do następnego kliknięcia");
            var rs = p.RulerStatsOf(p.RulerObject!);
            Need5(rs.Bars == hi - lo && Math.Abs(rs.DeltaPrice - (c[hi].High - c[lo].Low)) < 1e-9 && rs.Volume == c.Skip(lo).Take(hi - lo + 1).Sum(k => k.Volume), "pomiar Ruler");
            Need5(vm.ToSpec() is not null && Vm(shell).Owner!.ToState().Drawings is null, "Ruler nie trafia do sesji");
            return shell;
        });

        // 7. zapis i wczytanie: rysunki NQ widać na drugim wykresie NQ (1m) po odtworzeniu sesji z JSON
        Do("10-te-same-rysunki-5m-i-1m.png", 1600, 900, () =>
        {
            var shell = S("zapis");
            var vm = Vm(shell);
            DrawAll(shell);
            vm.Drawings.First(d => d.Tool == DrawingTools.Rect).Style.Color = ColorHex("VaPick10Brush");
            var state = vm.Owner!.ToState();
            var json = JsonSerializer.Serialize(state);
            var back = JsonSerializer.Deserialize<ChartLayoutState>(json)!;
            back.Layout = "2h";
            back.Charts.Add(ChartSpec.Of("NQ", "1m", "ETH", 1));
            var vm2 = FpSession(svc, st, back, maxDays, t, "zapis 2");
            var s2 = new MainShell { DataContext = vm2 };
            s2.Width = 1600; s2.Height = 900; s2.Measure(new Size(1600, 900)); s2.Arrange(new Rect(0, 0, 1600, 900)); s2.UpdateLayout();
            var cards = s2.Cards.ToList();
            cards[0].Plot.SetView(t, 150); cards[1].Plot.SetView(t, 150 * 5);
            Pre(s2);
            var a = vm2.Charts.Charts[0]; var b = vm2.Charts.Charts[1];
            Need5(a.Drawings.Count == 10 && ReferenceEquals(a.Drawings, b.Drawings), "po wczytaniu: 10 rysunków, wspólna lista obu wykresów NQ");
            Need5(a.Drawings.First(d => d.Tool == DrawingTools.Rect).Style.Color == ColorHex("VaPick10Brush"), "styl po wczytaniu");
            // zmiana na jednym wykresie widoczna na drugim (to samo id, ta sama lista)
            var hl = a.Drawings.First(d => d.Tool == DrawingTools.HLine);
            cards[0].Plot.SelectDrawing(hl.Id); cards[0].Plot.SimKey(Key.Delete);
            Need5(!b.Drawings.Contains(hl), "usunięcie na 5m znika z 1m");
            Pre(s2);
            return s2;
        });

        // 8. Set as default: nowy prostokąt dostaje zapisany styl
        Do("11-set-as-default.png", 1600, 900, () =>
        {
            var shell = S("default");
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t);
            vm.ArmTool(DrawingTools.Rect);
            Drag(p, p.ScreenOf(L - 60, c[L - 60].High), p.ScreenOf(L - 40, c[L - 40].Low));
            var r1 = vm.Drawings[^1];
            r1.Style.Color = ColorHex("VaPick02Brush"); r1.Style.FillOpacity = 30; r1.Style.MiddleLine = true; r1.Style.ShowLabel = true; p.DrawingEdited();
            vm.DrawingPrefs.Defaults[DrawingTools.Rect] = r1.Style.Clone(); vm.DrawingPrefsChanged();
            vm.ArmTool(DrawingTools.Rect);
            Drag(p, p.ScreenOf(L - 30, c[L - 30].High), p.ScreenOf(L - 10, c[L - 10].Low));
            var r2 = vm.Drawings[^1];
            Need5(r2 != r1 && r2.Style.Color == r1.Style.Color && r2.Style.MiddleLine && r2.Style != r1.Style, "Set as default → styl nowego obiektu (kopia)");
            Need5(vm.Owner!.DrawingPrefs == vm.DrawingPrefs, "ustawienia globalne");
            Pre(shell);
            return shell;
        });
        ChartCardView.NoPopups = false;
    }

    private static string ColorHex(string key)
    {
        var c = ((SolidColorBrush)Application.Current.FindResource(key)).Color;
        return VdReplay.Core.OrderFlow.ProfileColor.Format(c.R, c.G, c.B);
    }
}
