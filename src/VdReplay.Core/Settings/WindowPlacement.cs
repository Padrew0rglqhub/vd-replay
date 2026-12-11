namespace VdReplay.Core.Settings;

public readonly record struct Area(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;

    public double OverlapWidth(Area o) => Math.Max(0, Math.Min(Right, o.Right) - Math.Max(Left, o.Left));
    public double OverlapHeight(Area o) => Math.Max(0, Math.Min(Bottom, o.Bottom) - Math.Max(Top, o.Top));
}

public static class WindowPlacement
{
    private const double MinVisibleWidth = 120;
    private const double MinVisibleHeight = 40;

    /// <summary>
    /// Jeśli okno nie jest wystarczająco widoczne na żadnym z ekranów, zwraca pozycję wyśrodkowaną
    /// na ekranie głównym (rozmiar ograniczony do ekranu). Inaczej zwraca bez zmian.
    /// </summary>
    public static Area EnsureVisible(Area window, IReadOnlyList<Area> screens, Area primary)
    {
        foreach (var s in screens)
            if (window.OverlapWidth(s) >= MinVisibleWidth && window.OverlapHeight(s) >= MinVisibleHeight)
                return window;

        var w = Math.Min(window.Width, primary.Width);
        var h = Math.Min(window.Height, primary.Height);
        return new Area(primary.Left + (primary.Width - w) / 2, primary.Top + (primary.Height - h) / 2, w, h);
    }
}
