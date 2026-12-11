using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.App.Theme;

namespace VdReplay.App.Views.Dashboard;

/// <summary>Formatowanie liczb dashboardu: znak minus „−”, spacje tysięcy, R z 1–2 miejscami, czasy „h m”.</summary>
internal static class Fmt
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    public const string Dash = "—";

    private static string Group(double v, string f) => v.ToString(f, Ci).Replace(",", " ");
    private static string Sign(double v, bool plus) => v < 0 ? "−" : plus && v > 0 ? "+" : "";

    public static string Num(double v, int dec = 2) => Sign(v, false) + Math.Abs(v).ToString("0." + new string('0', dec), Ci);
    public static string R(double? v, bool plus = true, bool unit = true)
    {
        if (v is not { } x || !double.IsFinite(x)) return Dash;
        var a = Math.Abs(x);
        return Sign(Math.Round(x, 2), plus) + a.ToString(a >= 1 || a == 0 ? "0.0" : "0.00", Ci) + (unit ? " R" : "");
    }
    public static string Usd(double? v, bool plus = true)
    {
        if (v is not { } x || !double.IsFinite(x)) return Dash;
        var a = Math.Abs(x);
        return Sign(Math.Round(x, 2), plus) + "$" + (a >= 10 ? Group(Math.Round(a), "N0") : a.ToString("0.##", Ci));
    }
    public static string Pct(double? v) => v is { } x && double.IsFinite(x) ? Math.Round(x * 100).ToString("0", Ci) + "%" : Dash;
    public static string Ratio(double? v) => v is not { } x ? Dash : double.IsPositiveInfinity(x) ? "∞" : x.ToString("0.00", Ci);
    public static string Int(double v) => Group(Math.Round(v), "N0");

    /// <summary>Czas: „45 s”, „14 m”, „2 h 05 m”, „142 h 35 m”.</summary>
    public static string Dur(double? sec)
    {
        if (sec is not { } s || !double.IsFinite(s)) return Dash;
        if (s < 60) return Math.Round(s).ToString("0", Ci) + " s";
        var m = (long)Math.Round(s / 60);
        return m < 60 ? m + " m" : $"{Group(m / 60, "N0")} h {m % 60:00} m";
    }
    public static string Hours(double sec) => Group(Math.Round(sec / 3600), "N0") + " h";
    public static string Count(long n) => n >= 1_000_000 ? (n / 1e6).ToString("0.0", Ci) + " M" : n >= 10_000 ? (n / 1e3).ToString("0", Ci) + " K" : Group(n, "N0");
}

/// <summary>Klocki widoków dashboardu: karta, kafelek KPI, etykiety sekcji, przyciski z ikoną.</summary>
internal static class Kit
{
    public static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    public static Border Card(UIElement child, double pad = 16, Thickness? margin = null) => new()
    {
        Style = Res<Style>("Card"), Padding = new Thickness(pad), Child = child, Margin = margin ?? new Thickness(0),
    };

    /// <summary>Wewnętrzny kafelek (KPI w karcie): tło przycisków, mniejsze zaokrąglenie.</summary>
    public static Border Tile(UIElement child, Thickness? margin = null) => new()
    {
        Background = Ink.B("ControlBrush"), CornerRadius = Res<object>("ControlRadius") is CornerRadius r ? r : new CornerRadius(8),
        Padding = new Thickness(12, 9, 12, 10), Child = child, Margin = margin ?? new Thickness(4),
    };

    public static TextBlock Label(string text, double size = 10.5) => new()
    {
        Text = text.ToUpperInvariant(), Foreground = Ink.Muted, FontSize = size, FontWeight = FontWeights.SemiBold,
    };

    public static TextBlock Small(string text, Brush? b = null, double size = 11.5) => new() { Text = text, Foreground = b ?? Ink.Muted, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };

    public static TextBlock Big(string text, Brush? b = null, double size = 22) => new()
    {
        Text = text, Foreground = b ?? Ink.Text, FontSize = size, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>Nagłówek sekcji strony: małe wersaliki z odstępem liter (TRADER PROFILE…).</summary>
    public static TextBlock Section(string text) => new()
    {
        Text = text.ToUpperInvariant(), Foreground = Ink.Soft, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 18, 0, 8),
    };

    /// <summary>Nagłówek w raporcie sesji (zwykła wielkość liter, pogrubiony).</summary>
    public static TextBlock Heading(string text) => new() { Text = text, Foreground = Ink.Text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 8) };

    /// <summary>Kafelek KPI: etykieta, duża wartość, opcjonalny podpis.</summary>
    public static StackPanel Kpi(string label, string value, Brush? valueBrush = null, string? sub = null, double size = 17, string? tip = null)
    {
        var sp = new StackPanel();
        var l = new TextBlock { Text = label, Foreground = Ink.Muted, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        sp.Children.Add(l);
        sp.Children.Add(new TextBlock { Text = value, Foreground = valueBrush ?? Ink.Text, FontSize = size, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        if (sub is not null) sp.Children.Add(Small(sub, null, 10.5));
        if (tip is not null) sp.ToolTip = tip;
        return sp;
    }

    public static Icon Icon(string key, double size = 15, Brush? b = null)
    {
        var i = new Icon { Data = Res<Geometry>(key), Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        if (b is not null) i.Foreground = b;
        return i;
    }

    /// <summary>Przycisk z ikoną (WPF Path z Icons.xaml) i tekstem.</summary>
    public static Button Button(string text, string? icon, Action click, string style = "", string? tip = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon is not null) sp.Children.Add(Icon(icon, 15));
        sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(icon is null ? 0 : 7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Button { Content = sp, ToolTip = tip, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        if (style.Length > 0) b.Style = Res<Style>(style);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Kontrolka segmentowa (All / Day / 1 Hour / 15 Min): wybrany = tło przycisku + tekst główny.</summary>
    public static Border Segments(string[] names, int selected, Action<int> pick)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var host = new Border { Background = Ink.B("InsetBrush"), CornerRadius = new CornerRadius(7), Padding = new Thickness(2), Child = sp };
        var buttons = new List<Button>();
        void Paint(int k) { for (var i = 0; i < buttons.Count; i++) { buttons[i].Background = i == k ? Ink.B("ControlBrush") : Brushes.Transparent; buttons[i].Foreground = i == k ? Ink.Text : Ink.Muted; } }
        for (var i = 0; i < names.Length; i++)
        {
            var k = i;
            var b = new Button { Style = Res<Style>("ChipButton"), Content = names[i], Height = 22, Padding = new Thickness(4, 0, 4, 0) };
            b.Click += (_, _) => { Paint(k); pick(k); };
            buttons.Add(b); sp.Children.Add(b);
        }
        Paint(selected);
        return host;
    }

    /// <summary>Etykieta-plakietka (Passed / Failed / Active, streak).</summary>
    public static Border Badge(string text, string colorKey, UIElement? icon = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (icon is not null) sp.Children.Add(icon);
        sp.Children.Add(new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Ink.B(colorKey.Replace("Color", "Brush")), Margin = new Thickness(icon is null ? 0 : 4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return new Border { Background = Ink.Alpha(colorKey, 0.16), CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 2), Child = sp, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    }

    public static Grid Cols(params double[] stars)
    {
        var g = new Grid();
        foreach (var s in stars) g.ColumnDefinitions.Add(new ColumnDefinition { Width = s < 0 ? new GridLength(-s) : s == 0 ? GridLength.Auto : new GridLength(s, GridUnitType.Star) });
        return g;
    }

    public static T At<T>(T e, int col, int row = 0, int span = 1) where T : UIElement
    {
        Grid.SetColumn(e, col); Grid.SetRow(e, row); if (span > 1) Grid.SetColumnSpan(e, span);
        return e;
    }

    public static void Rows(Grid g, int n) { for (var i = 0; i < n; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); }
}
