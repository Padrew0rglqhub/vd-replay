using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole Minotauro Move Up / Down (e5f, <c>--snapshots &lt;katalog&gt; --set minotauro</c>): oba narzędzia narysowane ścieżką myszy (4 kliknięcia),
/// zaznaczone z uchwytami, okienko zębatka. Po drodze: magnes na punkcie 1, ceny poziomów i pudełek z <see cref="DrawingGeometry.MinotauroPrice"/>, trafienie w ramkę pudełka,
/// uchwyty 3–4 na wysokości punktu 2 i przeciąganie uchwytu 4 (rusza tylko czas).
/// </summary>
public static partial class Snapshots
{
    private static void NeedMino(bool ok, string what) { if (!ok) throw new InvalidOperationException("minotauro: " + what); }

    private static void MinotauroSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-mino-" + Guid.NewGuid().ToString("N")[..8]));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);   // 09:52 NY
        void Pre(FrameworkElement e) { var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(e); }
        void Idle() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
        MainShell S(string name) { var s = OptSession(svc, st, maxDays, t, 150, o => { foreach (var x in o.Separators.Values) x.Enabled = false; foreach (var l in o.Levels.Values) l.Enabled = false; }, name); Pre(s); return s; }
        ChartViewModel Vm(MainShell s) => ((ShellViewModel)s.DataContext).Charts.Active;
        Point Mid(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

        DrawingObject Draw(MainShell shell, string tool, params Point[] clicks)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var n = vm.Drawings.Count;
            vm.ArmTool(tool);
            NeedMino(p.ActiveDrawTool == tool, tool + ": narzędzie nie dotarło do wykresu");
            for (var i = 0; i < clicks.Length; i++)
            {
                p.SimDown(clicks[i]); p.SimUp(clicks[i]);
                if (i + 1 < clicks.Length) p.SimMove(Mid(clicks[i], clicks[i + 1]));
            }
            NeedMino(vm.Drawings.Count == n + 1 && vm.Drawings[^1].Tool == tool, $"{tool}: obiekt nie powstał po {clicks.Length} kliknięciach");
            NeedMino(vm.DrawTool is null && p.ActiveDrawTool is null, tool + ": po narysowaniu narzędzie wraca do kursora");
            return vm.Drawings[^1];
        }

        List<DrawingObject> Both(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t);
            double lo = double.MaxValue, hi = double.MinValue;
            for (var i = L - 149; i <= L; i++) { lo = Math.Min(lo, c[i].Low); hi = Math.Max(hi, c[i].High); }
            double pr(double f) => lo + f * (hi - lo);
            vm.DrawingPrefs.Magnet = true;
            // Move Up (prawa strona, nisko): 1. klik 3 px nad High świecy (magnes), 2. niżej → cele w górę; pudełka między klikami 3 i 4 (ich wysokość bez znaczenia)
            var k0 = Enumerable.Range(L - 42, 10).MinBy(i => Math.Abs(c[i].High - pr(0.22)));
            var up0 = p.ScreenOf(k0, c[k0].High); up0.Y -= 3;
            var up = Draw(shell, DrawingTools.MinotauroUp, up0, p.ScreenOf(L - 27, c[k0].High - 0.07 * (hi - lo)), p.ScreenOf(L - 22, pr(0.95)), p.ScreenOf(L - 6, pr(0.05)));
            NeedMino(up.Points[0].P == c[k0].High, "Move Up: magnes na High pierwszej świecy");
            NeedMino(up.Style.Levels!.Count == 7 && up.Style.LabelMode == FibLabelMode.Percent, "Move Up: 7 poziomów, podpisy w %");
            // Move Down (lewa strona, wysoko): 1. klik wyżej, 2. niżej → 0% na pierwszym kliku, cele w dół
            var down = Draw(shell, DrawingTools.MinotauroDown, p.ScreenOf(L - 138, pr(0.84)), p.ScreenOf(L - 128, pr(0.76)), p.ScreenOf(L - 118, pr(0.1)), p.ScreenOf(L - 98, pr(0.9)));
            Pre(shell);
            foreach (var d in new[] { up, down })
            {
                var isDown = d == down;
                var h1 = p.HandleScreen(d, 1); var h2 = p.HandleScreen(d, 2); var h3 = p.HandleScreen(d, 3);
                NeedMino(Math.Abs(h2.Y - h1.Y) < 0.5 && Math.Abs(h3.Y - h1.Y) < 0.5, d.Tool + ": uchwyty 3–4 na wysokości punktu 2");
                // ramka pudełka 129 → 161,8: prawa krawędź (x punktu 4) w połowie wysokości
                var (blo, bhi) = DrawingGeometry.MinotauroBox(d.Points[0].P, d.Points[1].P, 129, 161.8, isDown);
                var yMid = (p.ScreenOf(L, blo).Y + p.ScreenOf(L, bhi).Y) / 2;
                NeedMino(p.DrawingHit(new Point(h3.X + 1, yMid)).Obj == d, d.Tool + ": trafienie w ramkę pudełka 129 → 161,8%");
                NeedMino(p.DrawingHit(new Point(Mid(h2, h3).X, yMid)).Obj != d, d.Tool + ": wnętrze pudełka bez wypełnienia nie łapie myszy");
                // poziom 229 w kierunku narzędzia: Up — nad punktami, Down — pod nimi
                var p229 = DrawingGeometry.MinotauroPrice(d.Points[0].P, d.Points[1].P, 229, isDown);
                NeedMino(isDown ? p229 < Math.Min(d.Points[0].P, d.Points[1].P) : p229 > Math.Max(d.Points[0].P, d.Points[1].P), d.Tool + ": 229% po właściwej stronie");
            }
            // przeciąganie uchwytu 4 (prawy bok pudełek): rusza tylko czas
            var h = p.HandleScreen(down, 3); var p3 = down.Points[3];
            p.SimDown(h); p.SimMove(new Point(h.X + 1, h.Y)); p.SimMove(new Point(h.X + p.BarWidth * 6, h.Y - 80)); p.SimUp(new Point(h.X + p.BarWidth * 6, h.Y - 80));
            NeedMino(down.Points[3].T > p3.T && down.Points[3].P == p3.P, "Move Down: uchwyt 4 przesuwa tylko czas");
            Pre(shell);
            p.SelectDrawing(0);
            return [up, down];
        }

        FrameworkElement Shot(string name, bool selected)
        {
            var shell = S(name);
            var p = shell.ChartCard.Plot;
            var list = Both(shell);
            if (selected) p.SelectDrawings(list.Select(d => d.Id));
            Pre(shell); Idle();
            return shell;
        }

        Do("01-minotauro-up-down.png", 1600, 900, () => Shot("mino", false));
        Do("02-minotauro-up-down-zaznaczone.png", 1600, 900, () => Shot("mino sel", true));
        Do("03-okienko-minotauro.png", 1600, 900, () =>
        {
            var shell = S("mino settings");
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var d = Both(shell)[0];
            p.SelectDrawing(d.Id); Pre(shell); Idle();
            var card = DrawingViews.Settings(vm, p, d, () => { });
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var canvas = new Canvas { IsHitTestVisible = false };
            Canvas.SetLeft(card, 1600 - card.DesiredSize.Width - 90); Canvas.SetTop(card, 40);
            canvas.Children.Add(card);
            return new Grid { Width = 1600, Height = 900, Children = { shell, canvas } };
        });
    }
}
