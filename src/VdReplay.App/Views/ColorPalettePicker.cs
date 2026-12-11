using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.App.Theme;
using VdReplay.Core.Theming;

namespace VdReplay.App.Views;

/// <summary>
/// Wybór koloru, wspólny dla całej apki: siatka 10 kolumn (szarości, mocne kolory, pod nimi jaśniejsze i ciemniejsze odcienie),
/// pod spodem ostatnio używane kolory i „+” (własny kolor: pole HSV i HEX), na dole suwak przezroczystości. Wartość = ARGB.
/// Kolory siatki to stała paleta, nie kolory motywu.
/// </summary>
internal sealed class ColorPalettePicker : StackPanel
{
    private const int Cols = 10;
    private const double Cell = 20, Gap = 4;
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    private static readonly uint[] Grays = [0xFFFFFF, 0xDBDBDB, 0xB8B8B8, 0x9C9C9C, 0x808080, 0x636363, 0x4A4A4A, 0x333333, 0x1A1A1A, 0x000000];
    private static readonly uint[] Hues = [0xF23645, 0xFF9800, 0xFFEB3B, 0x4CAF50, 0x089981, 0x00BCD4, 0x2962FF, 0x673AB7, 0x9C27B0, 0xE91E63];
    /// <summary>Rzędy pod mocnymi kolorami: dodatnie = domieszka bieli, ujemne = domieszka czerni.</summary>
    private static readonly double[] Mix = [0.8, 0.6, 0.4, 0.2, -0.25, -0.5];

    private readonly bool _opacity;
    private readonly int _minOpacity;
    private readonly List<(Border Cell, uint Rgb)> _cells = [];
    private readonly WrapPanel _recent = new() { Orientation = Orientation.Horizontal };
    private readonly ColorPickerHsv _custom;
    private readonly Slider _alpha;
    private readonly TextBlock _alphaVal = new() { Width = 46, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _hex;
    private bool _sync, _changed;

    /// <summary>Kolor ARGB (krycie w kanale A).</summary>
    public uint Value { get; private set; }
    public event Action<uint>? ColorChanged;

    /// <param name="onDefault">null = bez przycisku „Default”.</param>
    public ColorPalettePicker(uint argb, bool showOpacity = true, int minOpacity = 0, Action? onDefault = null)
    {
        _opacity = showOpacity; _minOpacity = minOpacity;
        Width = Cols * (Cell + Gap);
        Value = argb;

        var grid = new UniformGrid { Columns = Cols };
        void Row(IEnumerable<uint> rgbs) { foreach (var c in rgbs) grid.Children.Add(MakeCell(c)); }
        Row(Grays);
        Row(Hues);
        foreach (var m in Mix) Row(Hues.Select(h => Blend(h, m)));
        // odstęp między rzędem mocnych kolorów a odcieniami
        Children.Add(grid);

        Children.Add(new Border { Height = 1, Background = Res<Brush>("LineBrush"), Margin = new Thickness(0, 8, Gap, 8) });

        var plus = new Button { Style = Res<Style>("GhostButton"), Content = new TextBlock { Text = "+", FontSize = 16, Margin = new Thickness(0, -3, 0, 0) }, Width = Cell + 2, Height = Cell + 2, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, ToolTip = "Custom color", Margin = new Thickness(0, 0, Gap, 0) };
        var recentRow = new StackPanel { Orientation = Orientation.Horizontal };
        recentRow.Children.Add(_recent); recentRow.Children.Add(plus);
        Children.Add(recentRow);

        _custom = new ColorPickerHsv(argb | 0xFF000000, compact: true) { Margin = new Thickness(0, 10, Gap, 0), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left };
        _custom.ColorChanged += v => Pick((v & 0x00FFFFFF) | (Value & 0xFF000000));
        plus.Click += (_, _) => _custom.Visibility = _custom.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        Children.Add(_custom);

        _alpha = new Slider { Style = Res<Style>("SettingsSlider"), Minimum = minOpacity, Maximum = 100, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
        _alpha.ValueChanged += (_, e) => { if (_sync) return; Pick((Value & 0x00FFFFFF) | ((uint)Math.Round(e.NewValue * 2.55) << 24)); };
        if (showOpacity)
        {
            Children.Add(new TextBlock { Text = "Opacity", Foreground = Res<Brush>("TextSoftBrush"), Margin = new Thickness(0, 12, 0, 4) });
            var aRow = new DockPanel { Margin = new Thickness(0, 0, Gap, 0) };
            _alphaVal.Foreground = Res<Brush>("MutedBrush");
            DockPanel.SetDock(_alphaVal, Dock.Right);
            aRow.Children.Add(_alphaVal); aRow.Children.Add(_alpha);
            Children.Add(aRow);
        }

        _hex = new TextBox { Style = Res<Style>("SettingsNum"), Width = 90, TextAlignment = TextAlignment.Left, MaxLength = 9, ToolTip = "HEX: #RRGGBB (or #AARRGGBB)" };
        _hex.LostFocus += (_, _) => CommitHex();
        _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitHex(); Keyboard.ClearFocus(); } };
        var hRow = new DockPanel { Margin = new Thickness(0, 10, Gap, 0), LastChildFill = false };
        var hLbl = new TextBlock { Text = "HEX", Foreground = Res<Brush>("TextSoftBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(hLbl, Dock.Left); hRow.Children.Add(hLbl);
        DockPanel.SetDock(_hex, Dock.Left); hRow.Children.Add(_hex);
        if (onDefault is not null)
        {
            var reset = new Button { Content = "Default", MinHeight = 26, Padding = new Thickness(10, 2, 10, 2), FontSize = 12, ToolTip = "Back to the default color" };
            reset.Click += (_, _) => onDefault();
            DockPanel.SetDock(reset, Dock.Right); hRow.Children.Add(reset);
        }
        Children.Add(hRow);

        RebuildRecent();
        Sync();
    }

    /// <summary>Kolor zmieniony z zewnątrz (np. „Default”) — bez zdarzenia.</summary>
    public void SetColor(uint argb) { Value = argb; if (!_custom.IsMouseCaptureWithin) _custom.SetColor(argb | 0xFF000000); Sync(); }

    /// <summary>Rozwija własny kolor (zrzuty ekranu).</summary>
    internal void ShowCustom() => _custom.Visibility = Visibility.Visible;

    /// <summary>Po zamknięciu okienka: wybrany kolor trafia na początek „ostatnio używanych”.</summary>
    public void Commit()
    {
        if (!_changed) return;
        _changed = false;
        Recent.Add(Value & 0x00FFFFFF);
    }

    private Border MakeCell(uint rgb)
    {
        var c = ThemeService.ToColor(0xFF000000 | rgb);
        var cell = new Border { Width = Cell, Height = Cell, Margin = new Thickness(0, 0, Gap, Gap), CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(c), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = ThemeFile.FormatColor(0xFF000000 | rgb)[3..] };
        cell.MouseLeftButtonUp += (_, _) => Pick(rgb | (Value & 0xFF000000));
        _cells.Add((cell, rgb));
        return cell;
    }

    private void RebuildRecent()
    {
        _recent.Children.Clear();
        _cells.RemoveAll(x => x.Cell.Parent == _recent);
        foreach (var rgb in Recent.Items.Take(Cols - 1)) _recent.Children.Add(MakeCell(rgb));
    }

    private void Pick(uint argb)
    {
        if (_opacity) { var a = (uint)Math.Round(Math.Max(_minOpacity, Math.Round((argb >> 24) / 2.55)) * 2.55); argb = (argb & 0x00FFFFFF) | (Math.Min(255, a) << 24); }
        else argb |= 0xFF000000;
        Value = argb; _changed = true;
        if (!_custom.IsMouseCaptureWithin) _custom.SetColor(argb | 0xFF000000);
        Sync();
        ColorChanged?.Invoke(Value);
    }

    private void CommitHex()
    {
        var t = _hex.Text.Trim();
        if (!t.StartsWith('#')) t = "#" + t;
        if (t.Length == 4) t = "#" + string.Concat(t[1..].Select(ch => $"{ch}{ch}"));
        if (ThemeFile.TryParseColor(t, out var v)) Pick(t.Length == 7 ? (v & 0x00FFFFFF) | (Value & 0xFF000000) : v);
        else Sync();
    }

    private void Sync()
    {
        _sync = true;
        var rgb = Value & 0x00FFFFFF;
        foreach (var (cell, c) in _cells) cell.BorderBrush = c == rgb ? Res<Brush>("TextBrush") : Brushes.Transparent;
        var pct = Math.Round((Value >> 24) / 2.55);
        _alpha.Value = pct; _alphaVal.Text = pct + " %";
        if (!_hex.IsKeyboardFocused) _hex.Text = ThemeFile.FormatColor(Value | 0xFF000000)[3..].Insert(0, "#");
        _sync = false;
    }

    private static uint Blend(uint rgb, double m)
    {
        byte Ch(int sh) { var v = (rgb >> sh) & 0xFF; return (byte)Math.Round(m >= 0 ? v + (255 - v) * m : v * (1 + m)); }
        return ((uint)Ch(16) << 16) | ((uint)Ch(8) << 8) | Ch(0);
    }

    /// <summary>Ostatnio używane kolory (RGB), wspólne dla całej apki, zapisywane w folderze danych (recent-colors.json).</summary>
    internal static class Recent
    {
        private static List<uint>? _items;
        private static string? FilePath => string.IsNullOrEmpty(DataHub.DataDir) ? null : Path.Combine(DataHub.DataDir, "recent-colors.json");

        public static IReadOnlyList<uint> Items => _items ??= Load();

        /// <summary>Zrzuty ekranu: lista w pamięci, bez czytania i zapisu pliku.</summary>
        internal static void UseInMemory(params uint[] rgb) { _items = [.. rgb]; _memOnly = true; }
        private static bool _memOnly;

        public static void Add(uint rgb)
        {
            var l = (List<uint>)Items;
            l.Remove(rgb); l.Insert(0, rgb);
            if (l.Count > Cols - 1) l.RemoveRange(Cols - 1, l.Count - (Cols - 1));
            try { if (!_memOnly && FilePath is { } p) File.WriteAllText(p, JsonSerializer.Serialize(l.Select(x => ThemeFile.FormatColor(0xFF000000 | x)[3..]))); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static List<uint> Load()
        {
            try
            {
                if (FilePath is not { } p || !File.Exists(p)) return [];
                return (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(p)) ?? [])
                    .Select(s => ThemeFile.TryParseColor("#" + s, out var v) ? v & 0x00FFFFFF : (uint?)null).OfType<uint>().Distinct().Take(Cols - 1).ToList();
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
        }
    }
}
