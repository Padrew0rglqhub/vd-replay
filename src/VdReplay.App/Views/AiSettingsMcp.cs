using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.Core.Mcp;

namespace VdReplay.App.Views;

/// <summary>
/// zębatka AI — sekcja MCP server (e6g): włącznik (domyślnie wył.), port, adres z tokenem i „New token”, status, przełączniki zapisu i sterowania,
/// „Copy” gotowej konfiguracji dla klientów AI. Apka niczego nie dopisuje do konfiguracji AI na komputerze — tylko schowek.
/// </summary>
internal sealed partial class AiSettingsView
{
    /// <summary>Kopiowanie do schowka (podmieniane w zrzutach).</summary>
    internal static Action<string> Clipboard { get; set; } = t => { try { System.Windows.Clipboard.SetText(t); } catch (System.Runtime.InteropServices.ExternalException) { } };

    private McpSettings M => S.Mcp;

    partial void BuildMcpPart()
    {
        _k.Section("MCP server");
        _k.Add(Text("Lets the AI app you already use (Claude Code, Codex, Gemini CLI, Qwen Code, Cursor…) read this replay through MCP: sessions, trades, screenshots, notes, " +
            "and market data, indicators and news cut to the replay time — it never sees the future. Only this computer can connect (127.0.0.1), with a secret token.",
            "MutedBrush", 11.5, new Thickness(0, 0, 0, 6)));
        _k.SwitchRow("MCP server", () => M.On, v => { M.On = v; if (v) M.EnsureToken(); });

        var status = Text("", "TextSoftBrush", 12, new Thickness(0, 0, 0, 4));
        void Status()
        {
            var svc = McpService.Current;
            status.Text = svc?.StatusText ?? (M.On ? "MCP: on (starts with the main window)" : "MCP: off");
            status.Foreground = Res<Brush>(svc?.StatusIsError == true ? "DangerBrush" : M.On ? "AccentBrush" : "MutedBrush");
        }
        _k.OnRefresh(Status);
        if (McpService.Current is { } cur) { cur.StatusChanged += Status; Unloaded += (_, _) => cur.StatusChanged -= Status; }
        _k.Add(status);

        var on = Sub(() => M.On, () =>
        {
            _k.Row("Port", _k.Num(() => M.SafePort, v => M.Port = v is >= 1024 and <= 65535 ? v : McpSettings.DefaultPort, "", 76));
            var url = new TextBox { IsReadOnly = true, Width = 420, FontSize = 11.5, MinHeight = 26, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 2, 6, 2) };
            _k.OnRefresh(() => url.Text = M.On ? McpServer.Url(M.SafePort, M.EnsureToken()) : "");
            _k.Row("Address", url);
            var tokenRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
            tokenRow.Children.Add(_k.ActionButton("New token", () => { M.Token = McpSettings.NewToken(); _k.Changed(); }));
            tokenRow.Children.Add(Text("The token is part of the address. A new token disconnects every AI app until you copy the configuration again.", "MutedBrush", 11, new Thickness(0, 0, 0, 0)));
            ((TextBlock)tokenRow.Children[1]).MaxWidth = 460; ((TextBlock)tokenRow.Children[1]).VerticalAlignment = VerticalAlignment.Center;
            _k.Add(tokenRow);

            _k.SwitchRow("Allow AI to write notes, drawings and data", () => M.AllowWrite, v => M.AllowWrite = v);
            _k.SwitchRow("Allow AI to control the replay", () => M.AllowControl, v => M.AllowControl = v);
            _k.SwitchRow("Allow AI to create indicators", () => M.AllowIndicators, v => M.AllowIndicators = v);
            _k.Add(Text("Notes: the AI adds below your text (it replaces only when you ask). Drawings are marked “AI” and can be removed in one go. " +
                "Indicators: the AI writes C# code that runs in VD Replay (same safety check as an imported file — not a sandbox); they are marked “AI” in the legend. " +
                "No tool can place, change or close orders in the simulator.", "TextSoftBrush", 11.5, new Thickness(0, 2, 0, 8)));

            _k.Add(Text("Copy configuration — paste it into your AI app (VD Replay does not change any AI settings on this computer):", "TextSoftBrush", 12, new Thickness(0, 4, 0, 6)));
            foreach (var c in McpConfigs.All("{url}")) _k.Add(ConfigRow(c.Id));
        });
        _ = on;
    }

    private Border ConfigRow(string id)
    {
        var name = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(name);
        var badge = new ContentControl();
        head.Children.Add(badge);
        var where = Text("", "MutedBrush", 11, new Thickness(0, 2, 0, 0));
        var note = Text("", "TextSoftBrush", 11, new Thickness(0, 1, 0, 0));
        var copied = Text("", "AccentBrush", 11.5);
        copied.VerticalAlignment = VerticalAlignment.Center;
        var copy = _k.ActionButton("Copy", () => { });
        copy.Margin = new Thickness(0);
        copy.Click += (_, _) =>
        {
            var c = McpConfigs.All(McpServer.Url(M.SafePort, M.EnsureToken())).First(x => x.Id == id);
            Clipboard(c.Snippet);
            copied.Text = "Copied";
        };
        void Sync()
        {
            var c = McpConfigs.All("").First(x => x.Id == id);
            name.Text = c.Name;
            badge.Content = Badge(c.Verified ? "checked in docs" : "unverified", c.Verified ? "AccentBrush" : "PocBrush");
            where.Text = c.Where;
            note.Text = c.Note;
        }
        _k.OnRefresh(Sync);
        var left = new StackPanel();
        left.Children.Add(head); left.Children.Add(where); left.Children.Add(note);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(left);
        Grid.SetColumn(copied, 1); copied.Margin = new Thickness(8, 0, 8, 0); g.Children.Add(copied);
        Grid.SetColumn(copy, 2); copy.VerticalAlignment = VerticalAlignment.Center; g.Children.Add(copy);
        return new Border
        {
            Child = g, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 4), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("LineBrush"), Background = Res<Brush>("PanelBrush"),
        };
    }
}
