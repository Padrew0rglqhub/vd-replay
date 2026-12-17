using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.Settings;
using VdReplay.Core.Trading;

namespace VdReplay.App.Views;

/// <summary>Strony okna ustawień: każda kategoria = metoda budująca wiersze (te same metody budują indeks wyszukiwarki) + reset strony.</summary>
internal sealed partial class PlatformSettingsView
{
    private void Build(string category)
    {
        switch (category)
        {
            case "General": General(); break;
            case "Replay": Replay(); break;
            case "Charts": Charts(); break;
            case "Trading (SIM)": Trading(); break;
            case "Prop mode": Prop(); break;
            case "Appearance": Appearance(); break;
            case "Windows & workspaces": Windows(); break;
            case "Data": Data(); break;
            case "AI & MCP": Ai(); break;
            case "Hotkeys": Hotkeys(); break;
            default: About(); break;
        }
    }

    private static bool HasReset(string category) => category is not ("Appearance" or "Data" or "Hotkeys" or "About");

    /// <summary>„Reset this page”: wartości domyślne ustawień tej kategorii (okna osobne — Appearance, AI, Get data — mają własne).</summary>
    private void ResetPage()
    {
        var d = new AppSettings();
        switch (_cat)
        {
            case "General":
                _s.TraderName = null; _s.StartWithLastSession = false; _s.StatsBeThreshold = 0;
                _s.ConfirmClose = d.ConfirmClose; _s.RememberWindow = d.RememberWindow; _s.CheckForUpdates = d.CheckForUpdates;
                if (_s.ChartTimeZone is not null) _vm.Charts.SetTimeZone(null);
                break;
            case "Replay":
                _vm.Replay.RthSkip = d.RthSkip;
                _vm.Replay.BarFloating = false;
                _vm.Replay.SetBarPosition(null);
                break;
            case "Charts":
                var dp = new DrawingPrefs();
                Prefs.Magnet = dp.Magnet; Prefs.MagnetStrength = dp.MagnetStrength; Prefs.StayInDrawingMode = dp.StayInDrawingMode;
                PrefsChanged();
                _s.FootprintDefaults = null;
                break;
            case "Trading (SIM)":
                var ts = new TradeSettings();
                _s.DefaultCommission = 0; _s.DefaultSlippageTicks = 0; _s.ConfirmOrders = false;
                Desk.MaxContracts = ts.MaxContracts; Desk.Tiles = ts.Tiles;
                _vm.Charts.Trading.ShotsOn = true;
                _vm.Charts.Trading.TouchSettings();
                break;
            case "Prop mode":
                Desk.PropFloorLine = false; _vm.Charts.Trading.TouchSettings();
                break;
            case "Windows & workspaces":
                _s.SnapPx = AppSettings.DefaultSnapPx; PanelAreaView.SnapPx = _s.SnapPx;
                _s.SnapLayoutsBar = true; SnapLayouts.BarEnabled = true;
                _vm.Charts.SetCrosshair(d.CrosshairSync);
                break;
            case "AI & MCP":
                AiService.Current.Settings.AssistantOn = true; AiService.Current.Touch();
                break;
        }
        OnChanged();
        Show();
    }

    private DrawingPrefs Prefs => _vm.Charts.DrawingPrefs;
    private void PrefsChanged() => _vm.Charts.Active.DrawingPrefsChanged();
    private TradeSettings Desk => _vm.Charts.Trading.Settings;

    // ───────────────────────── General ─────────────────────────
    private void General()
    {
        _k.Section("Profile");
        Row("Trader name", "Shown on the dashboard", _k.TextField(() => _s.TraderName ?? Environment.UserName, v =>
        {
            var t = v.Trim();
            _s.TraderName = t.Length == 0 || t == Environment.UserName ? null : t;
        }, 200, 40));
        Row("Start screen", "What opens when the app starts", _k.Segment(
            ("Dashboard", () => !_s.StartWithLastSession, () => _s.StartWithLastSession = false),
            ("Last session", () => _s.StartWithLastSession, () => _s.StartWithLastSession = true)));

        _k.Section("Time");
        Row("Chart time zone", "Axis, labels, panels, AI and MCP. Sessions and the trading day stay in New York time.", ZoneButton());

        _k.Section("Statistics");
        Row("Break-even threshold", "A trade with |R| up to this value counts as break-even in the dashboard statistics",
            _k.Dec(() => _s.StatsBeThreshold, v => _s.StatsBeThreshold = Math.Clamp(v, 0, 10), "R", 0, "0.##"));

        _k.Section("Behaviour");
        Row("Confirm before closing the app", "Only when a replay session is open", _k.Switch(() => _s.ConfirmClose, v => _s.ConfirmClose = v));
        Row("Remember window size and position", "Off: the app starts in a default window in the middle of the screen", _k.Switch(() => _s.RememberWindow, v => _s.RememberWindow = v));
        Row("Check for updates on startup", "One background request to GitHub Releases when the app starts; shows a banner if a newer version exists", _k.Switch(() => _s.CheckForUpdates, v => _s.CheckForUpdates = v));
    }

    /// <summary>Strefa czasu: przycisk z bieżącą strefą, klik = to samo menu co dawniej w zębatce (popularne + Other).</summary>
    private Button ZoneButton()
    {
        var text = new TextBlock { Text = _vm.Charts.TimeZoneText, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(text);
        sp.Children.Add(new Theme.Icon { Data = Res<Geometry>("IconChevronDown"), Width = 13, Height = 13, Margin = new Thickness(10, 1, 0, 0), Foreground = Res<Brush>("MutedBrush") });
        var b = new Button { Style = Res<Style>("FieldButton"), Content = sp, Height = 30, MinWidth = 170, Padding = new Thickness(10, 0, 10, 0), HorizontalContentAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) =>
        {
            var menu = TopBarView.BuildTimeZoneMenu(_vm.Charts);
            menu.PlacementTarget = b; menu.Placement = PlacementMode.Bottom;
            menu.Closed += (_, _) => text.Text = _vm.Charts.TimeZoneText;
            menu.IsOpen = true;
        };
        return b;
    }

    // ───────────────────────── Replay ─────────────────────────
    private void Replay()
    {
        _k.Section("Playback");
        Row("Skip outside RTH", "In RTH mode the replay jumps to the next session open by itself", _k.Switch(() => _vm.Replay.RthSkip, v => _vm.Replay.RthSkip = v));
        Row("Replay bar", "Docked under the chart or floating over it (drag by the grip)", _k.Segment(
            ("Docked", () => !_vm.Replay.BarFloating, () => _vm.Replay.BarFloating = false),
            ("Floating", () => _vm.Replay.BarFloating, () => _vm.Replay.BarFloating = true)));
        _k.Note("Speed, step and jump are on the replay bar. Blind mode, start and end time are chosen per session in New session.");
    }

    // ───────────────────────── Charts ─────────────────────────
    private void Charts()
    {
        _k.Section("Drawing tools");
        Row("Magnet", "New points stick to the open, high, low or close of the nearest candle", _k.Switch(() => Prefs.Magnet, v => { Prefs.Magnet = v; PrefsChanged(); }));
        Row("Magnet strength", "How close the cursor must be to a candle price; 0 = round to the tick only",
            _k.Num(() => Prefs.MagnetStrength, v => { Prefs.MagnetStrength = Math.Clamp(v, 0, (int)DrawingGeometry.MagnetMaxPx); PrefsChanged(); }, "px"));
        Row("Stay in drawing mode", "The tool stays active after a drawing (otherwise hold Ctrl when finishing)", _k.Switch(() => Prefs.StayInDrawingMode, v => { Prefs.StayInDrawingMode = v; PrefsChanged(); }));

        _k.Section("New charts");
        var fp = _s.FootprintDefaults is null;
        var reset = Link("Reset to factory", () => { _s.FootprintDefaults = null; OnChanged(); Show(); }, !fp, fp ? "Already the factory settings" : null);
        Row("Default footprint", fp ? "Factory settings. Save your own with Set as default in a chart's footprint settings" : "Your own default (Set as default) is used for new charts", reset);
        _k.Note("Colors, time separators, price levels, indicators and the footprint of one chart: the gear on that chart.");
    }

    // ───────────────────────── Trading (SIM) ─────────────────────────
    private void Trading()
    {
        _k.Section("Orders");
        Row("Default commission", "Per contract and side, for new sessions", _k.Dec(() => _s.DefaultCommission, v => _s.DefaultCommission = Math.Clamp(v, 0, 1000), "USD", 0, "0.##"));
        Row("Slippage on market / stop orders", "Default for new sessions. Limit and take-profit fill without slippage", _k.Num(() => _s.DefaultSlippageTicks, v => _s.DefaultSlippageTicks = Math.Clamp(v, 0, 100), "ticks"));
        Row("Max contracts per order", "Safety limit of the Trade panel", _k.Num(() => Desk.MaxContracts, v => { Desk.MaxContracts = Math.Clamp(v, 1, 999); _vm.Charts.Trading.TouchSettings(); }));
        Row("Confirm orders", "Ask before every order from the DOM, the Trade panel and the chart menu", _k.Switch(() => _s.ConfirmOrders, v => _s.ConfirmOrders = v));

        _k.Section("Screenshots");
        Row("Trade screenshots", "Save a picture of the app windows at every entry and exit", _k.Switch(() => _vm.Charts.Trading.ShotsOn, v => _vm.Charts.Trading.ShotsOn = v));

        _k.Section("Risk");
        var tiles = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < Desk.Tiles.Length; i++)
        {
            var k = i;
            var f = _k.Dec(() => Desk.Tiles[k], v => { if (v > 0) { Desk.Tiles[k] = Math.Round(v, 2); _vm.Charts.Trading.TouchSettings(); } }, "", 66, "0.##");
            f.Margin = new Thickness(6, 0, 0, 0);
            tiles.Children.Add(f);
        }
        Row("Risk presets", "Risk buttons in the Trade panel, in USD", tiles);
    }

    // ───────────────────────── Prop mode ─────────────────────────
    private void Prop()
    {
        var hub = _vm.Charts.Trading;
        _k.Section("Challenge");
        Row("Prop mode window", hub.HasSession ? "Start or stop a challenge on the open session, rules and templates" : "Open a replay session first — prop mode works on the session's simulated account",
            Link("Open…", () => PropModeWindow.Open(OwnerWindow ?? Application.Current?.MainWindow, hub), hub.HasSession));
        Row("Drawdown floor line", "Show the drawdown floor on the chart while a position is open", _k.Switch(() => Desk.PropFloorLine, v => { Desk.PropFloorLine = v; hub.TouchSettings(); }));
        _k.Note("A prop firm session starts in New session (tab Prop firm), where saved rule templates are picked.");
    }

    // ───────────────────────── Appearance ─────────────────────────
    private void Appearance()
    {
        _k.Section("Theme");
        Row("Colors and theme", "Active theme: " + Theme.ThemeService.ActiveName + ". Edit colors, import, export; Apply restarts the app",
            Link("Open…", () => AppearanceWindow.Open(OwnerWindow ?? Application.Current?.MainWindow)));
    }

    // ───────────────────────── Windows & workspaces ─────────────────────────
    private void Windows()
    {
        _k.Section("Panels");
        Row("Edge magnet", "Edges stick to other windows and the area border within this distance; 0 = off",
            _k.Num(() => _s.SnapPx, v => { _s.SnapPx = Math.Clamp(v, 0, AppSettings.MaxSnapPx); PanelAreaView.SnapPx = _s.SnapPx; }, "px"));
        Row("Snap Layouts bar", "Drag a window to the top edge to pick a layout", _k.Switch(() => _s.SnapLayoutsBar, v => { _s.SnapLayoutsBar = v; SnapLayouts.BarEnabled = v; }));
        Row("Sync crosshair", "Show the hovered time on all charts and the price on the same symbol", _k.Segment(
            ("Off", () => CrosshairHub.Mode == CrosshairSync.Off, () => _vm.Charts.SetCrosshair(CrosshairSync.Off)),
            ("Time", () => CrosshairHub.Mode == CrosshairSync.Time, () => _vm.Charts.SetCrosshair(CrosshairSync.Time)),
            ("Time + price", () => CrosshairHub.Mode == CrosshairSync.TimePrice, () => _vm.Charts.SetCrosshair(CrosshairSync.TimePrice))));

        var ws = _vm.Workspaces;
        _k.Section("Workspaces");
        var isDef = string.Equals(ws.ActiveName, WorkspaceList.DefaultName, StringComparison.OrdinalIgnoreCase);
        Row("Default workspace", "Chart + Trade panel. Changes to it are saved as a new workspace",
            Link(isDef ? "Active" : "Open", () => { _ = ws.SwitchAsync(WorkspaceList.DefaultName); Show(); }, ws.Enabled && !isDef));
        var manage = new StackPanel { Orientation = Orientation.Horizontal };
        manage.Children.Add(Link("Save as…", ws.SaveAs, ws.Enabled));
        manage.Children.Add(new Border { Width = 1, Height = 14, Background = Res<Brush>("LineStrongBrush"), Margin = new Thickness(2, 0, 2, 0) });
        manage.Children.Add(Link("Rename…", ws.Rename, ws.Enabled));
        manage.Children.Add(new Border { Width = 1, Height = 14, Background = Res<Brush>("LineStrongBrush"), Margin = new Thickness(2, 0, 2, 0) });
        manage.Children.Add(Link("Delete…", ws.Delete, ws.CanDelete, ws.CanDelete ? null : "The last workspace cannot be deleted"));
        Row("Workspaces", "Current: " + ws.ActiveName + ". Switch on the top bar (Workspace)", manage);
    }

    // ───────────────────────── Data ─────────────────────────
    private void Data()
    {
        _k.Section("Market data");
        Row("Get data", "Free Dukascopy data (downloaded only when you press Download) and import of your own CSV / parquet files",
            Link("Open…", () => GetDataWindow.Open(OwnerWindow ?? Application.Current?.MainWindow, _vm.Charts.Active.Instrument.UiName)));
        _k.Section("Folders");
        var data = DataHub.DataDir;
        Row("Data folder", data.Length == 0 ? "Not set" : data, data.Length == 0 ? null : Link("Show", () => AiSettingsView.OpenFile(data)));
        if (DataHub.ArchiveRoot.Length > 0 && !string.Equals(DataHub.ArchiveRoot, data, StringComparison.OrdinalIgnoreCase))
            Row("Tick archive", DataHub.ArchiveRoot, null);
        Row("Order book (L2) folder", DepthHub.UserRoot is { Length: > 0 } r ? r : "Not set — <data>/depth only. Change it in a chart's heatmap settings", null);
    }

    // ───────────────────────── AI & MCP ─────────────────────────
    private void Ai()
    {
        var ai = AiService.Current;
        _k.Section("Assistant");
        Row("AI assistant", "The AI assistant panel and the AI journal (free assistant or your own AI)", _k.Switch(() => ai.Settings.AssistantOn, v => { ai.Settings.AssistantOn = v; ai.Touch(); }));
        _k.Section("MCP server");
        Row("MCP server status", _vm.Mcp?.StatusText ?? "MCP: off", null);
        Row("AI & MCP settings", "Your own AI (API key or CLI), AI journal, MCP server port and what your AI app may do",
            Link("Open…", () => AiSettingsWindow.Open(OwnerWindow ?? Application.Current?.MainWindow)));
    }

    // ───────────────────────── Hotkeys ─────────────────────────
    internal static readonly (string Keys, string Name, string Desc)[] HotkeyList =
    [
        ("Space", "Play / pause", "Replay, when the focus is not in a text field"),
        ("Right", "Next tick", "Hold to play while the key is down"),
        ("Shift + Right", "Next candle", "Step one candle of the active chart"),
        ("Left", "Step back", "Hold to rewind"),
        ("End", "Move to last candle", "Active chart"),
        ("Z", "Footprint view", "Switch the footprint view (footprint on)"),
        ("Esc", "Cancel", "Cancel the drawing tool or the Bind brush; close settings windows"),
        ("Delete", "Remove selected", "Selected drawing, profile or VWAP"),
        ("Ctrl (hold)", "Draw another", "Hold while finishing a drawing to keep the tool"),
        ("Arrows while dragging", "Nudge a drawing", "Move the dragged point by a candle or a tick"),
        ("Ctrl + wheel", "Vertical zoom", "Price scale around the cursor"),
        ("Double-click price axis", "Autoscale", "Back to the automatic price scale"),
        ("Right-click chart", "Chart menu", "Replay to this date, orders, view, copy price"),
        ("Space (DOM)", "Center the ladder", "In the DOM trader"),
        ("Ctrl + S", "Save code", "Custom indicator editor"),
    ];

    private void Hotkeys()
    {
        _k.Section("Keyboard and mouse");
        foreach (var (keys, name, desc) in HotkeyList) Row(name, desc, KeyChip(keys));
        _k.Note("Shortcuts are fixed for now; editing them is not available yet.");
    }

    private static Border KeyChip(string keys) => new()
    {
        Background = Res<Brush>("ControlBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
        Padding = new Thickness(8, 3, 8, 3), Child = new TextBlock { Text = keys, FontSize = 11.5, Foreground = Res<Brush>("TextSoftBrush") },
    };

    // ───────────────────────── About ─────────────────────────
    private void About()
    {
        var ver = UpdateNotifier.CurrentVersion();
        _k.Section("VD Replay");
        Row("Version", "Manual backtesting in replay · .NET " + Environment.Version, Value(ver));
        var data = DataHub.DataDir;
        Row("Data folder", data.Length == 0 ? "Not set" : data + " (settings.json, sessions, cache)", data.Length == 0 ? null : Link("Show", () => AiSettingsView.OpenFile(data)));
        _k.Section("Licenses");
        Row("Tabler Icons", "Icons of the app — MIT license (Assets/Icons/LICENSE-ICONS.md)", Value("MIT"));
        Row("AvalonEdit", "Code editor of custom indicators", Value("MIT"));
        Row("Roslyn (Microsoft.CodeAnalysis)", "Compiler of custom indicators", Value("MIT"));
        Row("Parquet.Net", "Tick and order book files", Value("MIT"));
        Row(".NET / WPF", "Runtime and user interface", Value("MIT"));
        _k.Note("Market data downloaded from Dukascopy stays on this computer and is subject to Dukascopy's terms of use.");
    }
}
