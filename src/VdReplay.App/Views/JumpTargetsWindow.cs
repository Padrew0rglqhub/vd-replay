using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.Charting;
using VdReplay.Core.Settings;

namespace VdReplay.App.Views;

/// <summary>Okno „Edit…” z menu Jump: własne cele skoku (nazwa, godzina, strefa); zmiany od razu, lista globalna w settings.json. Nieblokujące, jedno na aplikację.</summary>
public sealed class JumpTargetsWindow : Window
{
    private static JumpTargetsWindow? _current;
    private readonly List<JumpTarget> _list;
    private readonly Action _changed;
    private readonly ContentControl _body = new();

    public static void Open(Window? owner, List<JumpTarget> list, Action changed)
    {
        if (_current is { IsLoaded: true } w) { w.Activate(); return; }
        _current = new JumpTargetsWindow(list, changed) { Owner = owner };
        _current.Closed += (_, _) => _current = null;
        _current.Show();
    }

    private JumpTargetsWindow(List<JumpTarget> list, Action changed)
    {
        _list = list; _changed = changed;
        Width = 560; Height = 420; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 480; MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "Jump targets";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        Content = AiSettingsWindow.Frame(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body }, "Jump targets", Close, DragMove);
        Build();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };
    }

    private static StackPanel Inline(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items) { if (i is FrameworkElement fe && p.Children.Count > 0) fe.Margin = new Thickness(fe.Margin.Left + 6, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom); p.Children.Add(i); }
        return p;
    }

    private static TextBlock Cap(string t) => new() { Text = t, Foreground = (Brush)Application.Current.FindResource("MutedBrush"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Lista celów: nazwa, godzina, strefa, usuń; „Add target”; „Defaults” przywraca gotowe przykłady.</summary>
    private void Build()
    {
        var p = new StackPanel { Margin = new Thickness(20, 16, 20, 16), HorizontalAlignment = HorizontalAlignment.Left };
        var k = new SettingsKit(p, () => { foreach (var t in _list) t.Normalize(); _changed(); }) { Building = true };
        void Rebuild() { _changed(); Dispatcher.BeginInvoke(Build); }
        k.Title("Jump targets", "Jump menu: moves the replay forward to the next occurrence of the time of day (Mon-Fri in the chosen zone, summer time included).");
        var head = Inline(Cap("Name"), Cap("Time"), Cap("Time zone"));
        ((FrameworkElement)head.Children[1]).Margin = new Thickness(144, 0, 0, 0);
        ((FrameworkElement)head.Children[2]).Margin = new Thickness(46, 0, 0, 0);
        head.Margin = new Thickness(0, 8, 0, 4);
        k.Add(head);
        foreach (var x in _list)
        {
            var t = x;
            var del = new Button { Style = (Style)Application.Current.FindResource("GhostButton"), Width = 28, Height = 28, ToolTip = "Remove " + t.Name,
                Content = new VdReplay.App.Theme.Icon { Data = (Geometry)Application.Current.FindResource("IconTrash"), Width = 16, Height = 16 } };
            del.Click += (_, _) => { _list.Remove(t); Rebuild(); };
            var row = Inline(k.TextField(() => t.Name, v => t.Name = v, 150, 30), k.Time(() => t.StartMin, v => t.StartMin = v, "", 64), k.Dropdown(MarketTime.ZoneChoices(t.Zone), () => t.Zone, v => t.Zone = v, 150), del);
            row.Margin = new Thickness(0, 2, 0, 2);
            k.Add(row);
        }
        var add = k.ActionButton("Add target", () => { _list.Add(new JumpTarget("Target " + (_list.Count + 1), 9 * 60, "America/New_York")); Rebuild(); });
        add.IsEnabled = _list.Count < JumpTarget.MaxTargets;
        var reset = k.ActionButton("Defaults", () => { _list.Clear(); _list.AddRange(JumpTarget.Defaults()); Rebuild(); });
        var buttons = Inline(add, reset); buttons.Margin = new Thickness(0, 8, 0, 4);
        k.Add(buttons);
        k.Note("The jump goes to the first moment of that minute that is later than the replay time now. Going back is not possible in Jump (same as the other items); use the chart menu \"Replay to this date\" to rewind.");
        k.Building = false;
        _body.Content = p;
    }
}
