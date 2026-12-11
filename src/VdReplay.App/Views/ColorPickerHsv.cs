using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using VdReplay.App.Theme;
using VdReplay.Core.Theming;

namespace VdReplay.App.Views;

/// <summary>
/// Próbnik koloru: pole nasycenie/jasność (HSV), pasek odcienia, suwak przezroczystości i pole HEX (#AARRGGBB albo #RRGGBB).
/// Każda zmiana od razu woła <see cref="ColorChanged"/>. Biel/czerń gradientów to geometria próbnika, nie kolory motywu.
/// </summary>
internal sealed class ColorPickerHsv : StackPanel
{
    private const double W = 224, H = 150, HueH = 12;
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    private double _h, _s, _v;
    private byte _a = 255;
    private bool _sync;
    private readonly SolidColorBrush _hueFill = new();
    private readonly Canvas _sv = new() { Width = W, Height = H, ClipToBounds = true, Cursor = Cursors.Cross };
    private readonly Canvas _hue = new() { Width = W, Height = HueH, Cursor = Cursors.Hand };
    private readonly Ellipse _svThumb, _svThumbIn;
    private readonly Border _hueThumb;
    private readonly Slider _alpha;
    private readonly TextBlock _alphaVal;
    private readonly TextBox _hex;
    private readonly SolidColorBrush _chipFill = new();

    public event Action<uint>? ColorChanged;

    public ColorPickerHsv(uint argb, bool compact = false)
    {
        Width = W;
        _sv.Children.Add(new Rectangle { Width = W, Height = H, Fill = _hueFill });
        _sv.Children.Add(new Rectangle { Width = W, Height = H, Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) });
        _sv.Children.Add(new Rectangle { Width = W, Height = H, Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) });
        _svThumb = new Ellipse { Width = 12, Height = 12, Stroke = Res<Brush>("BackBrush"), StrokeThickness = 3, IsHitTestVisible = false };
        _svThumbIn = new Ellipse { Width = 12, Height = 12, Stroke = Res<Brush>("TextBrush"), StrokeThickness = 1.5, IsHitTestVisible = false };
        _sv.Children.Add(_svThumb); _sv.Children.Add(_svThumbIn);
        Children.Add(new Border { CornerRadius = new CornerRadius(6), Child = _sv, ClipToBounds = true, BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(1) });

        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (var i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1, 255), i / 6.0));
        rainbow.Freeze();
        _hue.Children.Add(new Rectangle { Width = W, Height = HueH, Fill = rainbow, RadiusX = 4, RadiusY = 4 });
        _hueThumb = new Border { Width = 6, Height = HueH + 4, BorderBrush = Res<Brush>("TextBrush"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(2), IsHitTestVisible = false };
        Canvas.SetTop(_hueThumb, -2);
        _hue.Children.Add(_hueThumb);
        Children.Add(new Border { Margin = new Thickness(0, 10, 0, 0), Child = _hue });

        _alphaVal = new TextBlock { Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _alpha = new Slider { Style = Res<Style>("SettingsSlider"), Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
        _alpha.ValueChanged += (_, e) => { if (_sync) return; _a = (byte)Math.Round(e.NewValue * 2.55); Push(); };
        var aRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var aLbl = new TextBlock { Text = "Opacity", Foreground = Res<Brush>("TextSoftBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(aLbl, Dock.Left); DockPanel.SetDock(_alphaVal, Dock.Right);
        aRow.Children.Add(aLbl); aRow.Children.Add(_alphaVal); aRow.Children.Add(_alpha);
        if (!compact) Children.Add(aRow);

        _hex = new TextBox { Style = Res<Style>("SettingsNum"), Width = 100, TextAlignment = TextAlignment.Left, MaxLength = 9, ToolTip = "HEX: #AARRGGBB or #RRGGBB" };
        _hex.LostFocus += (_, _) => CommitHex();
        _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitHex(); };
        var hRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
        var hLbl = new TextBlock { Text = "HEX", Foreground = Res<Brush>("TextSoftBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var chip = new Border { Width = 40, Height = 22, CornerRadius = new CornerRadius(5), Background = _chipFill, BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(1) };
        DockPanel.SetDock(hLbl, Dock.Left); DockPanel.SetDock(_hex, Dock.Left); DockPanel.SetDock(chip, Dock.Right);
        hRow.Children.Add(hLbl); hRow.Children.Add(_hex); hRow.Children.Add(chip);
        if (!compact) Children.Add(hRow);

        _sv.MouseLeftButtonDown += (_, e) => { _sv.CaptureMouse(); SvAt(e.GetPosition(_sv)); };
        _sv.MouseMove += (_, e) => { if (_sv.IsMouseCaptured) SvAt(e.GetPosition(_sv)); };
        _sv.MouseLeftButtonUp += (_, _) => _sv.ReleaseMouseCapture();
        _hue.MouseLeftButtonDown += (_, e) => { _hue.CaptureMouse(); HueAt(e.GetPosition(_hue)); };
        _hue.MouseMove += (_, e) => { if (_hue.IsMouseCaptured) HueAt(e.GetPosition(_hue)); };
        _hue.MouseLeftButtonUp += (_, _) => _hue.ReleaseMouseCapture();

        SetColor(argb);
    }

    /// <summary>Dokładny kolor (z HEX/wejścia bez zaokrągleń HSV, dopóki użytkownik nie ruszy pola albo suwaka).</summary>
    public uint Value { get; private set; }

    /// <summary>Ustawia kolor z zewnątrz (bez zdarzenia).</summary>
    public void SetColor(uint argb)
    {
        var c = ThemeService.ToColor(argb);
        ToHsv(c, out var h, out _s, out _v);
        if (_s > 0 && _v > 0) _h = h;   // szarość/czerń nie gubi wybranego odcienia
        _a = c.A;
        Value = argb;
        Sync();
    }

    private void SvAt(Point p) { _s = Math.Clamp(p.X / W, 0, 1); _v = 1 - Math.Clamp(p.Y / H, 0, 1); Push(); }
    private void HueAt(Point p) { _h = Math.Clamp(p.X / W, 0, 1) * 359.999; Push(); }

    private void CommitHex()
    {
        if (ThemeFile.TryParseColor(_hex.Text, out var v)) { SetColor(v); ColorChanged?.Invoke(Value); }
        else Sync();
    }

    private void Push() { Value = ThemeService.ToArgb(FromHsv(_h, _s, _v, _a)); Sync(); ColorChanged?.Invoke(Value); }

    private void Sync()
    {
        _sync = true;
        _hueFill.Color = FromHsv(_h, 1, 1, 255);
        double x = _s * W - 6, y = (1 - _v) * H - 6;
        Canvas.SetLeft(_svThumb, x); Canvas.SetTop(_svThumb, y); Canvas.SetLeft(_svThumbIn, x); Canvas.SetTop(_svThumbIn, y);
        Canvas.SetLeft(_hueThumb, _h / 360 * W - 3);
        _alpha.Value = Math.Round(_a / 2.55);
        _alphaVal.Text = Math.Round(_a / 2.55) + " %";
        _chipFill.Color = ThemeService.ToColor(Value);
        if (!_hex.IsKeyboardFocused) _hex.Text = ThemeFile.FormatColor(Value);
        _sync = false;
    }

    internal static Color FromHsv(double h, double s, double v, byte a)
    {
        var c = v * s; var hp = h / 60; var x = c * (1 - Math.Abs(hp % 2 - 1)); var m = v - c;
        var (r, g, b) = (int)Math.Floor(hp) switch { 0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x), 3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x) };
        static byte B(double d) => (byte)Math.Round(Math.Clamp(d, 0, 1) * 255);
        return Color.FromArgb(a, B(r + m), B(g + m), B(b + m));
    }

    internal static void ToHsv(Color c, out double h, out double s, out double v)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        v = max; s = max == 0 ? 0 : d / max;
        h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
    }
}
