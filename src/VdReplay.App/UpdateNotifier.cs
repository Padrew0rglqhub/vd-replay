using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using VdReplay.Core.Updates;

namespace VdReplay.App;

/// <summary>Raz na start, w tle: pyta GitHub Releases o najnowsze wydanie; gdy nowsze niż ta wersja — mały zamykalny baner z linkiem. Każdy błąd = cisza.</summary>
internal static class UpdateNotifier
{
    internal static string CurrentVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(UpdateNotifier).Assembly;
        var ver = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? asm.GetName().Version?.ToString() ?? "";
        var plus = ver.IndexOf('+');
        return plus > 0 ? ver[..plus] : ver;
    }

    /// <summary>Wywołać po utworzeniu okna; nie blokuje UI. <paramref name="host"/> = siatka, na której pojawi się baner.</summary>
    internal static void Start(Grid host)
    {
        var current = CurrentVersion();
        _ = Task.Run(async () =>
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("VdReplay");
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                var json = await http.GetStringAsync(UpdateCheck.LatestReleaseUrl).ConfigureAwait(false);   // 404 → wyjątek → cisza
                var rel = UpdateCheck.ParseRelease(json);
                if (rel is null || !UpdateCheck.IsNewer(rel.Value.Tag, current)) return;
                await host.Dispatcher.InvokeAsync(() => Show(host, rel.Value.Tag, rel.Value.Url));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or InvalidOperationException) { }
        });
    }

    private static void Show(Grid host, string tag, string url)
    {
        var text = new TextBlock { Text = "New version " + tag + " is available.  ", VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.FindResource("TextBrush") };
        var link = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand, Foreground = (Brush)Application.Current.FindResource("AccentBrush") };
        link.Inlines.Add(new Underline(new Run("Open release page")));
        var close = new TextBlock { Text = "\u2715", Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand, Foreground = (Brush)Application.Current.FindResource("MutedBrush") };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(text); row.Children.Add(link); row.Children.Add(close);
        var banner = new Border
        {
            Child = row, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 16, 16),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Background = (Brush)Application.Current.FindResource("PanelBrush"), BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
        };
        link.MouseLeftButtonUp += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        };
        close.MouseLeftButtonUp += (_, _) => host.Children.Remove(banner);
        host.Children.Add(banner);
    }
}
