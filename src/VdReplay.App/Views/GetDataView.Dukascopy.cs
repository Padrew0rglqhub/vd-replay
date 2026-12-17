using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.Core.Data;

namespace VdReplay.App.Views;

/// <summary>Get data → Dukascopy: symbol, zakres dat, pobieranie w tle z postępem, Stop, wznowienie (gotowe dni się nie pobierają).</summary>
internal sealed partial class GetDataView
{
    private string _dkSym = "XAUUSD";
    private string _dkFrom = "", _dkTo = "";
    private readonly TextBlock _dkStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0), LineHeight = 16 };
    private readonly ProgressBar _dkBar = new() { Height = 4, Margin = new Thickness(0, 8, 0, 0), Maximum = 1 };
    private Button? _dkGo, _dkStop;

    partial void BuildDukascopy()
    {
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        _dkTo = yesterday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _dkFrom = yesterday.AddDays(-6).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (Dukascopy.Find(FocusSymbol) is { } f) _dkSym = f.Name;

        _k.Section("Free data — Dukascopy");
        _k.Note("Tick quotes (bid/ask) for CFDs, FX and metals from the free Dukascopy feed, saved as one file per UTC day. "
            + "Quotes have no buy/sell side: footprint, delta, CVD and power trades stay off for these instruments. "
            + "About 1–4 MB per day and symbol. Days already downloaded are skipped, so Download also resumes a stopped download. "
            + "A long range can take a while (the free server is slow and sometimes busy) — you can close this window and keep working; the download continues in the background. "
            + "To add new days later, press Update next to the instrument above.");
        _k.Row("Symbol", _k.Dropdown(Dukascopy.Symbols.Select(s => (s.Name, $"{s.Name} — {s.Description}")), () => _dkSym, v => _dkSym = v, 280));
        _k.Row("From (UTC day)", _k.TextField(() => _dkFrom, v => _dkFrom = v.Trim(), 100, 10));
        _k.Row("To (UTC day)", _k.TextField(() => _dkTo, v => _dkTo = v.Trim(), 100, 10));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        _dkGo = _k.ActionButton("Download", () => _ = StartDukaAsync());
        _dkGo.Style = Res<Style>("PrimaryButton"); _dkGo.MinHeight = 28; _dkGo.Padding = new Thickness(14, 3, 14, 3);
        _dkStop = _k.ActionButton("Stop", DukaJob.Cancel);
        buttons.Children.Add(_dkGo); buttons.Children.Add(_dkStop);
        _k.Add(buttons);
        _dkBar.Foreground = Res<Brush>("AccentBrush"); _dkBar.Background = Res<Brush>("InsetBrush"); _dkBar.BorderThickness = new Thickness(0);
        _k.Add(_dkBar);
        _k.Add(_dkStatus);
        SyncDuka();
        Loaded += (_, _) => DukaJob.Changed += SyncDuka;
    }

    partial void OnUnloaded() { DukaJob.Changed -= SyncDuka; DemoJob.Changed -= SyncDemo; }

    /// <summary>Stan pobierania → przyciski, pasek postępu, tekst (błędy na czerwono).</summary>
    internal void SyncDuka()
    {
        if (_dkGo is null || _dkStop is null) return;
        _dkGo.IsEnabled = !DukaJob.Running;
        _dkStop.IsEnabled = DukaJob.Running;
        _dkBar.Visibility = DukaJob.Running || DukaJob.Last is not null ? Visibility.Visible : Visibility.Collapsed;
        _dkBar.Value = DukaJob.Progress;
        _dkStatus.Text = DukaJob.Status;
        _dkStatus.Foreground = Res<Brush>(DukaJob.Last is { Errors.Count: > 0 } ? "DangerBrush" : "TextSoftBrush");
    }

    private async Task StartDukaAsync()
    {
        if (!DateOnly.TryParseExact(_dkFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
            || !DateOnly.TryParseExact(_dkTo, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to))
        { ShowDukaError("Dates must be YYYY-MM-DD."); return; }
        var err = await DukaJob.StartAsync(Dukascopy.Find(_dkSym)!, from, to);
        if (err is not null) ShowDukaError(err);
    }

    private void ShowDukaError(string text) { _dkStatus.Text = text; _dkStatus.Foreground = Res<Brush>("DangerBrush"); }

    /// <summary>Zrzuty: wybór symbolu i zakresu bez klikania.</summary>
    internal void SetDuka(string sym, DateOnly from, DateOnly to)
    {
        _dkSym = sym; _dkFrom = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); _dkTo = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _k.Refresh(); SyncDuka();
    }
}
