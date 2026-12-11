using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 5c — rysunki: prostokąt z 8 uchwytami (4 okrągłe narożniki, 4 kwadratowe środki boków) i linią środkową, słaby magnes
/// (punkt na High świecy, gdy kursor jest ≤ 8 px od niej — także przy przeciąganiu uchwytu i Horizontal line; dalej cena kursora zaokrąglona do ticka), magnes wyłączony = tick. Ścieżka myszy jak w e5b.
/// </summary>
public static partial class Snapshots
{
    private static void Need5c(bool ok, string what) { if (!ok) throw new InvalidOperationException("e5c: " + what); }

    private static void E5cDrawShots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e5c-dr-" + Guid.NewGuid().ToString("N")[..8]));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);
        void Pre(FrameworkElement e) { var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(e); }
        MainShell S(string name, int visible = 60) { var s = OptSession(svc, st, maxDays, t, visible, _ => { }, name); Pre(s); return s; }
        ChartViewModel Vm(MainShell s) => ((ShellViewModel)s.DataContext).Charts.Active;
        void Click(CandleChart p, Point at) { p.SimDown(at); p.SimUp(at); }
        void Drag(CandleChart p, Point a, Point b) { p.SimDown(a); p.SimMove(new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2)); p.SimMove(b); p.SimUp(b); }
        Point Off(Point p, double dx, double dy) => new(p.X + dx, p.Y + dy);

        /// <summary>Prostokąt przeciągnięciem przez kilka świec; zostaje zaznaczony.</summary>
        DrawingObject Rect(MainShell shell, out int L, int from = 30, int to = 14)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            L = p.IndexOfTime(t);
            vm.ArmTool(DrawingTools.Rect);
            Drag(p, p.ScreenOf(L - from, c[L - from].High + 4), p.ScreenOf(L - to, c[L - to].Low - 4));
            var r = vm.Drawings[^1];
            Need5c(r.Tool == DrawingTools.Rect && r.Style.MiddleLine, "nowy prostokąt ma linię środkową");
            Need5c(p.PrimaryDrawing == r, "nowy prostokąt zaznaczony");
            return r;
        }

        Do("02-prostokat-8-uchwytow.png", 1600, 900, () =>
        {
            var shell = S("prostokat 8 uchwytow");
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var r = Rect(shell, out var L);
            Pre(shell);
            var hs = Enumerable.Range(0, 8).Select(k => p.HandleScreen(r, k)).ToList();
            Need5c(hs.Distinct().Count() == 8, "8 różnych uchwytów");
            // każdy uchwyt trafialny: klik 6 px od środka uchwytu trafia właśnie ten uchwyt (promień 9 px)
            for (var k = 0; k < 8; k++) Need5c(p.DrawingHit(Off(hs[k], 4, -4)) is var (o, h) && o == r && h == k, $"uchwyt {k} trafialny");
            // górna krawędź (kwadrat): z magnesem (kursor 4 px nad High świecy) cena = O/H/L/C świecy pod kursorem, czas i drugi punkt bez zmian
            var before = r.Points.ToList();
            var top = hs[4]; var tc = p.IndexAt(top.X + p.BarWidth * 3);
            var target = new Point(top.X + p.BarWidth * 3, p.ScreenOf(tc, c[tc].High).Y - 4);
            p.SimDown(top); p.SimMove(Off(top, 0, -10)); p.SimMove(target); p.SimUp(target);
            Need5c(r.Points[0].T == before[0].T && r.Points[1] == before[1], "krawędź rusza tylko cenę jednego punktu");
            Need5c(r.Points[0].P != before[0].P, "krawędź się przesunęła");
            var col = p.IndexAt(target.X);
            Need5c(new[] { c[col].Open, c[col].High, c[col].Low, c[col].Close }.Contains(r.Points[0].P), $"magnes przy przeciąganiu krawędzi: {r.Points[0].P} nie jest O/H/L/C świecy {col}");
            // prawa krawędź bez magnesu: tylko czas drugiego punktu (+2 świece)
            vm.DrawingPrefs.Magnet = false; Pre(shell);
            var b1 = r.Points.ToList();
            var right = p.HandleScreen(r, 7);
            p.SimDown(right); p.SimMove(Off(right, 1, 0)); p.SimMove(Off(right, p.BarWidth * 2, 0)); p.SimUp(Off(right, p.BarWidth * 2, 0));
            Need5c(r.Points[0] == b1[0] && r.Points[1].P == b1[1].P && r.Points[1].T == b1[1].T + 600, "prawa krawędź: +2 świece, cena bez zmian");
            vm.DrawingPrefs.Magnet = true;
            p.SelectDrawing(r.Id); Pre(shell);
            return shell;
        });
        Do("02b-prostokat-8-uchwytow-zoom.png", 990, 555, () =>
        {
            var shell = S("prostokat zoom", 140);
            var p = shell.ChartCard.Plot;
            var r = Rect(shell, out _, 12, 6);
            Pre(shell); System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
            var b = p.SelectionBounds()!.Value;
            var pt = p.TranslatePoint(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2), shell);
            return Zoom(shell, new Rect(Math.Clamp(pt.X - 220, 0, 1600 - 440), Math.Clamp(pt.Y - 123, 0, 900 - 247), 440, 247), 2.25);
        });

        Do("03-magnes-punkt-na-high.png", 1600, 900, () =>
        {
            var shell = S("magnes");
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t);
            Need5c(vm.DrawingPrefs.Magnet, "magnes domyślnie włączony");
            // słaby magnes (08.12): klik 30 px nad High → cena kursora (tick), nie High; klik 6 px nad High → dokładnie High
            var k1 = L - 40;
            vm.ArmTool(DrawingTools.HLine);
            Click(p, Off(p.ScreenOf(k1, c[k1].High), 0, -30));
            var far = vm.Drawings[^1];
            Need5c(far.Points[0].P > c[k1].High && Math.Abs(far.Points[0].P / 0.25 - Math.Round(far.Points[0].P / 0.25)) < 1e-9, $"słaby magnes: 30 px nad High nie przyciąga ({far.Points[0].P} vs High {c[k1].High})");
            vm.Drawings.Remove(far); vm.DrawingPrefsChanged();
            vm.ArmTool(DrawingTools.HLine);
            Click(p, Off(p.ScreenOf(k1, c[k1].High), 0, -6));
            var hl = vm.Drawings[^1];
            Need5c(hl.Points[0].P == c[k1].High, $"słaby magnes: Horizontal line 6 px nad High {hl.Points[0].P} != High {c[k1].High}");
            // Line: początek 5 px pod Low, koniec 5 px nad High
            var k2 = L - 28; var k3 = L - 12;
            vm.ArmTool(DrawingTools.Line);
            Click(p, Off(p.ScreenOf(k2, c[k2].Low), 0, 5)); Click(p, Off(p.ScreenOf(k3, c[k3].High), 0, -5));
            var ln = vm.Drawings[^1];
            Need5c(ln.Points[0].P == c[k2].Low && ln.Points[1].P == c[k3].High, "słaby magnes: Line na Low i High");
            // Horizontal line przeciągnięta za linię (nie za uchwyt): też magnes
            p.SelectDrawing(hl.Id); Pre(shell);
            var on = new Point(p.ScreenOf(k1, c[k1].High).X - 200, p.ScreenOf(k1, c[k1].High).Y);
            var k4 = p.IndexAt(on.X + 60);
            var dest = new Point(on.X + 60, p.ScreenOf(k4, c[k4].Low).Y + 5);
            p.SimDown(on); p.SimMove(Off(on, 0, 5)); p.SimMove(dest); p.SimUp(dest);
            Need5c(hl.Points[0].P == c[k4].Low, $"Horizontal line przeciągana: magnes do Low świecy pod kursorem ({hl.Points[0].P} vs {c[k4].Low})");
            // bez magnesu: cena zaokrąglona do ticka, nie do OHLC
            vm.DrawingPrefs.Magnet = false;
            vm.ArmTool(DrawingTools.HLine);
            var free = Off(p.ScreenOf(L - 50, c[L - 50].High), 0, -37);
            Click(p, free);
            var h2 = vm.Drawings[^1];
            Need5c(Math.Abs(h2.Points[0].P / 0.25 - Math.Round(h2.Points[0].P / 0.25)) < 1e-9 && h2.Points[0].P != c[L - 50].High, "magnes wyłączony = tick");
            vm.Drawings.Remove(h2); vm.DrawingPrefs.Magnet = true; vm.DrawingPrefsChanged();
            p.SelectDrawing(ln.Id);
            Pre(shell);
            return shell;
        });
        Do("03b-pasek-magnes-wlaczony-zoom.png", 300, 600, () =>
        {
            var sh = S("magnes pasek");
            Pre(sh);
            return Zoom(sh, new Rect(236, 300, 150, 300), 2);
        });
    }
}
