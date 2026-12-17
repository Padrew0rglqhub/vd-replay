using System.Windows;
using System.Windows.Media;

namespace VdReplay.App.Views;

/// <summary>Kroki przewodnika (po pierwszym uruchomieniu i z Help → Show tour) oraz wyszukiwanie elementów do podświetlenia w drzewie wizualnym.</summary>
internal static class TourSteps
{
    /// <summary>Część 1 — dashboard (kolejność z makiety Kacpra 17.12). Po „Done” apka otwiera wykres demo BTC i rusza <see cref="Chart"/>.</summary>
    /// <param name="openData">otwiera ustawienia platformy na zakładce Data (ostatni krok)</param>
    /// <param name="closeData">zamyka je po wyjściu z kroku</param>
    public static IReadOnlyList<TourStep> Dashboard(Action openData, Action closeData) =>
    [
        new("New session",
            "VD Replay plays the market back tick by tick and lets you trade it like live. A session is one replay: you pick the instrument and the start, "
            + "the chart opens at that moment and the future stays hidden until you play. This button starts a new one.",
            r => Find(r, e => e is System.Windows.Controls.Button b && b.ToolTip as string == "Start a new replay session")),
        new("Platform settings",
            "Everything about the app in one window: General, Replay (clock and the replay bar), Charts (defaults for all charts), Trading (SIM account), "
            + "Prop mode (challenge rules), Appearance (theme and colors), Windows & workspaces, Data, AI & MCP, Hotkeys and About.",
            r => Find(r, e => e is System.Windows.Controls.Button b && b.ToolTip as string == "Settings (same as the gear on the top bar)")),
        new("Your statistics",
            "Trader profile counts your time in the replay, sessions, trades and market days. Performance sums up every closed trade of all sessions: "
            + "net result in R and dollars, win rate, profit factor, expectancy, drawdown, streaks and the equity curve. Activity shows the months. "
            + "Deep analysis goes further: by setup, hour, day and instrument.",
            r => Find(r, e => e.Name == "TourStatsTop"), TargetEnd: r => Find(r, e => e.Name == "TourStatsBottom")),
        new("Your sessions",
            "Every replay session lands here with its own statistics. Click a row to expand it: trades, result and notes; open it to continue where you stopped.",
            r => Find(r, e => e.Name == "TourSessionsTop"), TargetEnd: r => Find(r, e => e.Name == "TourSessionsBottom")),
        new("Add your data",
            "The app comes without market data. Get data (Open…) downloads free Dukascopy history when you press Download, or imports your own tick files: "
            + "CSV or parquet, one file, several or a whole folder. The instrument takes its name from the file or folder. "
            + "Folders named MNQ, NQ, MES, ES, MGC or GC get the CME tick size, point value and session hours by themselves; "
            + "for anything else you type the tick size and point value once. "
            + "Next: the chart. The app opens a short demo session on BTCUSDT so you can see it with real data.",
            _ => PlatformSettingsWindow.Current?.View, Enter: openData, Leave: closeData),
    ];

    /// <summary>Część 2 — wykres (sesja demo BTC otwarta przez apkę).</summary>
    public static IReadOnlyList<TourStep> Chart() =>
    [
        new("Trade panel",
            "Trade the replay on a simulated account. Set the risk in dollars or percent, press LONG or SHORT to put a proposal on the chart, drag the entry, "
            + "stop loss and take profit lines, then TRADE. Position: close 25 / 50 / 75%, stop to break even. Quick: Buy ASK, Sell BID or market at once; "
            + "Flatten, Reverse and Cancel close or clean up everything. Nothing here touches a real broker.",
            r => Find(r, e => e is TradePanelView), "Add the panel from Trading, Trade panel on the top bar."),
        new("Drawing tools",
            "Lines, rectangles, Fibonacci levels, a ruler and more. Pick a tool and click on the chart; click a drawing to move it, right-click for its settings. "
            + "Drawings stay with the session. The last button undocks the bar: it then floats over the charts and you can put it anywhere.",
            r => Find(r, e => e is DrawingToolbar)),
        new("Back to the dashboard",
            "The VD logo switches between the chart and the dashboard. The session stays open: click it again (or Continue on the dashboard) to come back.",
            r => Find(r, e => e.Name == "LogoButton")),
        new("Panels and data",
            "Analytics, Trading and Informational add panels to the workspace: more charts, footprint, DOM, the trade panel, statistics and more. "
            + "Bind glues panels into one window. Get data downloads free market data or imports your own tick file.",
            r => Find(r, e => e.Name == "MenuGroup")),
        new("Chart buttons",
            "Each chart has its own buttons: pop the chart out into a separate window, the volume (value area) toolbar, the chart's own settings "
            + "(colors, candles, scale, time zone, countdown) and maximize. The interval and Indicators are on the left of the same header.",
            r => Find(r, e => e.Name == "HeaderButtons")),
        new("Session, time and workspace",
            "The open session and the replay time (the market time you are at, not your clock). Workspace saves and switches window layouts. "
            + "Next to it: your clock, Help (this tour again) and the gear with all platform settings.",
            r => Find(r, e => e.Name == "SessionGroup"), TargetEnd: r => Find(r, e => e.Name == "SettingsButton")),
        new("Replay bar",
            "Play / pause, step back a candle (Left arrow), one tick forward (Right arrow), one candle forward (Shift + Right). The speed sets how fast the replay runs, "
            + "Jump skips to a time, a session open or your own target; the camera takes a screenshot. The last button undocks the bar so it floats wherever you want.",
            r => Find(r, e => e is FloatingReplayBar { IsVisible: true })),
        new("Trade history",
            "Every trade of the session: entry, exit, result in R and dollars, screenshots and notes. Click to open the list; the dashboard sums all sessions together. "
            + "That is the tour: Help on the top bar runs it again.",
            r => Find(r, e => e is TradeHistoryBar)),
    ];

    /// <summary>Pierwszy widoczny element drzewa wizualnego spełniający warunek (null = brak).</summary>
    internal static FrameworkElement? Find(DependencyObject root, Func<FrameworkElement, bool> pred)
    {
        FrameworkElement? hit = null;
        void Walk(DependencyObject d)
        {
            if (hit is not null) return;
            if (d is FrameworkElement fe && fe is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 } && pred(fe)) { hit = fe; return; }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        return hit;
    }
}
