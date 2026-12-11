using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4l (cofanie replaya, History globalne): <c>--snapshots &lt;katalog&gt; --set e4l</c>.</summary>
public static partial class Snapshots
{
    private static void E4lSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        // pasek replaya z przyciskiem „świeca wstecz”; przy okazji sprawdzenie History globalnego na prawdziwym ChartWorkspace (wyjątek = zrzut oznaczony jako błąd)
        Do("01-pasek-replaya-z-cofaniem.png", 560, 64, () =>
        {
            CheckGlobalHistory();
            return new Grid
            {
                Background = (Brush)Application.Current.FindResource("BackBrush"),
                Children = { new FloatingReplayBar { DataContext = new ReplayViewModel(new ChartWorkspace()), Margin = new Thickness(12) } },
            };
        });
    }

    private static void Need(bool ok, string what) { if (!ok) throw new InvalidOperationException("History globalne: " + what); }

    private static void CheckGlobalHistory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-snap-e4l-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            // migracja: brak globalnych → wartości aktywnego wykresu zapisanego układu (raz)
            var settings = new AppSettings();
            var st = ChartLayoutState.Single("NQ", "5m", "ETH");
            st.Charts[0].Va = new VaSettings(); st.Charts[0].Va!.Power[0].History = HistorySpan.Weeks(2); st.Charts[0].Va!.Steps[0].Enabled = true;
            settings.Workspace = st;
            var ws = new ChartWorkspace(null, settings);
            Need(settings.History is not null && settings.History.Power[0].Label == "2 weeks", "migracja z aktywnego wykresu");
            Need(ws.Active.Va.Power[0].History.Label == "2 weeks", "wykres dostał globalne");

            // dwa wykresy: zmiana w jednym = wszędzie, bez względu na to, co było zapisane per wykres
            var second = ws.AddChart() ?? throw new InvalidOperationException("brak drugiego wykresu");
            second.Va.Power[0].History = HistorySpan.Days(40);                      // stara wartość per wykres — ma być przykryta przy podpięciu
            ws.Active.Va.Steps[0].History.Value = 6; ws.Active.Va.Steps[0].History.Unit = HistoryUnit.Hours; ws.Active.VaChanged();
            Need(second.Va.Steps[0].History.Label == "6 hours", "zmiana widoczna w drugim wykresie");
            Need(settings.History!.Step[0].Label == "6 hours", "zmiana w ustawieniach aplikacji");
            ws.Active.SetPaneHistory(HistorySpan.Hours(12));
            Need(second.Indicators.History.Label == "12 hours" && settings.History.Delta.Label == "12 hours", "Delta/CVD z menu wykresu");
            ws.Active.ReplaceFootprint(new FootprintSettings { History = HistorySpan.Unlimited() });   // „Reset” nie rusza globalnych
            Need(ws.Active.Footprint.History.Label == "4 hours" && second.Footprint.History.Label == "4 hours", "Reset footprintu nie zmienia globalnego History");

            // zmiana sesji = zastąpienie wszystkich wykresów układem z innymi (starymi) wartościami
            var other = ChartLayoutState.Single("ES", "1h", "ETH");
            other.Charts[0].Va = new VaSettings(); other.Charts[0].Va!.Steps[0].History = HistorySpan.Days(9); other.Charts[0].Indicators = new IndicatorSettings { History = HistorySpan.Days(9) };
            ws.ApplyState(other);
            Need(ws.Active.Va.Steps[0].History.Label == "6 hours" && ws.Active.Indicators.History.Label == "12 hours", "po zmianie sesji obowiązują globalne");
            Need(ws.ToState().Charts[0].Va is null || ws.ToState().Charts[0].Va!.Steps[0].History.Label == "6 hours", "sesja zapisuje bieżące wartości");

            // restart: plik ustawień → nowy układ ze starą zawartością → globalne z pliku
            var store = new SettingsStore(dir);
            ws.ApplyTo(settings); store.Save(settings);
            var loaded = store.Load();
            loaded.Workspace = other;
            var ws2 = new ChartWorkspace(null, loaded);
            Need(ws2.Active.Va.Steps[0].History.Label == "6 hours" && ws2.Active.Indicators.History.Label == "12 hours", "po restarcie");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
