using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VdReplay.App.Views;

/// <summary>Get data → dane pokazowe z agresorem (BTCUSDT, ostatni pełny tydzień): przycisk, postęp, Stop.</summary>
internal sealed partial class GetDataView
{
    private readonly TextBlock _dmStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0), LineHeight = 16 };
    private readonly ProgressBar _dmBar = new() { Height = 4, Margin = new Thickness(0, 8, 0, 0), Maximum = 1 };
    private Button? _dmGo, _dmStop;

    partial void BuildDemo()
    {
        _k.Section("Demo data with buy/sell side — BTCUSDT");
        _k.Note("One week of real BTC/USDT trades (the last full Monday–Sunday) from the public Binance data archive, with the side of the aggressor, "
            + "so footprint, delta and CVD work. About 75 MB on disk, 10 million trades, about a minute to download. "
            + "Pressing the button downloads one day at a time and converts it; days already there are skipped. 1 lot = 0.001 BTC, so a 1000V chart closes every 1 BTC.");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        _dmGo = _k.ActionButton("Load demo data (BTCUSDT, 1 week)", () => _ = StartDemoAsync());
        _dmGo.Style = Res<Style>("PrimaryButton"); _dmGo.MinHeight = 28; _dmGo.Padding = new Thickness(14, 3, 14, 3);
        _dmStop = _k.ActionButton("Stop", DemoJob.Cancel);
        buttons.Children.Add(_dmGo); buttons.Children.Add(_dmStop);
        _k.Add(buttons);
        _dmBar.Foreground = Res<Brush>("AccentBrush"); _dmBar.Background = Res<Brush>("InsetBrush"); _dmBar.BorderThickness = new Thickness(0);
        _k.Add(_dmBar);
        _k.Add(_dmStatus);
        SyncDemo();
        Loaded += (_, _) => DemoJob.Changed += SyncDemo;
    }

    private void SyncDemo()
    {
        if (_dmGo is null || _dmStop is null) return;
        _dmGo.IsEnabled = !DemoJob.Running;
        _dmStop.IsEnabled = DemoJob.Running;
        _dmBar.Visibility = DemoJob.Running || DemoJob.Last is not null ? Visibility.Visible : Visibility.Collapsed;
        _dmBar.Value = DemoJob.Progress;
        _dmStatus.Text = DemoJob.Status;
        _dmStatus.Foreground = Res<Brush>(DemoJob.Last is { Errors.Count: > 0 } ? "DangerBrush" : "TextSoftBrush");
    }

    private async Task StartDemoAsync()
    {
        var err = await DemoJob.StartAsync();
        if (err is not null) { _dmStatus.Text = err; _dmStatus.Foreground = Res<Brush>("DangerBrush"); }
    }
}
