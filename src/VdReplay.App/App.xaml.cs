using System.Windows;
using System.Windows.Threading;
using VdReplay.Core.Settings;

namespace VdReplay.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? dataArg = null, snapDir = null, archiveArg = null, snapSet = null, themeArg = null;
        string[]? autoplay = null, tourShots = null;
        var a = e.Args;
        if (a.Length >= 3 && a[0] == "--mbo2depth") { Shutdown(MboCli.Run(a)); return; }   // konwerter MBO → księga (e7d), bez okna
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] == "--data" && i + 1 < a.Length) dataArg = a[++i];
            else if (a[i] == "--snapshots" && i + 1 < a.Length) snapDir = a[++i];
            else if (a[i] == "--set" && i + 1 < a.Length) snapSet = a[++i];
            else if (a[i] == "--archive" && i + 1 < a.Length) archiveArg = a[++i];
            else if (a[i] == "--theme" && i + 1 < a.Length) themeArg = a[++i];   // motyw tylko na to uruchomienie (zrzuty), bez zapisu
            else if (a[i] == "--tour-shots" && i + 3 < a.Length) { tourShots = [a[i + 1], a[i + 2], a[i + 3]]; i += 3; }   // katalog, szerokość, wysokość
            else if (a[i] == "--autoplay" && i + 3 < a.Length) { autoplay = [a[i + 1], a[i + 2], a[i + 3]]; i += 3; }
        }

        var dataDir = SettingsStore.ResolveDataDir(dataArg);
        CrashLog.Init(dataDir);
        NewsCalendar.DataDir = dataDir;
        TradingHub.DataDir = dataDir;   // szablony propa: <data>/prop-templates
        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => CrashLog.Write("AppDomain", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) => { CrashLog.Write("TaskScheduler", ev.Exception); ev.SetObserved(); };

        // motyw kolorów: nakładany na paletę przed pierwszym widokiem (zębatka → Appearance, settings.json „Theme”)
        Theme.ThemeService.Init(dataDir, themeArg ?? new SettingsStore(dataDir).Load().Theme);

        if (snapDir is not null)
        {
            var code = Snapshots.Run(snapDir, dataDir, archiveArg, snapSet);
            Shutdown(code);
            return;
        }

        var win = new MainWindow(new SettingsStore(dataDir), archiveArg);
        win.Show();
        if (tourShots is not null) win.StartTourShots(tourShots[0], double.Parse(tourShots[1]), double.Parse(tourShots[2]));
        if (autoplay is not null && double.TryParse(autoplay[1], System.Globalization.CultureInfo.InvariantCulture, out var sp)
            && double.TryParse(autoplay[2], System.Globalization.CultureInfo.InvariantCulture, out var secs))
            win.StartAutoplay(autoplay[0], sp, secs);
    }

    private static void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLog.Write("Dispatcher", e.Exception);
        e.Handled = true; // błąd UI nie zabija aplikacji; ślad zostaje w logu
    }
}
