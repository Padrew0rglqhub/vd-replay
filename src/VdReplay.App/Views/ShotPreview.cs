using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace VdReplay.App.Views;

/// <summary>
/// Podgląd zrzutu w pełnym rozmiarze: ciemne tło nad oknem apki, obraz dopasowany do okna, strzałki (← → i przyciski) między zrzutami
/// tego samego trade'u, Esc / klik w tło / krzyżyk zamyka. Własne okno bez ramki — strzałki nie przesuwają replaya.
/// </summary>
internal sealed class ShotPreview : Grid
{
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    private readonly IReadOnlyList<string> _paths;
    private readonly IReadOnlyList<string> _captions;
    private readonly Image _image = new() { Stretch = Stretch.Uniform, Margin = new Thickness(56, 44, 56, 16) };
    private readonly TextBlock _caption = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly TextBlock _missing = new() { Text = "Screenshot file is missing", FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _prev, _next;
    private int _index;

    /// <summary>Zamknij (okno podglądu).</summary>
    public event Action? CloseRequested;

    public ShotPreview(IReadOnlyList<string> paths, IReadOnlyList<string> captions, int index)
    {
        _paths = paths; _captions = captions;
        var back = (Color)Application.Current.FindResource("BackColor");
        Background = new SolidColorBrush(back) { Opacity = 0.94 };
        _caption.Foreground = Res<Brush>("TextBrush"); _missing.Foreground = Res<Brush>("MutedBrush");
        Children.Add(_missing);
        Children.Add(_image);
        var top = new DockPanel { Height = 40, VerticalAlignment = VerticalAlignment.Top, LastChildFill = true };
        var close = Ghost("IconClose", "Close (Esc)");
        close.Click += (_, _) => CloseRequested?.Invoke();
        DockPanel.SetDock(close, Dock.Right); top.Children.Add(close); top.Children.Add(_caption);
        Children.Add(top);
        _prev = Ghost("IconChevronLeft", "Previous screenshot (Left arrow)"); _prev.HorizontalAlignment = HorizontalAlignment.Left; _prev.Margin = new Thickness(10, 0, 0, 0);
        _next = Ghost("IconChevronRight", "Next screenshot (Right arrow)"); _next.HorizontalAlignment = HorizontalAlignment.Right; _next.Margin = new Thickness(0, 0, 10, 0);
        _prev.VerticalAlignment = _next.VerticalAlignment = VerticalAlignment.Center;
        _prev.Width = _next.Width = 40; _prev.Height = _next.Height = 56;
        _prev.Click += (_, _) => Go(-1); _next.Click += (_, _) => Go(1);
        Children.Add(_prev); Children.Add(_next);
        MouseLeftButtonUp += (_, e) => { if (ReferenceEquals(e.OriginalSource, this)) CloseRequested?.Invoke(); };
        Go(0, index);
    }

    private static Button Ghost(string icon, string tip) => new()
    {
        Style = Res<Style>("GhostButton"), Width = 36, Height = 32, Focusable = false, ToolTip = tip,
        Content = new Theme.Icon { Data = Res<Geometry>(icon), Width = 20, Height = 20 },
    };

    public int Index => _index;

    public void Go(int delta, int? absolute = null)
    {
        if (_paths.Count == 0) return;
        _index = Math.Clamp(absolute ?? _index + delta, 0, _paths.Count - 1);
        var img = TradeDetailsPane.LoadImage(_paths[_index]);
        _image.Source = img;
        _missing.Visibility = img is null ? Visibility.Visible : Visibility.Collapsed;
        _caption.Text = $"{_index + 1} / {_paths.Count} · {_captions[_index]}";
        _prev.IsEnabled = _index > 0; _next.IsEnabled = _index < _paths.Count - 1;
        _prev.Opacity = _prev.IsEnabled ? 1 : 0.35; _next.Opacity = _next.IsEnabled ? 1 : 0.35;
    }

    /// <summary>Otwiera podgląd nad oknem, w którym leży <paramref name="anchor"/> (modalnie; zamyka Esc).</summary>
    public static void Show(FrameworkElement anchor, IReadOnlyList<string> paths, IReadOnlyList<string> captions, int index)
    {
        var owner = Window.GetWindow(anchor);
        var view = new ShotPreview(paths, captions, index);
        var w = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, AllowsTransparency = true,
            Background = Brushes.Transparent, Content = view, Owner = owner, Title = "Screenshot",
        };
        if (owner is not null)
        {
            var tl = owner.PointToScreen(new Point(0, 0));
            var src = PresentationSource.FromVisual(owner)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var p = src.Transform(tl);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = p.X; w.Top = p.Y;
            w.Width = owner.ActualWidth; w.Height = owner.ActualHeight;
        }
        else { w.Width = 1280; w.Height = 800; w.WindowStartupLocation = WindowStartupLocation.CenterScreen; }
        view.CloseRequested += w.Close;
        w.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { w.Close(); e.Handled = true; }
            else if (e.Key == Key.Left) { view.Go(-1); e.Handled = true; }
            else if (e.Key == Key.Right) { view.Go(1); e.Handled = true; }
        };
        w.ShowDialog();
    }
}
