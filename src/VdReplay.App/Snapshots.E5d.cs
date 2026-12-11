using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole etapu 5d — rysowanie w podoknach Delta i Cumulative delta (ścieżka myszy jak w e5b): Horizontal line i prostokąt na CVD, linia na Delta,
/// zaznaczony obiekt w podoknie z paskiem, to samo po zmianie wysokości podokna, dymek Price targets nad podoknem. Po drodze: okno rysunku z pierwszego punktu,
/// magnes do O/H/L/C świecy wskaźnika, całe jednostki bez magnesu, przycięcie punktu do krawędzi okna, brak łapania obiektu z innego okna (w obie strony),
/// znikanie i powrót z podoknem, zapis z polem okna, cache rysunku przy najechaniu. <c>--snapshots &lt;katalog&gt; --set e5d</c>.
/// </summary>
public static partial class Snapshots
{
    private static void Need5d(bool ok, string what) { if (!ok) throw new InvalidOperationException("e5d: " + what); }

    private static void E5dSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e5d-" + Guid.NewGuid().ToString("N")[..8]));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);   // 09:52 NY
        const string Cvd = IndicatorRegistry.Cvd, Delta = IndicatorRegistry.Delta;
        void Pre(FrameworkElement e) { var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(e); }
        void Idle() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
        ChartViewModel Vm(MainShell s) => ((ShellViewModel)s.DataContext).Charts.Active;
        MainShell S(string name, int visible = 80)
        {
            // podokna od początku sesji (jak u Kacpra: wskaźniki zapisane w układzie), separatory i poziomy wyłączone
            var spec = ChartSpec.Of("NQ", "5m", "ETH", 0);
            spec.Indicators = new IndicatorSettings { Delta = true, Cvd = true, DeltaHeight = 120, CvdHeight = 170 };
            var svm = FpSession(svc, st, new ChartLayoutState { Layout = "1", Charts = [spec] }, maxDays, t, name);
            var o = svm.Charts.Active.Options;
            foreach (var x in o.Separators.Values) x.Enabled = false;
            foreach (var l in o.Levels.Values) l.Enabled = false;
            svm.Charts.Active.ChartOptionsChanged();
            var s = new MainShell { DataContext = svm };
            s.Width = 1600; s.Height = 900;
            s.Measure(new Size(1600, 900)); s.Arrange(new Rect(0, 0, 1600, 900)); s.UpdateLayout();
            foreach (var card in s.Cards) card.Plot.SetView(t, visible);
            Pre(s); Idle(); Pre(s);   // dane podokien (ticki w tle) dochodzą po pierwszej klatce — rysujemy na ostatecznej skali
            return s;
        }
        void Click(CandleChart p, Point at) { p.SimDown(at); p.SimUp(at); }
        void Drag(CandleChart p, Point a, Point b) { p.SimDown(a); p.SimMove(new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2)); p.SimMove(b); p.SimUp(b); }
        Point Off(Point p, double dx, double dy) => new(p.X + dx, p.Y + dy);
        bool Ohlc((double O, double H, double L, double C)? c, double v) => c is { } k && (v == k.O || v == k.H || v == k.L || v == k.C);

        /// <summary>Horizontal line i prostokąt na CVD, linia na Delta, Horizontal line na cenie; kontrole okna, magnesu, przycięcia i trafień.</summary>
        (DrawingObject CvdLine, DrawingObject CvdRect, DrawingObject DeltaLine) DrawPanes(MainShell shell)
        {
            var vm = Vm(shell); var p = shell.ChartCard.Plot; var c = vm.Candles;
            var L = p.IndexOfTime(t);
            Need5d(p.PaneBandOf(Cvd) is not null && p.PaneBandOf(Delta) is not null, "podokna Delta i CVD mają skalę");
            var cb = p.PaneBandOf(Cvd)!.Value; var db = p.PaneBandOf(Delta)!.Value;
            int N() => vm.Drawings.Count;

            // 1. Horizontal line na CVD: klik 4 px nad High świecy CVD → magnes = O/H/L/C tej świecy, okno = cvd
            var k1 = L - 55;
            var c1 = p.PaneCandleAt(Cvd, k1);
            Need5d(c1 is not null, "świeca CVD pod kursorem");
            vm.ArmTool(DrawingTools.HLine);
            Click(p, Off(p.PaneScreenOf(Cvd, k1, c1!.Value.H), 0, -4));
            var hl = vm.Drawings[^1];
            Need5d(N() == 1 && hl.Pane == Cvd && hl.Points[0].P == c1.Value.H, $"Horizontal line na CVD: okno {hl.Pane}, wartość {hl.Points[0].P} vs High CVD {c1.Value.H}");

            // 2. prostokąt na CVD bez magnesu: od świecy CVD przeciągnięty aż na wykres ceny → drugi punkt przycięty do górnej krawędzi CVD, całe jednostki
            vm.DrawingPrefs.Magnet = false;
            var k2 = L - 40; var k3 = L - 22;
            var c2 = p.PaneCandleAt(Cvd, k2)!.Value;
            vm.ArmTool(DrawingTools.Rect);
            var a = p.PaneScreenOf(Cvd, k2, (c2.L + c2.H) / 2);
            var into = new Point(p.PaneScreenOf(Cvd, k3, 0).X, 120);   // 120 px od góry = środek wykresu ceny
            Drag(p, a, into);
            var rc = vm.Drawings[^1];
            Need5d(N() == 2 && rc.Tool == DrawingTools.Rect && rc.Pane == Cvd, "prostokąt należy do okna pierwszego punktu (CVD)");
            Need5d(rc.Points.All(q => q.P == Math.Round(q.P)), "bez magnesu: całe jednostki");
            Need5d(Math.Abs(rc.Points[1].P - Math.Round(cb.Hi)) <= 1, $"punkt spoza okna przycięty do krawędzi CVD: {rc.Points[1].P} vs górna krawędź {cb.Hi:0}");
            vm.DrawingPrefs.Magnet = true;

            // 3. Line na Delta, klik-klik z magnesem: oba końce na wartościach świec delty (0 / max / min / delta)
            var k4 = L - 70; var k5 = L - 30;
            var d4 = p.PaneCandleAt(Delta, k4); var d5 = p.PaneCandleAt(Delta, k5);
            Need5d(d4 is not null && d5 is not null, "świece Delta");
            vm.ArmTool(DrawingTools.Line);
            Click(p, Off(p.PaneScreenOf(Delta, k4, d4!.Value.L), 0, 3)); p.SimMove(p.PaneScreenOf(Delta, (k4 + k5) / 2, 0));
            Click(p, Off(p.PaneScreenOf(Delta, k5, d5!.Value.H), 0, -3));
            var ln = vm.Drawings[^1];
            Need5d(N() == 3 && ln.Pane == Delta && Ohlc(d4, ln.Points[0].P) && Ohlc(d5, ln.Points[1].P), $"Line na Delta z magnesem: {ln.Points[0].P}, {ln.Points[1].P}");

            // 4. Horizontal line na cenie (dla porównania) — okno główne
            var k6 = L - 60;
            vm.ArmTool(DrawingTools.HLine);
            Click(p, p.ScreenOf(k6, c[k6].High));
            Need5d(N() == 4 && vm.Drawings[^1].Pane is null && vm.Drawings[^1].Points[0].P == c[k6].High, "Horizontal line na cenie: okno główne, magnes ceny");
            vm.Drawings[^1].Style.Color = ColorHex("VaPick02Brush"); p.DrawingEdited();
            Pre(shell);

            // 5. trafienia per okno: klik na linii CVD łapie ją; obiekt ceny, którego współrzędne wypadają w pasie Delta, NIE jest łapany z Delty (i odwrotnie)
            Need5d(p.DrawingHit(new Point(p.PaneScreenOf(Cvd, L - 10, hl.Points[0].P).X, p.PaneScreenOf(Cvd, L - 10, hl.Points[0].P).Y + 2)).Obj == hl, "klik w linię CVD");
            double yA = p.ScreenOf(L, c[L].High).Y, yB = p.ScreenOf(L, c[L].Low).Y;
            double PriceAtY(double y) => c[L].High + (y - yA) / (yB - yA) * (c[L].Low - c[L].High);
            var ghostMain = new DrawingObject { Id = 900, Tool = DrawingTools.Rect, Points = [new(c[L - 78].Time, PriceAtY(db.Y0 + 5)), new(c[L - 74].Time, PriceAtY(db.Y0 + db.H - 5))], Style = DrawingTools.FactoryStyle(DrawingTools.Rect) };
            var yy = Math.Abs(p.ScreenOf(k6, c[k6].High).Y - 150) < 15 ? 260 : 150;   // miejsce na wykresie ceny z dala od linii ceny
            var ghostPane = new DrawingObject { Id = 901, Tool = DrawingTools.HLine, Pane = Cvd, Points = [new(c[L].Time, cb.Lo + (cb.Y0 + cb.H - yy) / cb.H * (cb.Hi - cb.Lo))], Style = DrawingTools.FactoryStyle(DrawingTools.HLine) };   // współrzędne linii CVD = y wykresu ceny
            vm.Drawings.Add(ghostMain); vm.Drawings.Add(ghostPane); p.RefreshDrawings(); Pre(shell);
            var inDelta = new Point(p.ScreenOf(L - 76, 0).X, db.Y0 + db.H / 2);
            Need5d(p.DrawingHit(inDelta).Obj is null, "klik w Delta nie łapie prostokąta wykresu ceny, choć jego współrzędne leżą w pasie Delta");
            Need5d(p.DrawingHit(new Point(p.ScreenOf(L - 3, 0).X, yy)).Obj is null, "klik w wykres ceny nie łapie linii CVD, choć jej współrzędne leżą na wykresie ceny");
            vm.Drawings.Remove(ghostMain); vm.Drawings.Remove(ghostPane); p.RefreshDrawings(); Pre(shell);

            // 6. najechanie na obiekt w podoknie nie przebudowuje rysunku wykresu (tylko nakładka)
            var v0 = p.BaseVersion;
            p.SimMove(new Point(p.PaneScreenOf(Cvd, L - 12, hl.Points[0].P).X, p.PaneScreenOf(Cvd, L - 12, hl.Points[0].P).Y + 1));
            Need5d(p.BaseVersion == v0, "najechanie w podoknie bez InvalidateBase");
            p.SimMove(new Point(5, 5));
            return (hl, rc, ln);
        }

        Do("01-cvd-linia-prostokat-delta-linia.png", 1600, 900, () =>
        {
            var shell = S("panes draw");
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var (hl, rc, _) = DrawPanes(shell);
            var L = p.IndexOfTime(t);
            // przeciąganie całego prostokąta w CVD: wartości o całe jednostki, okno bez zmian
            var before = rc.Points.ToList();
            p.SelectDrawing(rc.Id); Pre(shell);
            var cb = p.PaneBandOf(Cvd)!.Value;
            var mid = new Point(p.HandleScreen(rc, 4).X + 12, (p.HandleScreen(rc, 4).Y + p.HandleScreen(rc, 5).Y) / 2);
            Need5d(p.DrawingHit(mid).Obj == rc, "klik we wnętrze prostokąta CVD");
            p.SimDown(mid); p.SimMove(Off(mid, 0, 3)); p.SimMove(Off(mid, -p.BarWidth * 2, 14)); p.SimUp(Off(mid, -p.BarWidth * 2, 14));
            Need5d(rc.Pane == Cvd && rc.Points.Zip(before).All(z => z.First.P == Math.Round(z.First.P) && z.First.P < z.Second.P && z.First.T == z.Second.T - 600), "przeciągnięcie całości w CVD: −2 świece, w dół o całe jednostki");
            // strzałka w górę w trakcie przeciągania = +1 (jednostka podokna, nie tick)
            var hb = hl.Points[0].P;
            p.SelectDrawing(hl.Id); Pre(shell);
            var on = p.HandleScreen(hl, 0);
            p.SimDown(on); p.SimMove(Off(on, 0, 2));
            CandleChart.DragKey(Key.Up);
            var afterKey = hl.Points[0].P;
            p.SimUp(Off(on, 0, 2));
            Need5d(afterKey == Math.Round(afterKey), "strzałka w podoknie: krok 1 (całe jednostki)");
            Need5d(hl.Pane == Cvd, "Horizontal line CVD po przeciągnięciu zostaje w CVD");
            Bench.Add(new { e5d_cvd_hline = new { before = hb, afterKeyUp = afterKey, band = new { lo = cb.Lo, hi = cb.Hi } } });
            p.SelectDrawing(0); Pre(shell);
            return shell;
        });

        Do("02-zaznaczony-w-cvd-pasek.png", 1600, 900, () =>
        {
            var shell = S("panes selected");
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var (_, rc, _) = DrawPanes(shell);
            // zaznaczenie myszą (klik we wnętrze prostokąta w CVD) → pasek obiektu przy nim
            var mid = new Point(p.HandleScreen(rc, 4).X, (p.HandleScreen(rc, 4).Y + p.HandleScreen(rc, 5).Y) / 2);
            Click(p, mid);
            Pre(shell); Idle();
            Need5d(p.PrimaryDrawing == rc && shell.ChartCard.ObjectBarView is { } ob && Equals(ob.Tag, rc.Id), "zaznaczony prostokąt CVD z paskiem obiektu");
            var b = p.SelectionBounds()!.Value; var cb = p.PaneBandOf(Cvd)!.Value;
            Need5d(b.Top >= cb.Y0 - 1 && b.Bottom <= cb.Y0 + cb.H + 1, $"obrys zaznaczenia w pasie CVD: {b} vs {cb.Y0}..{cb.Y0 + cb.H}, punkty {string.Join(";", rc.Points)} zakres {cb.Lo}..{cb.Hi}");
            Bench.Add(new { e5d_selected = new { bounds = new { b.Left, b.Top, b.Width, b.Height }, cvd = new { cb.Y0, cb.H } } });
            return shell;
        });

        Do("03-po-zmianie-wysokosci-cvd.png", 1600, 900, () =>
        {
            var shell = S("panes resized");
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var (hl, rc, ln) = DrawPanes(shell);
            p.SelectDrawing(rc.Id); Pre(shell);
            var before = rc.Points.ToList(); var b0 = p.PaneBandOf(Cvd)!.Value;
            vm.Indicators.CvdHeight = 300; vm.IndicatorsChanged(); Pre(shell); Idle();
            Pre(shell); Idle();
            var b1 = p.PaneBandOf(Cvd)!.Value;
            Need5d(b1.H > b0.H + 60, $"CVD wyższe: {b0.H} → {b1.H}");
            Need5d(rc.Points.SequenceEqual(before) && rc.Pane == Cvd, "zmiana wysokości nie rusza punktów (czas, wartość)");
            var hs = p.HandleScreen(rc, 0);
            Need5d(Math.Abs(hs.Y - (b1.Y0 + b1.H - (before[0].P - b1.Lo) / (b1.Hi - b1.Lo) * b1.H)) < 0.5, "uchwyt w nowej skali CVD");
            Need5d(shell.ChartCard.ObjectBarView is { } ob && Equals(ob.Tag, rc.Id), "pasek obiektu po zmianie wysokości");

            // usunięcie CVD: rysunki CVD znikają razem z podoknem (zaznaczenie też), zostają w zapisie; po ponownym dodaniu wracają
            vm.RemoveIndicator(Cvd); Pre(shell); Idle(); Pre(shell);
            Need5d(p.PaneBandOf(Cvd) is null && p.PrimaryDrawing is null && vm.Drawings.Count(d => d.Pane == Cvd) == 2, "CVD usunięte: rysunki schowane, w zapisie zostają, zaznaczenie zdjęte");
            var json = JsonSerializer.Serialize(vm.Owner!.ToState());
            var back = JsonSerializer.Deserialize<ChartLayoutState>(json)!; back.Normalize();
            var nq = back.Drawings!.For("NQ");
            Need5d(nq.Count(d => d.Pane == Cvd) == 2 && nq.Count(d => d.Pane == Delta) == 1 && nq.Count(d => d.Pane is null) == 1, "zapis sesji z polem okna");
            vm.AddIndicator(Cvd); Pre(shell); Idle(); Pre(shell);
            Need5d(p.PaneBandOf(Cvd) is not null, "CVD wróciło");
            var cb = p.PaneBandOf(Cvd)!.Value;
            var on = p.PaneScreenOf(Cvd, p.IndexOfTime(t) - 8, hl.Points[0].P);
            Need5d(p.DrawingHit(Off(on, 0, 1)).Obj == hl, $"po ponownym dodaniu CVD linia znów trafialna: {on} pas {cb.Y0}..{cb.Y0 + cb.H} trafiony {p.DrawingHit(Off(on, 0, 1)).Obj?.Tool} {p.DrawingHit(Off(on, 0, 1)).Obj?.Pane} ukryte {p.DrawingsHiddenAll}");
            // ukrycie okiem: to samo
            vm.SetIndicatorHidden(Delta, true); Pre(shell); Idle(); Pre(shell);
            Need5d(p.PaneBandOf(Delta) is null, "Delta ukryta okiem: bez skali i rysunków");
            vm.SetIndicatorHidden(Delta, false); Pre(shell); Idle(); Pre(shell);
            Need5d(p.PaneBandOf(Delta) is not null && ln.Pane == Delta, "Delta pokazana: rysunek wrócił");
            p.SelectDrawing(rc.Id); Pre(shell); Idle();
            return shell;
        });

        Do("04-price-targets-dymek-nad-cvd.png", 1600, 900, () =>
        {
            var shell = S("panes blocked");
            var vm = Vm(shell); var p = shell.ChartCard.Plot;
            var L = p.IndexOfTime(t);
            var cb = p.PaneBandOf(Cvd)!.Value;
            var at = new Point(p.ScreenOf(L - 45, 0).X, cb.Y0 + cb.H / 2);
            vm.ArmTool(DrawingTools.PriceTargets);
            p.SimMove(at);
            Need5d(p.BlockedHint == "Price targets", "dymek Price targets nad podoknem");
            Click(p, at); Click(p, Off(at, 40, 20));
            Need5d(vm.Drawings.Count == 0 && p.ActiveDrawTool == DrawingTools.PriceTargets, "Price targets w podoknie nic nie stawia, narzędzie zostaje");
            p.SimMove(p.ScreenOf(L - 45, vm.Candles[L - 45].Close));
            Need5d(p.BlockedHint is null, "nad wykresem ceny dymka nie ma");
            p.SimMove(at);
            Pre(shell);
            return shell;
        });
    }
}
