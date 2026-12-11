using System.IO;
using System.Windows;
using System.Windows.Controls;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole e7h (<c>--snapshots &lt;katalog&gt; --set e7h</c>): okno ustawień (kategorie, wyszukiwanie z wynikami, reset strony),
/// menu PPM wykresu, pływający pasek rysowania. Ustawienia i sesje w katalogach tymczasowych.
/// </summary>
public static partial class Snapshots
{
    private static void Need7h(bool ok, string what) { if (!ok) throw new InvalidOperationException("e7h: " + what); }

    private static void E7hSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vdr-snap-e7h-" + Guid.NewGuid().ToString("N")[..8]);
        try { E7hSettings(tmp, Do); E7hMenu(svc, maxDays, tmp, Do); E7hDrawBar(svc, maxDays, tmp, Do); }
        catch (Exception ex) { CrashLog.Write("e7h checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private static ShellViewModel E7hVm(string dir, AppSettings s)
    {
        Directory.CreateDirectory(dir);
        var ws = new ChartWorkspace(null, s);
        var rv = new ReplayViewModel(ws, null, new SessionStore(dir), s);
        return new ShellViewModel(ws, rv);
    }

    // ───────────────────────── A: okno ustawień ─────────────────────────
    private static void E7hSettings(string tmp, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var s = new AppSettings { TraderName = "Trader", DefaultCommission = 2.04 };
        var vm = E7hVm(Path.Combine(tmp, "a"), s);
        var saves = 0;
        vm.Replay.SettingsDirty += () => saves++;
        PlatformSettingsView V(string cat) { var v = new PlatformSettingsView(vm) { Width = 1060, Height = 720 }; v.Select(cat); return v; }

        Do("A01-settings-general.png", 1060, 720, () => V("General"));
        Do("A02-settings-trading.png", 1060, 720, () => V("Trading (SIM)"));
        Do("A03-settings-windows.png", 1060, 720, () => V("Windows & workspaces"));
        Do("A04-settings-hotkeys.png", 1060, 720, () => V("Hotkeys"));
        Do("A05-settings-about.png", 1060, 720, () => V("About"));
        Do("A06-settings-search.png", 1060, 720, () => { var v = V("General"); v.Search("magnet"); return v; });
        Do("A07-settings-search-reveal.png", 1060, 720, () => { var v = V("General"); v.Search("commission"); v.Reveal("Trading (SIM)", "Default commission"); return v; });
        Do("A08-settings-charts.png", 1060, 720, () => V("Charts"));

        // kontrole: wszystkie kategorie budują się, reset strony, skutki natychmiast
        foreach (var (name, _, _) in PlatformSettingsView.Categories) { var v = V(name); Need7h(v.Category == name, "kategoria " + name); }
        var w = V("Windows & workspaces");
        s.SnapPx = 20; PanelAreaView.SnapPx = 20; s.SnapLayoutsBar = false; SnapLayouts.BarEnabled = false;
        w.ResetForTest();
        Need7h(s.SnapPx == AppSettings.DefaultSnapPx && PanelAreaView.SnapPx == AppSettings.DefaultSnapPx, "reset strony Windows: magnes 8 px");
        Need7h(s.SnapLayoutsBar && SnapLayouts.BarEnabled, "reset strony Windows: pasek Snap Layouts");
        Need7h(saves > 0, "reset zapisuje ustawienia");
        var t = V("Trading (SIM)");
        s.ConfirmOrders = true; vm.Charts.Trading.Settings.MaxContracts = 3;
        t.ResetForTest();
        Need7h(!s.ConfirmOrders && vm.Charts.Trading.Settings.MaxContracts == 10 && s.DefaultCommission == 0, "reset strony Trading");
        Need7h(PlatformSettingsView.HotkeyList.Length >= 10, "lista skrótów");
        Need7h(t.IndexCount > 40, "indeks wyszukiwarki: " + t.IndexCount + " wierszy");
        var mag = t.Matches("magnet").ToList();
        Need7h(mag.Contains("Charts / Magnet") && mag.Contains("Windows & workspaces / Edge magnet"), "szukanie „magnet”: " + string.Join("; ", mag));
        Need7h(t.Matches("commission").Contains("Trading (SIM) / Default commission"), "szukanie „commission”");
        var ctx = vm.Replay.NewSessionContext(_ => []);
        Need7h(ctx.DefaultCommission == s.DefaultCommission && ctx.DefaultSlippageTicks == s.DefaultSlippageTicks, "nowa sesja dostaje domyślną prowizję i poślizg");
    }

    // ───────────────────────── B: menu PPM wykresu ─────────────────────────
    private static string MenuText(object o) => o is MenuItem { Header: StackPanel sp } && sp.Children.Count > 1 && sp.Children[1] is TextBlock tb ? tb.Text : "";

    private static FrameworkElement WithMenu(MainShell shell, CandleChart plot, Point at, List<object> items)
    {
        if (shell.Parent is Panel old) old.Children.Remove(shell);   // ta sama powłoka w kolejnym zrzucie
        var card = TpoChartView.MenuCard(items);
        var p = plot.TranslatePoint(at, shell);
        var canvas = new Canvas { IsHitTestVisible = false, Width = 1600, Height = 900 };
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(card, Math.Min(p.X, 1600 - card.DesiredSize.Width - 8)); Canvas.SetTop(card, Math.Min(p.Y, 900 - card.DesiredSize.Height - 8));
        canvas.Children.Add(card);
        return new Grid { Children = { shell, canvas } };
    }

    private static void E7hMenu(ChartDataService svc, int? maxDays, string tmp, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var st = new SessionStore(Path.Combine(tmp, "b"));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);
        var shell = OptSession(svc, st, maxDays, t, 90, _ => { }, "e7h menu");
        var vm = (ShellViewModel)shell.DataContext;
        var card = shell.ChartCard; var plot = card.Plot;
        var hub = vm.Charts.Trading;
        Need7h(hub.HasSession && hub.Mark("NQ") is not null, "sesja z ceną (zlecenia z menu)");
        var w = plot.ActualWidth - 76;
        ChartMenuHit Hit(double fy) => plot.MenuHitAt(new Point(w * 0.62, (plot.ActualHeight - 24) * fy)) ?? throw new InvalidOperationException("e7h: brak trafienia menu");

        var above = Hit(0.12); var below = Hit(0.78);
        var mark = hub.Mark("NQ")!.Value;
        Need7h(above.Price > mark && below.Price < mark, $"punkty nad ({above.Price}) i pod ({below.Price}) ceną {mark}");
        var ia = card.ChartMenuItems(above); var ib = card.ChartMenuItems(below);
        var ta = ia.Select(MenuText).ToList(); var tb = ib.Select(MenuText).ToList();
        Need7h(ta.Any(x => x.StartsWith("Buy 1 MNQ @", StringComparison.Ordinal) && x.EndsWith("stop", StringComparison.Ordinal)), "nad ceną: Buy stop — " + string.Join(" | ", ta));
        Need7h(ta.Any(x => x.StartsWith("Sell 1 MNQ @", StringComparison.Ordinal) && x.EndsWith("limit", StringComparison.Ordinal)), "nad ceną: Sell limit");
        Need7h(tb.Any(x => x.StartsWith("Buy 1 MNQ @", StringComparison.Ordinal) && x.EndsWith("limit", StringComparison.Ordinal)), "pod ceną: Buy limit");
        Need7h(tb.Any(x => x.StartsWith("Sell 1 MNQ @", StringComparison.Ordinal) && x.EndsWith("stop", StringComparison.Ordinal)), "pod ceną: Sell stop");
        Need7h(ta.Any(x => x.StartsWith("Copy price ", StringComparison.Ordinal)) && ta.Contains("Hide marks on bars") && ta.Contains("Settings…"), "pozycje widoku / ceny / ustawień");
        var replay = (MenuItem)ia[0];
        Need7h(MenuText(replay).StartsWith("Replay to this date · ", StringComparison.Ordinal) && replay.IsEnabled, "Replay to this date z datą, włączone");
        ChartMenuHit? newest = null;
        for (var x = w - 1; x > 0 && newest is null; x -= 2)
            if (plot.MenuHitAt(new Point(x, (plot.ActualHeight - 24) * 0.5)) is { InData: true, Newest: true } nh) newest = nh;
        Need7h(newest is not null && !((MenuItem)card.ChartMenuItems(newest)[0]).IsEnabled, "na najnowszej świecy Replay to this date wyłączone");
        var empty = plot.MenuHitAt(new Point(w - 2, (plot.ActualHeight - 24) * 0.5));
        Need7h(empty is null || empty.InData || !((MenuItem)card.ChartMenuItems(empty)[0]).IsEnabled, "poza danymi Replay to this date wyłączone");
        BlindDates.Set(true);
        Need7h(MenuText(card.ChartMenuItems(above)[0]) == "Replay to this date", "blind: bez daty");
        BlindDates.Set(false);
        Do("B01-menu-above-price.png", 1600, 900, () => WithMenu(shell, plot, above.At, ia));
        Do("B02-menu-below-price.png", 1600, 900, () => WithMenu(shell, plot, below.At, ib));

        // podokno wskaźnika: bez zleceń i ceny
        var shell2 = OptSession(svc, st, maxDays, t, 90, _ => { }, "e7h menu pane");
        var vm2 = (ShellViewModel)shell2.DataContext;
        vm2.Charts.Active.AddIndicator(IndicatorRegistry.Delta);
        shell2.Measure(new Size(1600, 900)); shell2.Arrange(new Rect(0, 0, 1600, 900)); shell2.UpdateLayout();
        var plot2 = shell2.ChartCard.Plot;
        ChartMenuHit? ph = null;
        for (var y = plot2.ActualHeight - 30; y > 0 && ph is null; y -= 4)
            if (plot2.MenuHitAt(new Point((plot2.ActualWidth - 76) * 0.5, y)) is { Pane: not null } h) ph = h;
        Need7h(ph is not null, "trafienie w podokno Delta");
        var ip = shell2.ChartCard.ChartMenuItems(ph!);
        var tp = ip.Select(MenuText).ToList();
        Need7h(!tp.Any(x => x.StartsWith("Buy", StringComparison.Ordinal) || x.StartsWith("Copy", StringComparison.Ordinal)) && tp.Contains("Remove Delta"), "podokno: " + string.Join(" | ", tp));
        Do("B03-menu-pane.png", 1600, 900, () => WithMenu(shell2, plot2, ph!.At, ip));
        ChartCardView.NoPopups = false;
    }

    // ───────────────────────── C: pływający pasek rysowania ─────────────────────────
    private static MainShell E7hFloatShell(ChartDataService svc, int? maxDays, SessionStore st, long t, string name, bool horizontal, (double, double) pos)
    {
        var shell = OptSession(svc, st, maxDays, t, 90, _ => { }, name);
        var vm = (ShellViewModel)shell.DataContext;
        var docked = shell.Area.ActualWidth;
        vm.DrawBarFloating = true; vm.DrawBarHorizontal = horizontal; vm.DrawBarPosition = pos;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        shell.DrawBar!.SetPosition(pos); shell.UpdateLayout();
        Need7h(shell.Area.ActualWidth > docked + 20, $"po odpięciu wykresy zajmują miejsce paska: {docked} -> {shell.Area.ActualWidth}");
        return shell;
    }

    private static void E7hDrawBar(ChartDataService svc, int? maxDays, string tmp, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(tmp, "c"));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);

        // przypięty pasek: przycisk „odepnij” na dole
        var pinned = OptSession(svc, st, maxDays, t, 90, _ => { }, "e7h pasek");
        var pbar = pinned.DrawBar!;
        Need7h(pbar.Buttons.Any(b => Equals(b.Tag, "unpin")) && !pbar.Floating, "przypięty pasek z przyciskiem Undock");

        var h = E7hFloatShell(svc, maxDays, st, t, "e7h pasek poziomo", true, (0.35, 0.04));
        var hb = h.DrawBar!;
        Need7h(hb.Floating && hb.Horizontal && hb.ActualWidth > hb.ActualHeight * 4, $"pasek poziomy {hb.ActualWidth}x{hb.ActualHeight}");
        Need7h(new[] { "cursor", "menu", "magnet", "stay", "hide", "removeall", "orientation", "pin" }.All(tag => hb.Buttons.Any(b => Equals(b.Tag, tag))), "wszystkie funkcje na pasku poziomym");
        var hostH = (FrameworkElement)hb.Parent;
        var r = hb.TransformToAncestor(hostH).TransformBounds(new Rect(0, 0, hb.ActualWidth, hb.ActualHeight));
        Need7h(r.Left >= -0.5 && r.Top >= -0.5 && r.Right <= hostH.ActualWidth + 0.5 && r.Bottom <= hostH.ActualHeight + 0.5, "pasek w granicach obszaru");
        hb.SetPosition((5, 5));   // poza zakresem: przycięcie do obszaru
        h.UpdateLayout();
        r = hb.TransformToAncestor(hostH).TransformBounds(new Rect(0, 0, hb.ActualWidth, hb.ActualHeight));
        Need7h(r.Right <= hostH.ActualWidth + 0.5 && r.Bottom <= hostH.ActualHeight + 0.5, "pozycja poza obszarem przycięta");
        hb.SetPosition((0.35, 0.04)); h.UpdateLayout();
        Do("C01-drawbar-horizontal.png", 1600, 900, () => h);
        Do("C02-drawbar-horizontal-menu.png", 1600, 900, () =>
        {
            if (h.Parent is Panel old) old.Children.Remove(h);
            var vm = ((ShellViewModel)h.DataContext).Charts.Active;
            var card = DrawingViews.Menu(vm, () => { }, 600);
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var anchor = hb.Buttons.First(b => Equals(b.Tag, "menu"));
            var pt = anchor.TranslatePoint(new Point(0, anchor.ActualHeight + 6), h);   // pasek poziomy: menu w dół
            var canvas = new Canvas { IsHitTestVisible = false };
            Canvas.SetLeft(card, Math.Min(pt.X, 1600 - card.DesiredSize.Width - 8)); Canvas.SetTop(card, pt.Y);
            canvas.Children.Add(card);
            return new Grid { Width = 1600, Height = 900, Children = { h, canvas } };
        });

        var v = E7hFloatShell(svc, maxDays, st, t, "e7h pasek pionowo", false, (0.55, 0.1));
        var vb = v.DrawBar!;
        Need7h(vb.Floating && !vb.Horizontal && vb.ActualHeight > vb.ActualWidth * 4, $"pasek pionowy {vb.ActualWidth}x{vb.ActualHeight}");
        Do("C03-drawbar-vertical.png", 1600, 900, () => v);

        // przypięcie z powrotem: lewa kolumna
        var vvm = (ShellViewModel)v.DataContext;
        vvm.DrawBarFloating = false; v.UpdateLayout();
        Need7h(!vb.Floating && vb.Parent is not Grid { Name: "DrawFloatHost" } && vb.Buttons.Any(b => Equals(b.Tag, "unpin")), "Pin: pasek wraca na lewo");
        Need7h(vvm.Replay.Settings is { DrawBarFloating: false, DrawBarHorizontal: false, DrawBarX: not null }, "stan paska w ustawieniach");
    }
}
