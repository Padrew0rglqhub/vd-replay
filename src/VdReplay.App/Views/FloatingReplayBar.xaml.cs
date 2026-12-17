using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace VdReplay.App.Views;

/// <summary>Pływający pasek replaya nad wykresem. Położenie = ułamki wolnego miejsca w obszarze (host), więc przeżywa zmianę rozmiaru okna.</summary>
public partial class FloatingReplayBar : UserControl
{
    private const double DefaultX = 0.5, DefaultY = 1.0;
    private (double X, double Y)? _frac;            // null = domyślne
    private bool _dragging;
    private Point _grab;                            // mysz względem paska w chwili chwycenia
    private FrameworkElement? _host;
    private readonly System.Windows.Media.Effects.Effect? _shadow;

    /// <summary>true = zadokowany pasek (pełna szerokość, bez uchwytu i cienia); false = pływający.</summary>
    public static readonly DependencyProperty DockedProperty =
        DependencyProperty.Register(nameof(Docked), typeof(bool), typeof(FloatingReplayBar),
            new PropertyMetadata(false, (d, _) => ((FloatingReplayBar)d).ApplyMode()));
    public bool Docked { get => (bool)GetValue(DockedProperty); set => SetValue(DockedProperty, value); }

    public FloatingReplayBar()
    {
        InitializeComponent();
        _shadow = Root.Effect;
        ApplyMode();
        SizeChanged += (_, _) => Layout();
        DataContextChanged += (_, _) => { _frac = Replay?.BarPosition; Layout(); };
    }

    private void ApplyMode()
    {
        var docked = Docked;
        Grip.Visibility = GripSep.Visibility = docked ? Visibility.Collapsed : Visibility.Visible;
        Root.Effect = docked ? null : (System.Windows.Media.Effects.Effect?)_shadow;
        HorizontalAlignment = docked ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        VerticalAlignment = docked ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        ModeIcon.Data = (Geometry)FindResource(docked ? "IconPopOut" : "IconDock");
        ModeButton.ToolTip = docked ? "Float over the chart" : "Dock below the chart";
        if (docked) Margin = new Thickness(0); else Layout();
    }

    private ReplayViewModel? Replay => DataContext as ReplayViewModel;

    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        Attach();
    }

    private void Attach()
    {
        if (_host is not null) _host.SizeChanged -= OnHostSize;
        _host = VisualParent as FrameworkElement;
        if (_host is not null) _host.SizeChanged += OnHostSize;
        _frac = Replay?.BarPosition;
        Layout();
    }

    private void OnHostSize(object sender, SizeChangedEventArgs e) => Layout();

    /// <summary>Wolne miejsce na przesunięcie (host minus pasek).</summary>
    private (double W, double H) Free() =>
        _host is null ? (0, 0) : (Math.Max(0, _host.ActualWidth - ActualWidth), Math.Max(0, _host.ActualHeight - ActualHeight));

    private void Layout()
    {
        if (_host is null || Docked) return;
        var (fw, fh) = Free();
        var f = _frac ?? (DefaultX, DefaultY);
        Margin = new Thickness(Math.Round(Math.Clamp(f.X, 0, 1) * fw), Math.Round(Math.Clamp(f.Y, 0, 1) * fh), 0, 0);
    }

    private void OnGripDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            _frac = null; Replay?.SetBarPosition(null); Layout();
            e.Handled = true; return;
        }
        _dragging = true;
        _grab = e.GetPosition(this);
        Grip.CaptureMouse();
        e.Handled = true;
    }

    private void OnGripMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || _host is null) return;
        var p = e.GetPosition(_host);
        var (fw, fh) = Free();
        var x = Math.Clamp(p.X - _grab.X, 0, fw);
        var y = Math.Clamp(p.Y - _grab.Y, 0, fh);
        _frac = (fw > 0 ? x / fw : DefaultX, fh > 0 ? y / fh : DefaultY);
        Layout();
    }

    private void OnGripUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        Grip.ReleaseMouseCapture();
        Replay?.SetBarPosition(_frac);
    }

    private void OnGripLost(object sender, MouseEventArgs e) => _dragging = false;

    private static void OpenMenu(ContextMenu menu, FrameworkElement target)
    {
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Top;       // pasek stoi nisko — menu rośnie w górę
        menu.IsOpen = true;
    }

    private void OnSpeedClick(object sender, RoutedEventArgs e)
    {
        if (Replay is not { } r) return;
        var menu = new ContextMenu { MinWidth = 90 };
        foreach (var s in ReplayViewModel.SpeedChoices)
        {
            var speed = s;
            var item = new MenuItem { Header = ReplayViewModel.SpeedText(s), MinWidth = 90, IsChecked = s == r.Speed };
            if (s == r.Speed) item.Foreground = (Brush)FindResource("AccentBrush");
            item.Click += (_, _) => r.SetSpeed(speed);
            menu.Items.Add(item);
        }
        OpenMenu(menu, SpeedButton);
    }

    private void OnJumpClick(object sender, RoutedEventArgs e)
    {
        if (Replay is not { } r) return;
        var menu = new ContextMenu();
        void Add(string header, string kind)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => r.JumpCommand.Execute(kind);
            menu.Items.Add(item);
        }
        Add($"To date / time ({VdReplay.Core.Charting.MarketTime.DisplayLabel})…", "date");
        Add("To next RTH open", "rth");
        Add("To next day (18:00 NY)", "day");
        menu.Items.Add(new Separator());
        var targets = r.JumpTargets;
        for (var i = 0; i < targets.Count; i++)
            Add($"To {targets[i].Name} ({VdReplay.Core.OrderFlow.VaSessions.Hhmm(targets[i].StartMin)} {VdReplay.Core.Charting.MarketTime.LabelOf(VdReplay.Core.Charting.MarketTime.TryZone(targets[i].Zone) ?? TimeZoneInfo.Utc)})", "jt:" + i);
        var edit = new MenuItem { Header = "Edit targets…" };
        edit.Click += (_, _) => JumpTargetsWindow.Open(Window.GetWindow(this), r.EditableJumpTargets(), r.JumpTargetsChanged);
        menu.Items.Add(edit);
        menu.Items.Add(new Separator());
        Add("+15 min", "15m");
        Add("+1 h", "1h");
        OpenMenu(menu, JumpButton);
    }
}
