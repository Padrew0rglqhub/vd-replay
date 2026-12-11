using System.Windows;

namespace VdReplay.App.Theme;

/// <summary>Wymuszenie wyglądu „hover” (do galerii kontrolek w trybie zrzutów).</summary>
public static class Sim
{
    public static readonly DependencyProperty ForceHoverProperty = DependencyProperty.RegisterAttached(
        "ForceHover", typeof(bool), typeof(Sim), new PropertyMetadata(false));

    public static bool GetForceHover(DependencyObject o) => (bool)o.GetValue(ForceHoverProperty);
    public static void SetForceHover(DependencyObject o, bool v) => o.SetValue(ForceHoverProperty, v);
}
