using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 5e (narzędzia rysowania, fala 2 część A) — ścieżka myszy jak w e5b: każda grupa narysowana i zaznaczona z uchwytami
/// (Trend: Cross line, Angled line, Price channel, Regression channel / Andrews' pitchfork, Line arrow, Elliott; Geometry: Triangle, Ellipse, Polygon, Arc;
/// Other: Flag, Price marker, Fixed text, Note, Comment / Brush, Marker, Three drives, Triangle pattern), Brush w trakcie, okienka zębatka, rysunki w podoknach.
/// Po drodze: liczba punktów (PPM kończy Polygon / Elliott), magnes, trafienia obrysu i wypełnienia, regresja = regresja zamknięć, Fixed text przyklejony do ekranu,
/// okienko z tekstem na puszczeniu myszy, przeciąganie, zapis i wczytanie, cache rysunku (najechanie i rysowanie pędzlem bez przebudowy). <c>--snapshots &lt;katalog&gt; --set e5e</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need5e(bool ok, string what) { if (!ok) throw new InvalidOperationException("e5e: " + what); }

    private static void E5eSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e5e-" + Guid.NewGuid().ToString("N")[..8]));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);   // 09:52 NY
        void Pre(FrameworkElement e) { var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(e); }
        void Idle() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
        MainShell S(string name, int visible = 150) { var s = OptSession(svc, st, maxDays, t, visible, o => { foreach (var x in o.Separators.Values) x.Enabled = false; foreach (var l in o.Levels.Values) l.Enabled = false; }, name); Pre(s); return s; }
        ChartViewModel Vm(MainShell s) => ((ShellViewModel)s.DataContext).Charts.Active;
        void Click(CandleChart p, Point at) { p.SimDown(at); p.SimUp(at); }
        Point Off(Point p, double dx, double dy) => new(p.X + dx, p.Y + dy);
        Point Mid(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

        /// <summary>Zakres cen widocznych świec (do rozmieszczania obiektów w pionie): cena na ułamku f wysokości (0 = dół, 1 = góra).</summary>
        Func<double, double> Band(ChartViewModel vm, int L)
        {
            var c = vm.Candles;
            double lo = double.MaxValue, hi = double.MinValue;
            for (var i = Math.Max(0, L - 149); i <= L; i++) { lo = Math.Min(lo, c[i].Low); hi = Math.Max(hi, c[i].High); }
            return f => lo + f * (hi - lo);
        }

        DrawingObject Draw(MainShell shell, string tool, params Point[] clicks)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var n = vm.Drawings.Count;
            vm.ArmTool(tool);
            Need5e(p.ActiveDrawTool == tool, tool + ": narzędzie nie dotarło do wykresu");
            for (var i = 0; i < clicks.Length; i++)
            {
                Click(p, clicks[i]);
                if (i + 1 < clicks.Length) p.SimMove(Mid(clicks[i], clicks[i + 1]));
            }
            Need5e(vm.Drawings.Count == n + 1 && vm.Drawings[^1].Tool == tool, $"{tool}: obiekt nie powstał po {clicks.Length} kliknięciach");
            Need5e(vm.DrawTool is null && p.ActiveDrawTool is null, tool + ": po narysowaniu narzędzie wraca do kursora");
            return vm.Drawings[^1];
        }

        // ───────────────────────── Trend ─────────────────────────
        List<DrawingObject> TrendA(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            // Cross line: klik 3 px nad High → magnes na High; trafienie w obie linie
            var cross = Draw(shell, DrawingTools.CrossLine, Off(p.ScreenOf(L - 135, c[L - 135].High), 0, -3));
            Need5e(cross.Points[0].P == c[L - 135].High && cross.Points[0].T == c[L - 135].Time + 150, "Cross line: magnes High, środek świecy");
            Pre(shell);
            var cs = p.ScreenOf(L - 135, c[L - 135].High);
            Need5e(p.DrawingHit(new Point(cs.X + 200, cs.Y + 2)).Obj == cross && p.DrawingHit(new Point(cs.X - 2, 40)).Obj == cross, "Cross line: trafienie w poziomą i pionową");
            // Angled line: przeciągnięcie (wciśnij–przeciągnij–puść)
            vm.ArmTool(DrawingTools.AngledLine);
            var a0 = p.ScreenOf(L - 125, c[L - 125].Low); var a1 = p.ScreenOf(L - 108, c[L - 108].High);
            p.SimDown(a0); p.SimMove(Mid(a0, a1)); p.SimMove(a1); p.SimUp(a1);
            var ang = vm.Drawings[^1];
            Need5e(ang.Tool == DrawingTools.AngledLine && ang.Points.Count == 2, "Angled line przeciągnięciem");
            // Price channel: dwa punkty linii + szerokość
            var ch = Draw(shell, DrawingTools.PriceChannel, p.ScreenOf(L - 100, pr(0.25)), p.ScreenOf(L - 76, pr(0.45)), p.ScreenOf(L - 90, pr(0.62)));
            Pre(shell);
            var chA = p.HandleScreen(ch, 0); var chB = p.HandleScreen(ch, 1); var chC = p.HandleScreen(ch, 2);
            var k = (chB.Y - chA.Y) / (chB.X - chA.X);
            var onPar = new Point(chA.X + 30, chA.Y + k * 30 + (chC.Y - (chA.Y + k * (chC.X - chA.X))));
            Need5e(p.DrawingHit(onPar).Obj == ch, "Price channel: trafienie w linię równoległą");
            Need5e(p.DrawingHit(new Point(chA.X + 30, (chA.Y + k * 30 + onPar.Y) / 2)).Obj == ch, "Price channel: trafienie w wypełnienie");
            // Regression channel: końce kanału = wartości prostej regresji zamknięć (nie kliknięte ceny)
            var rg = Draw(shell, DrawingTools.Regression, p.ScreenOf(L - 70, pr(0.9)), p.ScreenOf(L - 40, pr(0.9)));
            Pre(shell);
            var fit = DrawingGeometry.Regression([.. Enumerable.Range(L - 70, 31).Select(i => c[i].Close)]);
            var r0 = p.HandleScreen(rg, 0); var r1 = p.HandleScreen(rg, 1);
            Need5e(Math.Abs(r0.Y - p.ScreenOf(L - 70, fit.At(0)).Y) < 0.6 && Math.Abs(r1.Y - p.ScreenOf(L - 40, fit.At(30)).Y) < 0.6, $"Regression: końce na prostej regresji zamknięć ({r0.Y:0.0} vs {p.ScreenOf(L - 70, fit.At(0)).Y:0.0})");
            Need5e(p.DrawingHit(Mid(r0, r1)).Obj == rg, "Regression: trafienie w linię środkową");
            // przeciągnięcie końca regresji: tylko czas (cena wynika z danych)
            vm.DrawingPrefs.Magnet = false;
            p.SelectDrawing(rg.Id); Pre(shell);
            var before = rg.Points[1];
            p.SimDown(r1); p.SimMove(Off(r1, 1, 0)); p.SimMove(Off(r1, p.BarWidth * 4, -60)); p.SimUp(Off(r1, p.BarWidth * 4, -60));
            Need5e(rg.Points[1].P == before.P && rg.Points[1].T == before.T + 4 * 300, $"Regression: koniec przesunięty o 4 świece, cena bez zmian ({rg.Points[1]} vs {before})");
            vm.DrawingPrefs.Magnet = true;
            p.SelectDrawing(0);
            return [cross, ang, ch, rg];
        }

        List<DrawingObject> TrendB(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var fork = Draw(shell, DrawingTools.Pitchfork, p.ScreenOf(L - 140, pr(0.3)), p.ScreenOf(L - 122, pr(0.62)), p.ScreenOf(L - 112, pr(0.38)));
            Pre(shell);
            var f0 = p.HandleScreen(fork, 0); var fm = Mid(p.HandleScreen(fork, 1), p.HandleScreen(fork, 2));
            Need5e(p.DrawingHit(Mid(f0, fm)).Obj == fork, "Pitchfork: trafienie w medianę");
            Need5e(p.DrawingHit(new Point(fm.X + 120, fm.Y + (fm.Y - f0.Y) / (fm.X - f0.X) * 120)).Obj == fork, "Pitchfork: mediana przedłużona promieniem w prawo");
            var arrow = Draw(shell, DrawingTools.LineArrow, p.ScreenOf(L - 100, pr(0.85)), p.ScreenOf(L - 84, pr(0.6)));
            // Elliott: 6 klików kończy sam
            var xs = new[] { 75, 68, 61, 55, 49, 44 };
            var ys = new[] { 0.15, 0.55, 0.25, 0.48, 0.32, 0.42 };
            var ell = Draw(shell, DrawingTools.Elliott, [.. xs.Select((x, i) => p.ScreenOf(L - x, pr(ys[i])))]);
            Need5e(ell.Points.Count == 6, "Elliott: 6 punktów");
            // drugi Elliott skończony PPM po 3 punktach
            vm.ArmTool(DrawingTools.Elliott);
            Click(p, p.ScreenOf(L - 35, pr(0.7))); Click(p, p.ScreenOf(L - 28, pr(0.9))); Click(p, p.ScreenOf(L - 21, pr(0.75)));
            p.SimMove(p.ScreenOf(L - 15, pr(0.9)));
            p.SimRightUp();
            var ell2 = vm.Drawings[^1];
            Need5e(ell2 != ell && ell2.Tool == DrawingTools.Elliott && ell2.Points.Count == 3 && vm.DrawTool is null, "Elliott: PPM kończy po 3 punktach");
            ell2.Style.Labels = WaveLabels.Numbers; p.DrawingEdited();
            // PPM przy 1 punkcie: anuluje (minimum 2)
            var n = vm.Drawings.Count;
            vm.ArmTool(DrawingTools.Elliott); Click(p, p.ScreenOf(L - 10, pr(0.5))); p.SimRightUp();
            Need5e(vm.Drawings.Count == n && vm.DrawTool is null, "Elliott: PPM z 1 punktem anuluje");
            return [fork, arrow, ell, ell2];
        }

        // ───────────────────────── Geometry ─────────────────────────
        List<DrawingObject> Geometry(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var tri = Draw(shell, DrawingTools.Triangle, p.ScreenOf(L - 140, pr(0.3)), p.ScreenOf(L - 128, pr(0.75)), p.ScreenOf(L - 116, pr(0.35)));
            Pre(shell);
            var tc = new Point((p.HandleScreen(tri, 0).X + p.HandleScreen(tri, 1).X + p.HandleScreen(tri, 2).X) / 3, (p.HandleScreen(tri, 0).Y + p.HandleScreen(tri, 1).Y + p.HandleScreen(tri, 2).Y) / 3);
            Need5e(p.DrawingHit(tc).Obj == tri, "Triangle: trafienie we wnętrze (wypełnienie)");
            vm.DrawingPrefs.Magnet = false;
            var e0 = p.ScreenOf(L - 108, pr(0.55)); var e1 = p.ScreenOf(L - 80, pr(0.55));
            var ell = Draw(shell, DrawingTools.Ellipse, e0, e1, new Point(Mid(e0, e1).X, Mid(e0, e1).Y - 70));
            Pre(shell);
            var ec = Mid(p.HandleScreen(ell, 0), p.HandleScreen(ell, 1));
            var top = new Point(ec.X, p.HandleScreen(ell, 2).Y);
            Need5e(p.DrawingHit(Off(top, 0, -2)).Obj == ell && p.DrawingHit(ec).Obj == ell, "Ellipse: trafienie w obrys (trzeci punkt leży na elipsie) i wnętrze");
            Need5e(p.DrawingHit(new Point(ec.X, ec.Y - 110)).Obj is null, "Ellipse: poza elipsą pudło");
            // Polygon: 5 klików + PPM
            vm.ArmTool(DrawingTools.Polygon);
            var poly = new[] { p.ScreenOf(L - 72, pr(0.2)), p.ScreenOf(L - 62, pr(0.5)), p.ScreenOf(L - 50, pr(0.42)), p.ScreenOf(L - 46, pr(0.12)), p.ScreenOf(L - 60, pr(0.05)) };
            foreach (var q in poly) { Click(p, q); p.SimMove(Off(q, 20, 10)); }
            Need5e(p.ActiveDrawTool == DrawingTools.Polygon, "Polygon: po 5 klikach rysowanie trwa");
            p.SimRightUp();
            var pg = vm.Drawings[^1];
            Need5e(pg.Tool == DrawingTools.Polygon && pg.Points.Count == 5 && vm.DrawTool is null, "Polygon: PPM kończy z 5 narożnikami");
            // Arc
            var arc = Draw(shell, DrawingTools.Arc, p.ScreenOf(L - 38, pr(0.3)), p.ScreenOf(L - 26, pr(0.72)), p.ScreenOf(L - 12, pr(0.3)));
            Pre(shell);
            var ah = p.HandleScreen(arc, 1);
            Need5e(p.DrawingHit(Off(ah, 6, 1)).Obj == arc, "Arc: trafienie w łuk przy środkowym punkcie");
            vm.DrawingPrefs.Magnet = true;
            return [tri, ell, pg, arc];
        }

        // ───────────────────────── Other ─────────────────────────
        List<DrawingObject> OtherA(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var flag = Draw(shell, DrawingTools.Flag, Off(p.ScreenOf(L - 138, c[L - 138].High), 0, -2));
            Need5e(flag.Points[0].P == c[L - 138].High, "Flag: magnes High");
            var pm = Draw(shell, DrawingTools.PriceMarker, Off(p.ScreenOf(L - 118, c[L - 118].Low), 0, 2));
            Need5e(pm.Points[0].P == c[L - 118].Low, "Price marker: magnes Low");
            Pre(shell);
            Need5e(p.DrawingHit(Off(p.ScreenOf(L - 118, c[L - 118].Low), 30, 0)).Obj == pm, "Price marker: trafienie w etykietę ceny");
            // Note / Comment / Fixed text: okienko z polem tekstu na puszczeniu myszy
            ChartCardView.LastSettingsRequest = 0;
            var note = Draw(shell, DrawingTools.Note, Off(p.ScreenOf(L - 95, c[L - 95].High), 0, -3));
            Need5e(ChartCardView.LastSettingsRequest == note.Id, "Note: okienko ustawień po puszczeniu myszy");
            note.Style.Text = "Absorpcja na high\nczekam na retest"; note.Style.AlwaysShowText = true; p.DrawingEdited();
            ChartCardView.LastSettingsRequest = 0;
            var cm = Draw(shell, DrawingTools.Comment, p.ScreenOf(L - 70, c[L - 70].Low), p.ScreenOf(L - 58, pr(0.12)));
            Need5e(ChartCardView.LastSettingsRequest == cm.Id, "Comment: okienko ustawień po puszczeniu myszy");
            cm.Style.Text = "Low sesji Azji"; p.DrawingEdited();
            // Comment: ramkę przeciąga się za nią samą — strzałka zostaje w punkcie; uchwyt tylko na punkcie strzałki
            p.SelectDrawing(cm.Id); Pre(shell);
            var cAnchor = cm.Points[0]; var cBox = cm.Points[1];
            var boxC = p.HandleScreen(cm, 0);
            var cb0 = p.SelectionBounds()!.Value;
            var grab = new Point(cb0.Right - 12, cb0.Bottom - 8);   // w ramce tekstu (prawy dolny róg obrysu = ramka)
            Need5e(p.DrawingHit(grab) is { Obj: var ho, Handle: -1 } && ho == cm, "Comment: klik w ramkę = ciało, nie uchwyt");
            p.SimDown(grab); p.SimMove(Off(grab, 1, 0)); p.SimMove(Off(grab, 70, -40)); p.SimUp(Off(grab, 70, -40));
            Need5e(cm.Points[0] == cAnchor && cm.Points[1] != cBox && cm.Points[1].P > cBox.P, $"Comment: ramka przesunięta, strzałka w miejscu ({cm.Points[0]} / {cm.Points[1]})");
            Need5e(p.HandleScreen(cm, 0) == boxC, "Comment: uchwyt strzałki bez zmian");
            p.SelectDrawing(0);
            ChartCardView.LastSettingsRequest = 0;
            var ft = Draw(shell, DrawingTools.FixedText, new Point(p.ScreenOf(L - 30, 0).X, 60));
            Need5e(ChartCardView.LastSettingsRequest == ft.Id, "Fixed text: okienko ustawień po puszczeniu myszy");
            ft.Style.Text = "PLAN: tylko long nad VAH"; p.DrawingEdited();
            p.SelectDrawing(ft.Id); Pre(shell);
            var fb0 = p.SelectionBounds()!.Value;
            // Fixed text przyklejony do ekranu: przewinięcie / zmiana skali wykresu nie rusza go
            p.SetView(t - 3600, 90); Pre(shell);
            var fb1 = p.SelectionBounds()!.Value;
            Need5e(Math.Abs(fb0.X - fb1.X) < 0.01 && Math.Abs(fb0.Y - fb1.Y) < 0.01, $"Fixed text: to samo miejsce na ekranie po zmianie widoku ({fb0.TopLeft} vs {fb1.TopLeft})");
            // przeciągnięcie całości: o piksele, nie o świece
            var at = new Point(fb1.Left + fb1.Width / 2, fb1.Top + fb1.Height / 2);
            p.SimDown(at); p.SimMove(Off(at, 1, 0)); p.SimMove(Off(at, -80, 40)); p.SimUp(Off(at, -80, 40));
            Pre(shell);
            var fb2 = p.SelectionBounds()!.Value;
            Need5e(Math.Abs(fb2.X - fb1.X + 80) < 0.6 && Math.Abs(fb2.Y - fb1.Y - 40) < 0.6, $"Fixed text: przeciągnięty o (−80, 40) px: {fb1.TopLeft} → {fb2.TopLeft}");
            p.SetView(t, 150); Pre(shell);
            // Note: tekst stały (AlwaysShowText) trafialny; wyłączony → tylko pinezka
            var nb = p.ScreenOf(L - 95, note.Points[0].P);
            Need5e(p.DrawingHit(Off(nb, 0, -note.Style.Size)).Obj == note, "Note: trafienie w pinezkę");
            p.SelectDrawing(0);
            return [flag, pm, note, cm, ft];
        }

        List<DrawingObject> OtherB(MainShell shell, bool keepBrushPressed = false)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var res = new List<DrawingObject>();
            Point Wave(int i, int n, double x0, double x1, double yMid, double amp) => new(x0 + (x1 - x0) * i / n, yMid - amp * Math.Sin(i / (double)n * Math.PI * 2.2));
            // Brush: rysowanie przy wciśniętym LPM; rysunek wykresu nie przebudowuje się w trakcie (tylko nakładka)
            void Stroke(string tool, double x0, double x1, double yMid, double amp, bool finish)
            {
                var n0 = vm.Drawings.Count;
                vm.ArmTool(tool);
                var a = Wave(0, 60, x0, x1, yMid, amp);
                p.SimDown(a);
                var v0 = p.BaseVersion;
                for (var i = 1; i <= 60; i++) p.SimMove(Wave(i, 60, x0, x1, yMid, amp));
                Need5e(p.BaseVersion == v0 && p.CreatorPressed && vm.Drawings.Count == n0, tool + ": w trakcie tylko nakładka, obiekt jeszcze nie istnieje");
                if (!finish) return;
                var end = Wave(60, 60, x0, x1, yMid, amp);
                p.SimUp(end);
                var d = vm.Drawings[^1];
                Need5e(vm.Drawings.Count == n0 + 1 && d.Tool == tool && d.Points.Count is > 20 and <= DrawingTools.MaxBrush && vm.DrawTool is null, $"{tool}: puszczenie kończy ({d.Points.Count} punktów)");
                res.Add(d);
            }
            var xA = p.ScreenOf(L - 140, 0).X; var xB = p.ScreenOf(L - 105, 0).X;
            Stroke(DrawingTools.Brush, xA, xB, p.ScreenOf(L, pr(0.75)).Y, 45, true);
            var br = res[^1];
            Pre(shell);
            var mid = p.ScreenOf(L - 140, 0); mid = Wave(30, 60, xA, xB, p.ScreenOf(L, pr(0.75)).Y, 45);
            Need5e(p.DrawingHit(Off(mid, 0, 2)).Obj == br, "Brush: trafienie w linię");
            // klik pędzlem bez ruchu: nic nie powstaje, narzędzie zostaje
            var n1 = vm.Drawings.Count;
            vm.ArmTool(DrawingTools.Brush); Click(p, new Point(xA, 300));
            Need5e(vm.Drawings.Count == n1 && p.ActiveDrawTool == DrawingTools.Brush, "Brush: klik bez ruchu nic nie rysuje");
            vm.ArmTool(null);
            // przeciągnięcie całego pędzla o 2 świece
            p.SelectDrawing(br.Id); Pre(shell);
            var b0 = br.Points.ToList();
            p.SimDown(Off(mid, 0, 2)); p.SimMove(Off(mid, 1, 2)); p.SimMove(Off(mid, p.BarWidth * 2, 2)); p.SimUp(Off(mid, p.BarWidth * 2, 2));
            Need5e(br.Points.Zip(b0).All(z => z.First.T == z.Second.T + 600), "Brush: przeciągnięcie całości o 2 świece");
            p.SelectDrawing(0);
            Stroke(DrawingTools.Marker, p.ScreenOf(L - 140, 0).X, p.ScreenOf(L - 108, 0).X, p.ScreenOf(L, pr(0.3)).Y, 20, true);
            var td = Draw(shell, DrawingTools.ThreeDrives, [.. new[] { (98, 0.2), (92, 0.5), (88, 0.38), (80, 0.66), (76, 0.52), (68, 0.85), (62, 0.6) }.Select(x => p.ScreenOf(L - x.Item1, pr(x.Item2)))]);
            var tp = Draw(shell, DrawingTools.TrianglePattern, p.ScreenOf(L - 52, pr(0.85)), p.ScreenOf(L - 42, pr(0.2)), p.ScreenOf(L - 30, pr(0.7)), p.ScreenOf(L - 20, pr(0.35)));
            Pre(shell);
            Need5e(p.DrawingHit(Mid(p.HandleScreen(tp, 1), p.HandleScreen(tp, 2))).Obj == tp, "Triangle pattern: trafienie w zygzak");
            res.Add(td); res.Add(tp);
            if (keepBrushPressed)
            {
                // Brush w trakcie (LPM wciśnięty) do zrzutu
                Stroke(DrawingTools.Brush, p.ScreenOf(L - 15, 0).X, p.ScreenOf(L - 1, 0).X, p.ScreenOf(L, pr(0.5)).Y, 60, false);
            }
            return res;
        }

        FrameworkElement Shot(string name, Func<MainShell, List<DrawingObject>> draw, bool selected)
        {
            var shell = S(name);
            var p = shell.ChartCard.Plot;
            var list = draw(shell);
            if (selected) { p.SelectDrawings(list.Select(d => d.Id)); }
            Pre(shell); Idle();
            // najechanie na obiekt nie przebudowuje rysunku wykresu
            var v0 = p.BaseVersion;
            p.SimMove(new Point(5, 5)); p.SimMove(new Point(400, 300)); p.SimMove(new Point(5, 5));
            Need5e(p.BaseVersion == v0, name + ": najechanie bez InvalidateBase");
            return shell;
        }

        Do("01-trend-cross-angled-channel-regression.png", 1600, 900, () => Shot("trend A", TrendA, false));
        Do("02-trend-cross-angled-channel-regression-zaznaczone.png", 1600, 900, () => Shot("trend A sel", TrendA, true));
        Do("03-trend-pitchfork-arrow-elliott.png", 1600, 900, () => Shot("trend B", TrendB, false));
        Do("04-trend-pitchfork-arrow-elliott-zaznaczone.png", 1600, 900, () => Shot("trend B sel", TrendB, true));
        Do("05-geometry.png", 1600, 900, () => Shot("geometry", Geometry, false));
        Do("06-geometry-zaznaczone.png", 1600, 900, () => Shot("geometry sel", Geometry, true));
        Do("07-other-flag-pricemarker-note-comment-fixedtext.png", 1600, 900, () => Shot("other A", OtherA, false));
        Do("08-other-flag-pricemarker-note-comment-fixedtext-zaznaczone.png", 1600, 900, () => Shot("other A sel", OtherA, true));
        Do("09-other-brush-marker-drives-trianglepattern.png", 1600, 900, () => Shot("other B", s => OtherB(s), false));
        Do("10-other-brush-marker-drives-trianglepattern-zaznaczone.png", 1600, 900, () => Shot("other B sel", s => OtherB(s), true));
        Do("11-brush-w-trakcie.png", 1600, 900, () =>
        {
            var shell = S("brush live");
            OtherB(shell, keepBrushPressed: true);
            return shell;
        });

        // okienka zębatka (te same co z paska obiektu)
        FrameworkElement SettingsOver(string tool, Func<MainShell, List<DrawingObject>> draw, string name)
        {
            var shell = S(name);
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            draw(shell);
            var d = vm.Drawings.First(x => x.Tool == tool);
            p.SelectDrawing(d.Id); Pre(shell); Idle();
            var card = DrawingViews.Settings(vm, p, d, () => { });
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var b = p.SelectionBounds()!.Value;
            var pt = p.TranslatePoint(new Point(b.Right + 20, 40), shell);
            var canvas = new Canvas { IsHitTestVisible = false };
            Canvas.SetLeft(card, Math.Min(pt.X, 1600 - card.DesiredSize.Width - 90)); Canvas.SetTop(card, 40);
            canvas.Children.Add(card);
            return new Grid { Width = 1600, Height = 900, Children = { shell, canvas } };
        }
        Do("12-okienko-regression.png", 1600, 900, () => SettingsOver(DrawingTools.Regression, TrendA, "reg settings"));
        Do("13-okienko-elliott.png", 1600, 900, () => SettingsOver(DrawingTools.Elliott, TrendB, "elliott settings"));
        Do("14-okienko-note.png", 1600, 900, () => SettingsOver(DrawingTools.Note, OtherA, "note settings"));
        Do("15-okienko-price-channel.png", 1600, 900, () => SettingsOver(DrawingTools.PriceChannel, TrendA, "channel settings"));

        // podokna: Elliott na CVD, Marker na Delta, Polygon na Delta; Regression nad podoknem = dymek; zapis i wczytanie z polem okna
        Do("16-podokna-elliott-cvd-marker-delta.png", 1600, 900, () =>
        {
            const string Cvd = IndicatorRegistry.Cvd, Delta = IndicatorRegistry.Delta;
            var spec = ChartSpec.Of("NQ", "5m", "ETH", 0);
            spec.Indicators = new IndicatorSettings { Delta = true, Cvd = true, DeltaHeight = 140, CvdHeight = 190 };
            var svm = FpSession(svc, st, new ChartLayoutState { Layout = "1", Charts = [spec] }, maxDays, t, "e5e panes");
            var o = svm.Charts.Active.Options;
            foreach (var x in o.Separators.Values) x.Enabled = false;
            foreach (var l in o.Levels.Values) l.Enabled = false;
            svm.Charts.Active.ChartOptionsChanged();
            var shell = new MainShell { DataContext = svm, Width = 1600, Height = 900 };
            shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
            foreach (var card in shell.Cards) card.Plot.SetView(t, 90);
            Pre(shell); Idle(); Pre(shell);
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = p.IndexOfTime(t);
            Need5e(p.PaneBandOf(Cvd) is not null && p.PaneBandOf(Delta) is not null, "podokna mają skalę");
            var cb = p.PaneBandOf(Cvd)!.Value; var db = p.PaneBandOf(Delta)!.Value;
            double CvdAt(double f) => cb.Lo + f * (cb.Hi - cb.Lo);
            double DeltaAt(double f) => db.Lo + f * (db.Hi - db.Lo);
            vm.DrawingPrefs.Magnet = false;
            var xs = new[] { 80, 72, 64, 57, 50, 44 }; var ys = new[] { 0.2, 0.75, 0.35, 0.65, 0.45, 0.58 };
            var ell = Draw(shell, DrawingTools.Elliott, [.. xs.Select((x, i) => p.PaneScreenOf(Cvd, L - x, CvdAt(ys[i])))]);
            Need5e(ell.Pane == Cvd && ell.Points.All(q => q.P == Math.Round(q.P)), "Elliott na CVD: okno cvd, całe jednostki");
            // Marker w Delcie
            vm.ArmTool(DrawingTools.Marker);
            var m0 = p.PaneScreenOf(Delta, L - 35, DeltaAt(0.7));
            p.SimDown(m0);
            for (var i = 1; i <= 40; i++) p.SimMove(new Point(m0.X + i * 6, m0.Y + 18 * Math.Sin(i / 6.0)));
            p.SimUp(new Point(m0.X + 240, m0.Y + 18 * Math.Sin(40 / 6.0)));
            var mk = vm.Drawings[^1];
            Need5e(mk.Tool == DrawingTools.Marker && mk.Pane == Delta, "Marker w podoknie Delta");
            Need5e(mk.Points.All(q => q.P >= db.Lo - 1e-6 && q.P <= db.Hi + 1e-6), "Marker: punkty w zakresie Delty");
            var pg = Draw(shell, DrawingTools.Triangle, p.PaneScreenOf(Delta, L - 80, DeltaAt(0.2)), p.PaneScreenOf(Delta, L - 68, DeltaAt(0.85)), p.PaneScreenOf(Delta, L - 56, DeltaAt(0.25)));
            Need5e(pg.Pane == Delta, "Triangle w podoknie Delta");
            vm.DrawingPrefs.Magnet = true;
            // trafienie per okno: Elliott łapany w CVD
            Pre(shell);
            Need5e(p.DrawingHit(Mid(p.HandleScreen(ell, 1), p.HandleScreen(ell, 2))).Obj == ell, "Elliott w CVD trafialny");
            // Regression nad podoknem: dymek, nic nie stawia
            vm.ArmTool(DrawingTools.Regression);
            var at = new Point(p.ScreenOf(L - 20, 0).X, cb.Y0 + cb.H / 2);
            p.SimMove(at);
            Need5e(p.BlockedHint == "Regression channel", "Regression nad podoknem: dymek");
            var n = vm.Drawings.Count;
            Click(p, at); Click(p, Off(at, 60, 0));
            Need5e(vm.Drawings.Count == n, "Regression w podoknie nic nie stawia");
            // zapis i wczytanie
            var json = JsonSerializer.Serialize(vm.Owner!.ToState());
            var back = JsonSerializer.Deserialize<ChartLayoutState>(json)!; back.Normalize();
            var nq = back.Drawings!.For("NQ");
            Need5e(nq.Count == 3 && nq.Any(d => d.Tool == DrawingTools.Elliott && d.Pane == Cvd && d.Points.Count == 6) && nq.Any(d => d.Tool == DrawingTools.Marker && d.Pane == Delta && d.Points.Count == mk.Points.Count), "zapis sesji: Elliott (CVD), Marker (Delta), Triangle");
            vm.ArmTool(null);
            p.SelectDrawings([ell.Id, mk.Id, pg.Id]);
            Pre(shell); Idle();
            return shell;
        });
        E5eWaveB(svc, maxDays, Do, S, Vm, Draw, Band, Pre, Idle);
        ChartCardView.NoPopups = false;
    }

    /// <summary>
    /// Fala 2 część B: Fibonacci (price expansion / extension, fans, phi-channel; arc, ellipse, spiral; time expansion / extension / zone), Gann (line, fan, box; grid),
    /// Patterns (Head&amp;Shoulders, ABC, Gartley) — każda grupa narysowana i zaznaczona, okienka zębatka, rysunki w podoknach. Kontrole: poziomy z Core, trafienia w linie,
    /// łuki, promienie i wypełnienia, uchwyty Gann box, słaby magnes (punkt daleko od świecy zostaje przy kursorze), zapis i wczytanie.
    /// </summary>
    private static void E5eWaveB(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do, Func<string, int, MainShell> S, Func<MainShell, ChartViewModel> Vm,
        Func<MainShell, string, Point[], DrawingObject> Draw, Func<ChartViewModel, int, Func<double, double>> Band, Action<FrameworkElement> Pre, Action Idle)
    {
        var t = UtcSec(2026, 8, 20, 13, 52, 27);
        Point Off(Point p, double dx, double dy) => new(p.X + dx, p.Y + dy);
        Point Mid(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        Point Lerp(Point a, Point b, double k) => new(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k);
        bool Hit(CandleChart p, Point at, DrawingObject d) => p.DrawingHit(at).Obj == d;

        // ───── Fibonacci: poziomy cenowe ─────
        List<DrawingObject> FibA(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var exp = Draw(shell, DrawingTools.FibExpansion, [p.ScreenOf(L - 142, pr(0.2)), p.ScreenOf(L - 128, pr(0.45))]);
            Need5e(exp.Style.Levels!.Count == 11, "Fib expansion: 11 poziomów");
            Pre(shell);
            var e1 = p.HandleScreen(exp, 1);
            var y100 = p.ScreenOf(L - 128, DrawingGeometry.FibExpansionPrice(exp.Points[0].P, exp.Points[1].P, 100, false)).Y;
            Need5e(Hit(p, new Point(e1.X + 15, y100 + 2), exp), "Fib expansion: trafienie w poziom 100% za drugim punktem");
            var ext = Draw(shell, DrawingTools.FibExtension, [p.ScreenOf(L - 118, pr(0.15)), p.ScreenOf(L - 106, pr(0.4)), p.ScreenOf(L - 100, pr(0.28))]);
            Pre(shell);
            var x2 = p.HandleScreen(ext, 2);
            Need5e(Hit(p, new Point(x2.X + 12, p.ScreenOf(L, ext.Points[2].P).Y - 2), ext), "Fib extension: poziom 0% = trzeci punkt");
            var y1618 = p.ScreenOf(L, DrawingGeometry.FibExtensionPrice(ext.Points[0].P, ext.Points[1].P, ext.Points[2].P, 161.8, false)).Y;
            Need5e(Hit(p, new Point(x2.X + 12, y1618 + 1), ext), "Fib extension: poziom 161,8% od trzeciego punktu");
            var fan = Draw(shell, DrawingTools.FibFans, [p.ScreenOf(L - 88, pr(0.15)), p.ScreenOf(L - 74, pr(0.55))]);
            Pre(shell);
            var f0 = p.HandleScreen(fan, 0); var f1 = p.HandleScreen(fan, 1);
            var y50 = f1.Y + (f0.Y - f1.Y) * 0.5;
            Need5e(Hit(p, Lerp(f0, new Point(f1.X, y50), 1.6), fan), "Fib fans: promień 50% przedłużony za pion drugiego punktu");
            var phi = Draw(shell, DrawingTools.FibPhi, [p.ScreenOf(L - 60, pr(0.1)), p.ScreenOf(L - 40, pr(0.2)), p.ScreenOf(L - 50, pr(0.22))]);
            Pre(shell);
            var ph0 = p.HandleScreen(phi, 0); var ph1 = p.HandleScreen(phi, 1); var ph2 = p.HandleScreen(phi, 2);
            var k = (ph1.Y - ph0.Y) / (ph1.X - ph0.X); var off = ph2.Y - (ph0.Y + k * (ph2.X - ph0.X));
            Need5e(Hit(p, new Point(ph0.X + 20, ph0.Y + k * 20 + off * 1.61), phi), "Fib phi-channel: linia 1,61 × szerokość");
            return [exp, ext, fan, phi];
        }

        // ───── Fibonacci: łuki, elipsy, spirala + słaby magnes ─────
        List<DrawingObject> FibB(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var arc = Draw(shell, DrawingTools.FibArc, [p.ScreenOf(L - 130, pr(0.85)), p.ScreenOf(L - 112, pr(0.45))]);
            Pre(shell);
            var a0 = p.HandleScreen(arc, 0); var a1 = p.HandleScreen(arc, 1); var R = (a1 - a0).Length;
            Need5e(Hit(p, new Point(a1.X, a1.Y - R * 0.5 - 1), arc), "Fib arc: trafienie w szczyt łuku 50% (nad środkiem, po stronie pierwszego punktu)");
            Need5e(p.DrawingHit(new Point(a1.X, a1.Y + R * 0.5)).Obj != arc, "Fib arc: po drugiej stronie (półokrąg) pudło");
            var el = Draw(shell, DrawingTools.FibEllipse, [p.ScreenOf(L - 96, pr(0.2)), p.ScreenOf(L - 76, pr(0.5))]);
            Pre(shell);
            var q0 = p.HandleScreen(el, 0); var q1 = p.HandleScreen(el, 1); var ec = Mid(q0, q1);
            Need5e(Hit(p, new Point(ec.X, ec.Y - Math.Abs(q1.Y - q0.Y) / 2), el), "Fib ellipse: elipsa 100% wpisana w prostokąt punktów");
            var spi = Draw(shell, DrawingTools.FibSpiral, [p.ScreenOf(L - 45, pr(0.5)), p.ScreenOf(L - 38, pr(0.62))]);
            Pre(shell);
            var s0 = p.HandleScreen(spi, 0); var s1 = p.HandleScreen(spi, 1);
            var rr = (s1 - s0).Length; var th = Math.Atan2(s1.Y - s0.Y, s1.X - s0.X) + Math.PI / 2;
            Need5e(Hit(p, new Point(s0.X + rr * 1.618 * Math.Cos(th), s0.Y + rr * 1.618 * Math.Sin(th)), spi), "Fib spiral: ćwierć obrotu dalej promień × 1,618");
            // słaby magnes (08.12): punkt 30 px nad świecą zostaje przy kursorze (tick), 4 px nad High — na High
            var k1 = L - 20;
            vm.ArmTool(DrawingTools.Arc);
            var m0 = Off(p.ScreenOf(k1 - 8, c[k1 - 8].Low), 0, 4); var m1 = Off(p.ScreenOf(k1, c[k1].High), 0, -30); var m2 = Off(p.ScreenOf(k1 + 8, c[k1 + 8].Low), 0, 4);
            p.SimDown(m0); p.SimUp(m0); p.SimMove(m1); p.SimDown(m1); p.SimUp(m1); p.SimMove(m2); p.SimDown(m2); p.SimUp(m2);
            var arcA = vm.Drawings[^1];
            Need5e(arcA.Tool == DrawingTools.Arc && arcA.Points[0].P == c[k1 - 8].Low && arcA.Points[2].P == c[k1 + 8].Low, "Arc: końce 4 px od Low przyciągnięte");
            Need5e(arcA.Points[1].P > c[k1].High + 1 && Math.Abs(arcA.Points[1].P / 0.25 - Math.Round(arcA.Points[1].P / 0.25)) < 1e-9, $"Arc: środek łuku 30 px nad High zostaje przy kursorze ({arcA.Points[1].P} vs High {c[k1].High})");
            return [arc, el, spi, arcA];
        }

        // ───── Fibonacci: czas ─────
        List<DrawingObject> FibC(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var te = Draw(shell, DrawingTools.FibTimeExpansion, [p.ScreenOf(L - 140, pr(0.2)), p.ScreenOf(L - 130, pr(0.7))]);
            Pre(shell);
            var x0 = p.HandleScreen(te, 0).X; var x1 = p.HandleScreen(te, 1).X;
            Need5e(Hit(p, new Point(DrawingGeometry.FibTime(x0, x1, x1, 161.8) + 1, 300), te), "Fib time expansion: pion 161,8% za drugim punktem");
            var tx = Draw(shell, DrawingTools.FibTimeExtension, [p.ScreenOf(L - 120, pr(0.85)), p.ScreenOf(L - 114, pr(0.6)), p.ScreenOf(L - 100, pr(0.8))]);
            Pre(shell);
            var tx2 = p.HandleScreen(tx, 2).X;
            Need5e(Hit(p, new Point(tx2 + 6 * p.BarWidth, 200), tx), "Fib time extension: 100% = czas pierwszego ruchu od trzeciego punktu");
            var tz = Draw(shell, DrawingTools.FibTimeZone, [p.ScreenOf(L - 60, pr(0.5))]);
            Pre(shell);
            var z0 = p.HandleScreen(tz, 0).X;
            Need5e(Hit(p, new Point(z0 + 13 * p.BarWidth, 120), tz) && Hit(p, new Point(z0 + 21 * p.BarWidth, 520), tz), "Fib time zone: piony 13 i 21 świec od punktu");
            Need5e(p.DrawingHit(new Point(z0 + 4 * p.BarWidth, 330)).Obj != tz, "Fib time zone: 4 świece = pudło (nie liczba Fibonacciego)");
            return [te, tx, tz];
        }

        // ───── Gann ─────
        List<DrawingObject> GannA(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var gl = Draw(shell, DrawingTools.GannLine, [p.ScreenOf(L - 145, pr(0.1))]);
            Pre(shell);
            var g0 = p.HandleScreen(gl, 0);
            Need5e(Hit(p, Off(g0, 60, -60), gl), "Gann line: 45° w górę na ekranie");
            var fan = Draw(shell, DrawingTools.GannFan, [p.ScreenOf(L - 110, pr(0.15)), p.ScreenOf(L - 95, pr(0.45))]);
            Pre(shell);
            var fa = p.HandleScreen(fan, 0); var fb = p.HandleScreen(fan, 1);
            Need5e(Hit(p, Lerp(fa, fb, 1.5), fan), "Gann fan: 1/1 przez drugi punkt, dalej promieniem");
            Need5e(Hit(p, new Point(fb.X, fa.Y + (fb.Y - fa.Y) * 0.5), fan), "Gann fan: 1/2 przez połowę wysokości na pionie drugiego punktu");
            var box = Draw(shell, DrawingTools.GannBox, [p.ScreenOf(L - 60, pr(0.7)), p.ScreenOf(L - 30, pr(0.25))]);
            Pre(shell);
            var b0 = p.HandleScreen(box, 0); var b1 = p.HandleScreen(box, 1);
            Need5e(Hit(p, new Point(b0.X + (b1.X - b0.X) * 0.3, b0.Y + (b1.Y - b0.Y) * 0.618), box), "Gann box: linia 0,618 wysokości");
            Need5e(Enumerable.Range(0, 8).Select(k => p.HandleScreen(box, k)).Distinct().Count() == 8, "Gann box: 8 uchwytów jak prostokąt");
            return [gl, fan, box];
        }

        List<DrawingObject> GannB(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var gg = Draw(shell, DrawingTools.GannGrid, [p.ScreenOf(L - 120, pr(0.3)), p.ScreenOf(L - 108, pr(0.42))]);
            Pre(shell);
            var a = p.HandleScreen(gg, 0); var b = p.HandleScreen(gg, 1);
            Need5e(Hit(p, Lerp(a, b, 3.5), gg), "Gann grid: linia przez oba punkty, dalej w prawo");
            return [gg];
        }

        // ───── Patterns ─────
        List<DrawingObject> Patterns(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = p.IndexOfTime(t); var pr = Band(vm, L);
            var hsPts = new[] { (146, 0.35), (138, 0.62), (132, 0.45), (124, 0.85), (117, 0.44), (110, 0.6), (102, 0.3) };
            var hs = Draw(shell, DrawingTools.HeadShoulders, [.. hsPts.Select(x => p.ScreenOf(L - x.Item1, pr(x.Item2)))]);
            Pre(shell);
            var h2 = p.HandleScreen(hs, 2); var h3 = p.HandleScreen(hs, 3); var h4 = p.HandleScreen(hs, 4);
            Need5e(Hit(p, new Point((h2.X + h3.X + h4.X) / 3, (h2.Y + h3.Y + h4.Y) / 3), hs), "Head&Shoulders: wypełnienie głowy");
            Need5e(Hit(p, Lerp(h2, h4, 1.3), hs), "Head&Shoulders: linia szyi przedłużona za prawy dołek");
            var abc = Draw(shell, DrawingTools.Abc, [.. new[] { (92, 0.2), (84, 0.6), (78, 0.38), (70, 0.75) }.Select(x => p.ScreenOf(L - x.Item1, pr(x.Item2)))]);
            Pre(shell);
            Need5e(Hit(p, Mid(p.HandleScreen(abc, 0), p.HandleScreen(abc, 2)), abc), "ABC: przerywana 0–B (stosunek AB/0A)");
            var g = Draw(shell, DrawingTools.Gartley, [.. new[] { (60, 0.15), (50, 0.7), (43, 0.36), (36, 0.58), (26, 0.12) }.Select(x => p.ScreenOf(L - x.Item1, pr(x.Item2)))]);
            Pre(shell);
            var gx = p.HandleScreen(g, 0); var ga = p.HandleScreen(g, 1); var gb = p.HandleScreen(g, 2);
            Need5e(Hit(p, new Point((gx.X + ga.X + gb.X) / 3, (gx.Y + ga.Y + gb.Y) / 3), g), "Gartley: wypełnienie XAB");
            Need5e(Hit(p, Mid(gx, p.HandleScreen(g, 4)), g), "Gartley: przerywana XD");
            return [hs, abc, g];
        }

        FrameworkElement Shot(string name, Func<MainShell, List<DrawingObject>> draw, bool selected)
        {
            var shell = S(name, 150);
            var p = shell.ChartCard.Plot;
            var list = draw(shell);
            if (selected) p.SelectDrawings(list.Select(d => d.Id));
            Pre(shell); Idle();
            var v0 = p.BaseVersion;
            p.SimMove(new Point(5, 5)); p.SimMove(new Point(400, 300)); p.SimMove(new Point(5, 5));
            Need5e(p.BaseVersion == v0, name + ": najechanie bez InvalidateBase");
            return shell;
        }

        Do("17-fib-expansion-extension-fans-phi.png", 1600, 900, () => Shot("fib A", FibA, false));
        Do("18-fib-expansion-extension-fans-phi-zaznaczone.png", 1600, 900, () => Shot("fib A sel", FibA, true));
        Do("19-fib-arc-ellipse-spiral-magnes.png", 1600, 900, () => Shot("fib B", FibB, false));
        Do("20-fib-arc-ellipse-spiral-zaznaczone.png", 1600, 900, () => Shot("fib B sel", FibB, true));
        Do("21-fib-time-expansion-extension-zone.png", 1600, 900, () => Shot("fib C", FibC, false));
        Do("22-fib-time-zaznaczone.png", 1600, 900, () => Shot("fib C sel", FibC, true));
        Do("23-gann-line-fan-box.png", 1600, 900, () => Shot("gann A", GannA, false));
        Do("24-gann-line-fan-box-zaznaczone.png", 1600, 900, () => Shot("gann A sel", GannA, true));
        Do("25-gann-grid-zaznaczony.png", 1600, 900, () => Shot("gann B sel", GannB, true));
        Do("26-patterns-hs-abc-gartley.png", 1600, 900, () => Shot("patterns", Patterns, false));
        Do("27-patterns-zaznaczone.png", 1600, 900, () => Shot("patterns sel", Patterns, true));

        FrameworkElement SettingsOver(string tool, Func<MainShell, List<DrawingObject>> draw, string name)
        {
            var shell = S(name, 150);
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            draw(shell);
            var d = vm.Drawings.First(x => x.Tool == tool);
            p.SelectDrawing(d.Id); Pre(shell); Idle();
            var card = DrawingViews.Settings(vm, p, d, () => { });
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var canvas = new Canvas { IsHitTestVisible = false };
            Canvas.SetLeft(card, 1600 - card.DesiredSize.Width - 90); Canvas.SetTop(card, 40);
            canvas.Children.Add(card);
            return new Grid { Width = 1600, Height = 900, Children = { shell, canvas } };
        }
        Do("28-okienko-fib-extension.png", 1600, 900, () => SettingsOver(DrawingTools.FibExtension, FibA, "fib ext settings"));
        Do("29-okienko-gann-fan.png", 1600, 900, () => SettingsOver(DrawingTools.GannFan, GannA, "gann fan settings"));
        Do("30-okienko-gann-box.png", 1600, 900, () => SettingsOver(DrawingTools.GannBox, GannA, "gann box settings"));
        Do("31-okienko-gartley.png", 1600, 900, () => SettingsOver(DrawingTools.Gartley, Patterns, "gartley settings"));

        // podokna: Fib fans na CVD, Gann box na Delta; zapis i wczytanie z polem okna
        Do("32-podokna-fibfans-cvd-gannbox-delta.png", 1600, 900, () =>
        {
            const string Cvd = IndicatorRegistry.Cvd, Delta = IndicatorRegistry.Delta;
            var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e5eb-" + Guid.NewGuid().ToString("N")[..8]));
            var spec = ChartSpec.Of("NQ", "5m", "ETH", 0);
            spec.Indicators = new IndicatorSettings { Delta = true, Cvd = true, DeltaHeight = 140, CvdHeight = 190 };
            var svm = FpSession(svc, st, new ChartLayoutState { Layout = "1", Charts = [spec] }, maxDays, t, "e5eb panes");
            var o = svm.Charts.Active.Options;
            foreach (var x in o.Separators.Values) x.Enabled = false;
            foreach (var l in o.Levels.Values) l.Enabled = false;
            svm.Charts.Active.ChartOptionsChanged();
            var shell = new MainShell { DataContext = svm, Width = 1600, Height = 900 };
            shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
            foreach (var card in shell.Cards) card.Plot.SetView(t, 90);
            Pre(shell); Idle(); Pre(shell);
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = p.IndexOfTime(t);
            var cb = p.PaneBandOf(Cvd)!.Value; var db = p.PaneBandOf(Delta)!.Value;
            double CvdAt(double f) => cb.Lo + f * (cb.Hi - cb.Lo);
            double DeltaAt(double f) => db.Lo + f * (db.Hi - db.Lo);
            var fan = Draw(shell, DrawingTools.FibFans, [p.PaneScreenOf(Cvd, L - 80, CvdAt(0.15)), p.PaneScreenOf(Cvd, L - 60, CvdAt(0.8))]);
            Need5e(fan.Pane == Cvd, "Fib fans w podoknie CVD");
            var box = Draw(shell, DrawingTools.GannBox, [p.PaneScreenOf(Delta, L - 50, DeltaAt(0.85)), p.PaneScreenOf(Delta, L - 20, DeltaAt(0.15))]);
            Need5e(box.Pane == Delta, "Gann box w podoknie Delta");
            Pre(shell);
            Need5e(p.DrawingHit(Mid(p.HandleScreen(fan, 0), p.HandleScreen(fan, 1))).Obj == fan, "Fib fans w CVD trafialne (linia trendu)");
            var json = JsonSerializer.Serialize(vm.Owner!.ToState());
            var back = JsonSerializer.Deserialize<ChartLayoutState>(json)!; back.Normalize();
            var nq = back.Drawings!.For("NQ");
            Need5e(nq.Count == 2 && nq.Any(d => d.Tool == DrawingTools.FibFans && d.Pane == Cvd) && nq.Any(d => d.Tool == DrawingTools.GannBox && d.Pane == Delta && d.Style.Levels2!.Count == 7), "zapis sesji: Fib fans (CVD), Gann box (Delta)");
            p.SelectDrawings([fan.Id, box.Id]);
            Pre(shell); Idle();
            return shell;
        });
    }
}
