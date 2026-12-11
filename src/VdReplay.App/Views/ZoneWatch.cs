using System.Windows;
using VdReplay.Core.Charting;

namespace VdReplay.App.Views;

/// <summary>
/// Zmiana strefy wykresu (zębatka „Chart time zone”) na żywo: widok podpięty przez <see cref="On"/> odświeża się, póki jest załadowany
/// (karta przeniesiona do odpiętego okna podpina się na nowo przy Loaded).
/// </summary>
internal static class ZoneWatch
{
    public static void On(FrameworkElement el, Action refresh)
    {
        void Handler() => el.Dispatcher.BeginInvoke(refresh);
        el.Loaded += (_, _) => { MarketTime.DisplayChanged -= Handler; MarketTime.DisplayChanged += Handler; };
        el.Unloaded += (_, _) => MarketTime.DisplayChanged -= Handler;
        if (el.IsLoaded) MarketTime.DisplayChanged += Handler;
    }
}
