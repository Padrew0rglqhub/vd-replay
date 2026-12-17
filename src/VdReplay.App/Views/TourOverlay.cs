using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace VdReplay.App.Views;

/// <summary>Jeden krok przewodnika: tytuł, tekst, element do podświetlenia (null albo niewidoczny = dymek na środku), opcjonalny przycisk akcji.</summary>
internal sealed record TourStep(string Title, string Text, Func<DependencyObject, FrameworkElement?> Target, string? NeedsSession = null,
    string? ActionLabel = null, Action? Action = null, Func<DependencyObject, FrameworkElement?>? TargetEnd = null, Action? Enter = null, Action? Leave = null);

/// <summary>
/// Przewodnik po pierwszym uruchomieniu: przyciemnienie z wyciętym otworem wokół elementu, dymek z krokiem i przyciskami Back / Next / Skip.
/// Wygląd z motywu apki (Card, PrimaryButton, kolory z palety). Klawisze: strzałki, Enter, Esc. Koniec albo Skip wywołuje <see cref="Closed"/>.
/// </summary>
internal sealed class TourOverlay : Grid
{
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    private readonly IReadOnlyList<TourStep> _steps;
    private readonly DependencyObject _root;
    private readonly Path _dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)) };
    private readonly Border _ring = new() { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5), IsHitTestVisible = false };
    private readonly Canvas _canvas = new();
    private readonly Border _bubble = new() { Width = 340, Padding = new Thickness(16, 14, 16, 12) };
    private readonly TextBlock _count = new() { FontSize = 11.5 };
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _text = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 18, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _note = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _action = new() { Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 3, 12, 3), MinHeight = 26 };
    private readonly TextBlock _actionStatus = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _back, _next, _skip;
    private int _i;
    private int _entered = -1;   // krok, którego Enter już wykonano (Leave przy zmianie kroku i zamknięciu)

    /// <summary>Koniec przewodnika: true = przeklikany do końca (Done), false = Skip / Esc.</summary>
    public event Action<bool>? Closed;

    /// <summary>Tryb czekania (np. pobieranie danych demo): bez Back / Next, tekst podmieniany z zewnątrz przez <see cref="SetText"/>.</summary>
    public bool Waiting { get; init; }
    public void SetText(string text) { _text.Text = text; Layout(); }
    public void SetSkipLabel(string text) => _skip.Content = text;

    public TourOverlay(DependencyObject root, IReadOnlyList<TourStep> steps)
    {
        _root = root; _steps = steps;
        Panel.SetZIndex(this, 1000);
        Focusable = true;
        _dim.Fill = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0));
        _ring.BorderBrush = Res<Brush>("AccentBrush");
        _bubble.Style = Res<Style>("Card");
        _bubble.Background = Res<Brush>("ControlBrush"); _bubble.BorderBrush = Res<Brush>("LineStrongBrush");
        _title.Foreground = Res<Brush>("TextBrush");
        _count.Foreground = Res<Brush>("MutedBrush"); _text.Foreground = Res<Brush>("TextSoftBrush"); _note.Foreground = Res<Brush>("MutedBrush");
        _actionStatus.Foreground = Res<Brush>("TextSoftBrush");
        _action.Style = Res<Style>("PrimaryButton");
        _action.Click += (_, _) => { _steps[_i].Action?.Invoke(); SyncAction(); };
        _back = Btn("Back", () => Go(_i - 1)); _next = Btn("Next", () => Go(_i + 1), primary: true); _skip = Btn("Skip", () => Close(false));
        var skipLink = _skip; skipLink.Style = Res<Style>("GhostButton"); skipLink.Width = double.NaN; skipLink.Padding = new Thickness(8, 0, 8, 0);

        var buttons = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.Children.Add(skipLink); Grid.SetColumn(skipLink, 0); skipLink.HorizontalAlignment = HorizontalAlignment.Left;
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_back); right.Children.Add(_next);
        _back.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(right); Grid.SetColumn(right, 1);

        var sp = new StackPanel();
        sp.Children.Add(_count); sp.Children.Add(_title); sp.Children.Add(_text); sp.Children.Add(_note); sp.Children.Add(_action); sp.Children.Add(_actionStatus); sp.Children.Add(buttons);
        _bubble.Child = sp;

        Children.Add(_dim);
        _canvas.Children.Add(_ring); _canvas.Children.Add(_bubble);
        Children.Add(_canvas);
        SizeChanged += (_, _) => Layout();
        KeyDown += OnKey;
        Loaded += (_, _) => { Focus(); Go(0); if (Waiting) { _back.Visibility = _next.Visibility = Visibility.Collapsed; _count.Visibility = Visibility.Collapsed; } };
        DemoJob.Changed += SyncAction;
        Unloaded += (_, _) => DemoJob.Changed -= SyncAction;
    }

    private static Button Btn(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, MinWidth = 64, MinHeight = 26, Padding = new Thickness(12, 3, 12, 3), Focusable = false };
        if (primary) b.Style = Res<Style>("PrimaryButton");
        b.Click += (_, _) => click();
        return b;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(false); break;
            case Key.Right or Key.Enter or Key.Space: if (!Waiting) Go(_i + 1); break;
            case Key.Left: if (!Waiting) Go(_i - 1); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Ułóż otwór i dymek od nowa (np. okno ustawień się pokazało albo przesunęło).</summary>
    internal void Relayout() => Layout();

    /// <summary>Następny krok (zrzuty --tour-shots).</summary>
    internal void Next() => Go(_i + 1);

    public void Close(bool completed) { LeaveStep(); if (Parent is Panel p) p.Children.Remove(this); Closed?.Invoke(completed); }

    private void LeaveStep()
    {
        if (_entered < 0) return;
        var s = _steps[_entered]; _entered = -1;
        s.Leave?.Invoke();
    }

    private void Go(int i)
    {
        if (i < 0) return;
        if (i >= _steps.Count) { Close(true); return; }
        if (_entered != i) LeaveStep();
        _i = i;
        var s = _steps[i];
        if (_entered != i) { _entered = i; s.Enter?.Invoke(); }
        _count.Text = $"{i + 1} of {_steps.Count}";
        _title.Text = s.Title; _text.Text = s.Text;
        _back.IsEnabled = i > 0;
        _next.Content = i == _steps.Count - 1 ? "Done" : "Next";
        _action.Content = s.ActionLabel; _action.Visibility = s.ActionLabel is null ? Visibility.Collapsed : Visibility.Visible;
        SyncAction();
        // element poza widokiem (dashboard przewijany, mały monitor) → przewiń do niego, potem ułóż otwór od nowa
        var t = s.Target(_root);
        t?.BringIntoView();
        Layout();
        Dispatcher.BeginInvoke(Layout, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SyncAction()
    {
        var s = _steps[_i];
        if (s.ActionLabel is null) { _actionStatus.Visibility = Visibility.Collapsed; return; }
        _action.IsEnabled = !DemoJob.Running;
        _actionStatus.Text = DemoJob.Status;
        _actionStatus.Visibility = DemoJob.Status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _actionStatus.Foreground = Res<Brush>(DemoJob.Last is { Errors.Count: > 0 } ? "DangerBrush" : "TextSoftBrush");
    }

    private void Layout()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0 || _i >= _steps.Count) return;
        var s = _steps[_i];
        Rect? Bounds(FrameworkElement? e)
        {
            if (e is not { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 } || !IsLoaded) return null;
            if (PresentationSource.FromVisual(e) is { } src && src == PresentationSource.FromVisual(this))
                return e.TransformToVisual(this).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
            // element w innym oknie (ustawienia platformy) — przez współrzędne ekranu
            try { return new Rect(PointFromScreen(e.PointToScreen(new Point(0, 0))), PointFromScreen(e.PointToScreen(new Point(e.ActualWidth, e.ActualHeight)))); }
            catch (InvalidOperationException) { return null; }
        }
        Rect? hole = null;
        if (Bounds(s.Target(_root)) is { } r0)
        {
            var r = r0;
            if (s.TargetEnd is { } te && Bounds(te(_root)) is { } r1) r.Union(r1);   // obszar od elementu do elementu (np. cały blok statystyk)
            r.Inflate(4, 4);
            hole = Rect.Intersect(r, new Rect(0, 0, ActualWidth, ActualHeight));
            if (hole.Value.IsEmpty) hole = null;
        }
        var full = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
        if (hole is { } h)
        {
            _dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(h, 5, 5));
            Canvas.SetLeft(_ring, h.X); Canvas.SetTop(_ring, h.Y); _ring.Width = h.Width; _ring.Height = h.Height; _ring.Visibility = Visibility.Visible;
            _note.Visibility = Visibility.Collapsed;
        }
        else
        {
            _dim.Data = full; _ring.Visibility = Visibility.Collapsed;
            _note.Text = s.NeedsSession ?? "";
            _note.Visibility = s.NeedsSession is null ? Visibility.Collapsed : Visibility.Visible;
        }
        _bubble.Measure(new Size(_bubble.Width, ActualHeight));
        var bw = _bubble.Width; var bh = _bubble.DesiredSize.Height;
        double x, y;
        if (hole is { } t)
        {
            x = Math.Clamp(t.X + (t.Width - bw) / 2, 12, Math.Max(12, ActualWidth - bw - 12));
            if (t.Bottom + 14 + bh <= ActualHeight - 8) y = t.Bottom + 14;                       // pod elementem
            else if (t.Top - 14 - bh >= 8) y = t.Top - 14 - bh;                                  // nad elementem
            else { y = Math.Clamp(t.Y, 8, Math.Max(8, ActualHeight - bh - 8)); x = t.Right + 14 + bw <= ActualWidth - 8 ? t.Right + 14 : t.X - 14 - bw >= 8 ? t.X - 14 - bw : (ActualWidth - bw) / 2;
                   if (x == (ActualWidth - bw) / 2) y = Math.Clamp(t.Y + (t.Height - bh) / 2, 8, Math.Max(8, ActualHeight - bh - 8)); }   // obok; element na cały ekran → dymek na środku
        }
        else { x = (ActualWidth - bw) / 2; y = (ActualHeight - bh) / 2; }
        Canvas.SetLeft(_bubble, x); Canvas.SetTop(_bubble, y);
    }
}
