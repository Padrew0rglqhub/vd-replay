using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Ai;

namespace VdReplay.App.Views;

/// <summary>Wspólne klocki czatu (asystent i AI journal): dymki, pole pytania z Enter = wyślij, Shift+Enter = nowa linia.</summary>
internal static class ChatKit
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    public static Border Bubble(AiRole role, string text, bool error, double maxWidth = 520)
    {
        var user = role == AiRole.User;
        var tb = new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
            Foreground = Res<Brush>(error ? "DangerBrush" : "TextBrush"), FontSize = 12.5, CaretBrush = Brushes.Transparent, Cursor = Cursors.IBeam,
        };
        return new Border
        {
            Child = tb, MaxWidth = maxWidth, Padding = new Thickness(10, 6, 10, 7), Margin = new Thickness(user ? 40 : 0, 0, user ? 0 : 40, 8), CornerRadius = new CornerRadius(8),
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = Res<Brush>(user ? "InsetBrush" : "PanelBrush"), BorderBrush = Res<Brush>(user ? "LineStrongBrush" : "LineBrush"), BorderThickness = new Thickness(1),
        };
    }

    public static TextBox Input(string hint, Action send, out Grid host)
    {
        var tb = new TextBox
        {
            AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MinHeight = 32, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Center, FontSize = 12.5, Padding = new Thickness(4, 2, 4, 2),
        };
        var ph = new TextBlock { Text = hint, Foreground = Res<Brush>("MutedBrush"), FontSize = 12.5, IsHitTestVisible = false, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        tb.TextChanged += (_, _) => ph.Visibility = tb.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        tb.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) { var i = tb.CaretIndex; tb.Text = tb.Text.Insert(i, "\n"); tb.CaretIndex = i + 1; }
            else send();
            e.Handled = true;
        };
        host = new Grid();
        host.Children.Add(tb); host.Children.Add(ph);
        return tb;
    }

    public static Button Small(string text, string tip, Action click, bool primary = false)
    {
        var b = new Button { Content = text, MinHeight = 26, Padding = new Thickness(10, 2, 10, 2), FontSize = 12, ToolTip = tip, Margin = new Thickness(6, 0, 0, 0) };
        if (primary) b.Style = Res<Style>("PrimaryButton");
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>Widok panelu AI assistant: pasek (dostawca, Clear, zębatka AI), rozmowa, pole pytania. Wyłączony asystent = krótka informacja i przycisk do ustawień.</summary>
internal sealed class AiAssistantView : Grid
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);
    private readonly AiAssistantViewModel _vm;
    private readonly TextBlock _provider = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _lines = new() { Margin = new Thickness(10, 10, 10, 4) };
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input;
    private readonly Button _send;
    private readonly FrameworkElement _chat, _off;

    public AiAssistantView(AiAssistantViewModel vm)
    {
        _vm = vm;
        _provider.Foreground = Res<Brush>("MutedBrush");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var bar = new DockPanel { Margin = new Thickness(10, 6, 8, 0), LastChildFill = true };
        var gear = new Button { Style = Res<Style>("GhostButton"), Width = 26, Height = 24, ToolTip = "AI settings", Content = new Theme.Icon { Data = Res<Geometry>("IconGear"), Width = 15, Height = 15 } };
        gear.Click += (_, _) => AiSettingsWindow.Open(Window.GetWindow(this));
        var clear = new Button { Style = Res<Style>("GhostButton"), Width = double.NaN, Height = 24, Padding = new Thickness(8, 0, 8, 0), Content = "Clear", FontSize = 12, ToolTip = "Start a new conversation" };
        clear.Click += (_, _) => _vm.Clear();
        DockPanel.SetDock(gear, Dock.Right); DockPanel.SetDock(clear, Dock.Right);
        bar.Children.Add(gear); bar.Children.Add(clear); bar.Children.Add(_provider);
        Children.Add(bar);

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _lines };
        _input = ChatKit.Input("Ask about the chart… (Enter = send)", Send, out var inputHost);
        _send = ChatKit.Small("Send", "Send (Enter)", () => { if (_vm.Busy) _vm.Stop(); else Send(); }, primary: true);
        var input = new DockPanel { Margin = new Thickness(10, 4, 10, 10) };
        DockPanel.SetDock(_send, Dock.Right);
        input.Children.Add(_send); input.Children.Add(inputHost);
        var chat = new Grid();
        chat.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        chat.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chat.Children.Add(_scroll);
        Grid.SetRow(input, 1); chat.Children.Add(input);
        Grid.SetRow(chat, 1); Grid.SetRowSpan(chat, 2); Children.Add(_chat = chat);

        var off = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 300 };
        off.Children.Add(new TextBlock { Text = "The AI assistant is switched off.", FontSize = 12.5, Foreground = Res<Brush>("TextSoftBrush"), HorizontalAlignment = HorizontalAlignment.Center });
        var open = ChatKit.Small("AI settings…", "Switch the assistant on", () => AiSettingsWindow.Open(Window.GetWindow(this)));
        open.HorizontalAlignment = HorizontalAlignment.Center; open.Margin = new Thickness(0, 10, 0, 0);
        off.Children.Add(open);
        Grid.SetRow(off, 1); Children.Add(_off = off);

        _vm.Changed += () => Dispatcher.Invoke(Render);
        Loaded += (_, _) => { AiAssistantViewModel.Ai.Changed += OnSettings; Render(); };
        Unloaded += (_, _) => AiAssistantViewModel.Ai.Changed -= OnSettings;
        Render();
    }

    private void OnSettings() => Dispatcher.BeginInvoke(Render);

    private void Send()
    {
        var q = _input.Text;
        if (q.Trim().Length == 0 || _vm.Busy) return;
        _input.Text = "";
        _ = _vm.SendAsync(q);
    }

    private void Render()
    {
        var on = _vm.Enabled;
        _chat.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _off.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _provider.Text = on ? _vm.ProviderText : "Off";
        _send.Content = _vm.Busy ? "Stop" : "Send";
        _lines.Children.Clear();
        if (_vm.Lines.Count == 0)
            _lines.Children.Add(new TextBlock
            {
                Text = "Ask about trend, levels, structure or a candle pattern. The assistant sees the active chart up to the replay time — nothing after it, and not your journal.",
                Foreground = Res<Brush>("MutedBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), LineHeight = 17,
            });
        foreach (var l in _vm.Lines)
            _lines.Children.Add(ChatKit.Bubble(l.Role, l.Text.Length == 0 && _vm.Busy ? "…" : l.Text, l.IsError));
        _scroll.ScrollToEnd();
    }
}
