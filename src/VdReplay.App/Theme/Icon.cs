using System.Windows;
using System.Windows.Media;

namespace VdReplay.App.Theme;

/// <summary>Ikona wektorowa: geometria w siatce 24x24 rysowana cienką kreską kolorem Foreground (dziedziczonym).</summary>
public sealed class Icon : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(Geometry), typeof(Icon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty =
        System.Windows.Documents.TextElement.ForegroundProperty.AddOwner(typeof(Icon),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeWidthProperty = DependencyProperty.Register(
        nameof(StrokeWidth), typeof(double), typeof(Icon),
        new FrameworkPropertyMetadata(1.6, FrameworkPropertyMetadataOptions.AffectsRender));

    static Icon()
    {
        WidthProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(18.0));
        HeightProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(18.0));
    }

    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public Brush? Foreground { get => (Brush?)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double StrokeWidth { get => (double)GetValue(StrokeWidthProperty); set => SetValue(StrokeWidthProperty, value); }

    /// <summary>Ikona z <c>Icons.xaml</c> (klucz np. „IconClose”); kolor dziedziczony z rodzica albo podany.</summary>
    public static Icon Of(string key, double size = 14, Brush? foreground = null)
    {
        var i = new Icon { Data = (Geometry)Application.Current.FindResource(key), Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        if (foreground is not null) i.Foreground = foreground;
        return i;
    }

    /// <summary>Ikona + tekst obok (treść przycisku).</summary>
    public static System.Windows.Controls.StackPanel WithText(string key, string text, double size = 14, double fontSize = 12)
    {
        var sp = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        sp.Children.Add(Of(key, size));
        sp.Children.Add(new System.Windows.Controls.TextBlock { Text = text, FontSize = fontSize, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    /// <summary>Rysuje ikonę w prostokącie na płótnie (wykres): ta sama kreska co kontrolka, kolor z motywu.</summary>
    public static void Draw(DrawingContext dc, string key, Rect r, Brush brush, double strokeWidth = 1.6)
    {
        var g = (Geometry)Application.Current.FindResource(key);
        var scale = Math.Min(r.Width, r.Height) / 24.0;
        dc.PushTransform(new TranslateTransform(r.X + (r.Width - 24 * scale) / 2, r.Y + (r.Height - 24 * scale) / 2));
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(null, new Pen(brush, strokeWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, g);
        dc.Pop(); dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Data is null || Foreground is null) return;
        var scale = Math.Min(ActualWidth, ActualHeight) / 24.0;
        dc.PushTransform(new ScaleTransform(scale, scale));
        var pen = new Pen(Foreground, StrokeWidth)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        dc.DrawGeometry(null, pen, Data);
        dc.Pop();
    }
}
