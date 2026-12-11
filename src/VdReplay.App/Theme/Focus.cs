using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace VdReplay.App.Theme;

/// <summary>Po załadowaniu elementu ustawia na nim fokus (pole tekstowe w oknie dialogowym) i zaznacza tekst.</summary>
public static class Focus
{
    public static readonly DependencyProperty OnLoadProperty = DependencyProperty.RegisterAttached(
        "OnLoad", typeof(bool), typeof(Focus), new PropertyMetadata(false, OnChanged));

    public static bool GetOnLoad(DependencyObject o) => (bool)o.GetValue(OnLoadProperty);
    public static void SetOnLoad(DependencyObject o, bool v) => o.SetValue(OnLoadProperty, v);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || e.NewValue is not true) return;
        fe.Loaded += (_, _) => fe.Dispatcher.BeginInvoke(() =>
        {
            fe.Focus();
            if (fe is TextBox tb) tb.SelectAll();
        }, DispatcherPriority.Input);
    }
}
