using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4o: <c>--snapshots &lt;katalog&gt; --set e4o</c>.</summary>
public static partial class Snapshots
{
    private static void E4oSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4o-" + Guid.NewGuid().ToString("N")[..8]));
        MainShell S(Action<IndicatorSettings> cfg, string name)
        {
            var ind = new IndicatorSettings { Volume = true, Cvd = true, Reset = CvdReset.RthOpen, CvdMa = true, CvdHeight = 170 };
            cfg(ind);
            return VaSession(svc, st, maxDays, "NQ", "5m", c => { c.VaToolbar = false; c.Indicators = ind; }, 110, 0, name);
        }
        void Prerender(FrameworkElement e) { var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(e); }
        MainShell Hover(Action<IndicatorSettings> cfg, string? id, int btn, string name)
        {
            var shell = S(cfg, name);
            Prerender(shell);
            // najechanie i zwinięcie legendy nie mogą przebudować rysunku wykresu (cache e4m) — tylko warstwa legendy
            var before = CandleChart.BaseRecorded;
            shell.ChartCard.Plot.SimulateLegendHover(id, btn);
            shell.ChartCard.Plot.RefreshLegend();
            Prerender(shell);
            if (CandleChart.BaseRecorded != before) throw new InvalidOperationException($"hover legendy przebudowal wykres ({CandleChart.BaseRecorded - before}x)");
            return shell;
        }
        MainShell Click(string id1, string a1, string id2, string a2, string name, Func<ChartViewModel, bool> check)
        {
            var shell = S(_ => { }, name);
            Prerender(shell);
            var plot = shell.ChartCard.Plot;
            if (!plot.SimulateLegendClick(id1, a1)) throw new InvalidOperationException("brak wiersza " + id1);
            Prerender(shell);
            if (!plot.SimulateLegendClick(id2, a2)) throw new InvalidOperationException("brak wiersza " + id2);
            Prerender(shell);
            if (!check(((ShellViewModel)shell.DataContext).Charts.Active)) throw new InvalidOperationException("klik w legendzie nie zmienil modelu: " + name);
            return shell;
        }
        void Pair(string file, Func<FrameworkElement> build, Rect zoom)
        {
            Do(file + ".png", 1600, 900, build);
            Do(file + "-zoom.png", (int)(zoom.Width * 2), (int)(zoom.Height * 2), () => Zoom(build(), zoom, 2));
        }

        // 1. okienko dodawania z wyszukiwaniem (pod przyciskiem Indicators); Volume i CVD już dodane
        Do("01-okienko-Indicators.png", 1600, 900, () => PickerOver(S(_ => { }, "picker"), ""));
        Do("02-okienko-Indicators-szukaj-delta.png", 1600, 900, () => PickerOver(S(_ => { }, "picker q"), "delta"));

        // 2. legenda z przyciskami po najechaniu: wiersz Volume na głównym wykresie (najechana zębatka) i wiersz CVD w podoknie (najechane {} = dymek)
        var mainZoom = new Rect(240, 66, 520, 110);
        Pair("03-legenda-Volume-najechana", () => Hover(_ => { }, IndicatorRegistry.Volume, 1, "hover volume"), mainZoom);
        Pair("04-legenda-CVD-najechana-kod", () => Hover(_ => { }, IndicatorRegistry.Cvd, 2, "hover cvd"), new Rect(240, 650, 560, 60));

        // 3. popup zębatka CVD pod wierszem legendy
        Do("05-ustawienia-CVD.png", 1600, 900, () =>
        {
            var shell = S(_ => { }, "cvd settings");
            Prerender(shell);
            var plot = shell.ChartCard.Plot;
            var row = plot.LegendRowOf(IndicatorRegistry.Cvd);
            var card = IndicatorViews.Settings(((ShellViewModel)shell.DataContext).Charts.Active, IndicatorRegistry.Cvd);
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var pt = plot.TranslatePoint(new Point(row.X, row.Bottom + 4), shell);
            var canvas = new Canvas { IsHitTestVisible = false };
            Canvas.SetLeft(card, pt.X); Canvas.SetTop(card, Math.Min(pt.Y, 900 - card.DesiredSize.Height - 8));
            canvas.Children.Add(card);
            return new Grid { Width = 1600, Height = 900, Children = { shell, canvas } };
        });

        // 3b. własne kolory CVD, Delta i Volume (okno ustawień wskaźnika) + zakładka Visibility
        Do("05b-kolory-wskaznikow.png", 1600, 900, () => S(ind =>
        {
            ind.Delta = true; ind.CvdMa = true;
            ind.SetColor("cvd.up", "#2962FF"); ind.SetColor("cvd.down", "#E91E63"); ind.SetColor("cvd.ma", "#FFEB3B");
            ind.SetColor("delta.up", "#00BCD4"); ind.SetColor("delta.down", "#FF9800");
            ind.SetColor("volume.up", "#2962FF"); ind.SetColor("volume.down", "#E91E63");
        }, "kolory"));
        Do("05c-widocznosc-CVD-tylko-1-15m.png", 1600, 900, () => S(ind => { var v = ind.VisibilityOf(IndicatorRegistry.Cvd); v.MinutesTo = 1; v.Hours = false; v.Days = false; }, "visibility"));
        // footprint włączony, komórki niewidoczne: słupki CVD tak szerokie jak świece (wcześniej max 22 % slotu = „zapałki”)
        Do("05e-footprint-CVD-szerokosc.png", 1600, 900, () => VaSession(svc, st, maxDays, "NQ", "1m", c =>
        {
            c.VaToolbar = false; c.Indicators = new IndicatorSettings { Cvd = true, CvdHeight = 260 };
            c.Footprint = new VdReplay.Core.OrderFlow.FootprintSettings { Enabled = true };
        }, 60, 0, "fp cvd"));
        Do("05d-okno-zakladka-visibility.png", 460, 500, () =>
        {
            var shell = S(_ => { }, "vis tab");
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
            var view = new IndicatorSettingsView(vm, IndicatorRegistry.Cvd, null) { Width = 440, Height = 480 };
            view.ShowVisibility();
            return new Border { Background = (Brush)Application.Current.FindResource("PanelBrush"), Child = view };
        });

        // 4. ukryty wskaźnik: CVD i Volume ukryte okiem (podokno puste, nazwa wyszarzona, przekreślone oko zostaje)
        // (klik w oko przez tę samą ścieżkę co mysz: legenda -> karta wykresu -> model)
        Pair("06-ukryte-Volume-i-CVD", () => Click(IndicatorRegistry.Cvd, "eye", IndicatorRegistry.Volume, "eye", "hidden", vm =>
            vm.Indicators.IsHidden(IndicatorRegistry.Cvd) && vm.Indicators.IsHidden(IndicatorRegistry.Volume) && vm.Indicators.Cvd && vm.Indicators.Volume), mainZoom);

        // 5. legenda zwinięta (^ -> v z liczbą wskaźników); wykres bez zmian
        Pair("07-legenda-zwinieta", () =>
        {
            var shell = S(_ => { }, "collapsed");
            Prerender(shell);
            var before = CandleChart.BaseRecorded;
            if (!shell.ChartCard.Plot.SimulateLegendClick("^", "collapse")) throw new InvalidOperationException("brak przycisku ^");
            Prerender(shell);
            if (CandleChart.BaseRecorded != before) throw new InvalidOperationException("zwiniecie legendy przebudowalo wykres");
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
            if (!vm.Indicators.LegendCollapsed || vm.ToSpec().Indicators?.LegendCollapsed != true) throw new InvalidOperationException("zwiniecie nie trafilo do modelu/sesji");
            return shell;
        }, mainZoom);
        Pair("08-legenda-rozwinieta-najechane-zwijanie", () => Hover(_ => { }, "^", 0, "toggle hover"), mainZoom);
    }

    /// <summary>Okienko wyboru wskaźników narysowane pod przyciskiem Indicators.</summary>
    private static FrameworkElement PickerOver(MainShell shell, string query)
    {
        var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
        var surface = shell.ChartCard.BuildIndicatorPicker(vm, query);
        var anchor = shell.ChartCard.IndicatorsAnchor;
        var pt = anchor.TranslatePoint(new Point(0, anchor.ActualHeight), shell);
        var canvas = new Canvas { IsHitTestVisible = false };
        Canvas.SetLeft(surface, pt.X); Canvas.SetTop(surface, pt.Y + 6);
        canvas.Children.Add(surface);
        return new Grid { Width = 1600, Height = 900, Children = { shell, canvas } };
    }

    /// <summary>Powiększony wycinek zrzutu 1600x900.</summary>
    private static FrameworkElement Zoom(FrameworkElement full, Rect r, double scale)
    {
        full.Width = 1600; full.Height = 900;
        full.Measure(new Size(1600, 900)); full.Arrange(new Rect(0, 0, 1600, 900)); full.UpdateLayout();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
        var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(full);
        var crop = new CroppedBitmap(rtb, new Int32Rect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height));
        var img = new Image { Source = crop, Stretch = Stretch.Fill, Width = r.Width * scale, Height = r.Height * scale };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
        return img;
    }
}
