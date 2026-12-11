using System.IO;
using System.Windows;
using System.Windows.Controls;
using VdReplay.App.Theme;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;
using VdReplay.Core.Theming;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole e7b (<c>--snapshots &lt;katalog&gt; --set e7b [--theme &lt;nazwa&gt;]</c>): edytor zębatka → Appearance, zmiana jednego koloru
/// z próbnikiem i podglądem na żywo, wyszukiwarka oraz cała apka w motywie, z którym uruchomiono zrzuty (pliki z prefiksem motywu).
/// Motywy zrzutów żyją w katalogu tymczasowym — prawdziwy &lt;data&gt;/themes nie jest dotykany.
/// </summary>
public static partial class Snapshots
{
    private static void Need7b(bool ok, string what) { if (!ok) throw new InvalidOperationException("e7b: " + what); }

    private static void E7bSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var tmp = Path.Combine(Path.GetTempPath(), "vdr-snap-e7b-" + Guid.NewGuid().ToString("N")[..8]);
        var st = new SessionStore(Path.Combine(tmp, "sessions"));
        var cat = new ThemeCatalog(tmp);
        var t = UtcSec(2026, 8, 20, 13, 52, 27);
        var pre = ThemeService.ActiveName.ToLowerInvariant().Replace(' ', '-') + "-";
        try
        {
            // ── edytor: aktywny motyw (wbudowany = tylko do odczytu) ──
            Do(pre + "01-appearance-editor.png", 1080, 900, () =>
            {
                var v = new AppearanceView(cat, ThemeService.ActiveName);
                Need7b(v.Current.BuiltIn && v.Current.Name == ThemeService.ActiveName, "edytor otwiera aktywny motyw");
                return AiSettingsWindow.Frame(v, "Appearance", () => { });
            });

            // ── zmiana jednego koloru: duplikat → Accent na pomarańczowy z siatki → próbnik + podgląd na żywo ──
            Do(pre + "02-zmiana-koloru.png", 1080, 900, () =>
            {
                var v = new AppearanceView(cat, ThemeService.ActiveName);
                v.Duplicate();
                Need7b(!v.Current.BuiltIn && v.Current.Name == ThemeService.ActiveName + " copy", "duplikat: " + v.Current.Name);
                var orange = ThemeCatalog.Defaults["VaPick06"];
                v.SetColor("AccentColor", orange);
                var root = AiSettingsWindow.Frame(v, "Appearance", () => { });
                root.Measure(new Size(1080, 900)); root.Arrange(new Rect(0, 0, 1080, 900)); root.UpdateLayout();
                var pk = v.PickerFor("AccentColor");
                Need7b(pk is not null, "próbnik koloru dla Accent");
                Need7b(File.Exists(cat.PathOf(v.Current)), "edycja zapisana w pliku motywu");
                Need7b(ThemeCatalog.ColorsOf(new ThemeCatalog(tmp).Get(v.Current.Name))["AccentColor"] == orange, "zapisany kolor po ponownym wczytaniu");
                var (card, anchor) = pk!.Value;
                var at = anchor.TranslatePoint(new Point(0, anchor.ActualHeight + 2), root);
                var canvas = new Canvas { IsHitTestVisible = false, Width = 1080, Height = 900 };
                Canvas.SetLeft(card, at.X); Canvas.SetTop(card, at.Y);
                canvas.Children.Add(card);
                return new Grid { Children = { root, canvas } };
            });

            Do(pre + "03-wyszukiwarka.png", 1080, 600, () =>
            {
                var v = new AppearanceView(cat, ThemeService.ActiveName);
                v.Search("stop");
                return AiSettingsWindow.Frame(v, "Appearance", () => { });
            });

            // ── cała apka w tym motywie: wykres + zębatka z wierszem Appearance; trzy wykresy ──
            Do(pre + "04-apka-ustawienia.png", 1600, 900, () =>
            {
                var shell = OptSession(svc, st, maxDays, t, 150, o => { o.Sep(SepKind.Day).Enabled = true; o.Sep(SepKind.Hour).Enabled = true; }, "e7b " + ThemeService.ActiveName);
                var card = new PlatformSettingsView((ShellViewModel)shell.DataContext) { Width = 1060, Height = 720 };   // e7h: okno ustawień, kategoria Appearance
                card.Select("Appearance");
                return WithPopup(shell, card, shell.TopBar.SettingsButton, -1000);
            });
            var three = new ChartLayoutState { Layout = "3", Active = 0, Charts = [ChartSpec.Of("NQ", "1m", "ETH", 0), ChartSpec.Of("NQ", "5m", "ETH", 1), ChartSpec.Of("ES", "5m", "ETH", 2)] };
            var s3 = CrossShell(svc, st, three, maxDays, t, [90, 40, 40], "e7b " + ThemeService.ActiveName);
            s3.Cards.First().Plot.SetFixedCrosshair(0.6, 0.4);
            Do(pre + "05-apka-3-wykresy.png", 1600, 900, () => s3);
            foreach (var c in s3.Cards) CrosshairHub.Unregister(c.Plot);
        }
        catch (Exception ex) { CrashLog.Write("e7b checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
