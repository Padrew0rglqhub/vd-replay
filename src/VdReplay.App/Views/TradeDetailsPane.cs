using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;

namespace VdReplay.App.Views;

/// <summary>
/// Szczegóły trade'u w dolnym pasku (prawa kolumna): wiersz z danymi całego TRADE (częściowe zamknięcia razem), miniatury zrzutów
/// (klik = podgląd w pełnym rozmiarze) i pole notatki. Notatka zapisuje się sama ~1 s po ostatniej zmianie i przy zamknięciu.
/// Ten sam panel pokazuje notatkę i zrzuty ręczne sesji. Nic się nie dopomina — pole jest puste, dopóki ktoś nie zechce pisać.
/// </summary>
internal sealed class TradeDetailsPane : Border
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    private readonly TextBlock _title = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _sub = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly WrapPanel _thumbs = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _note = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalContentAlignment = VerticalAlignment.Top, FontSize = 12.5, MinHeight = 44,
    };
    private readonly TextBlock _hint = new() { Text = "Note (optional)", FontSize = 12.5, IsHitTestVisible = false, Margin = new Thickness(9, 6, 0, 0) };
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly AiJournalView _journal = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Button _aiBtn;
    private readonly FrameworkElement _noteHost, _thumbsHost;
    private TradingHub? _hub;
    private string? _tradeId;   // null = notatka sesji
    private int _bookVer = -1;
    private bool _loading;

    public TradeDetailsPane()
    {
        Width = 600; Margin = new Thickness(8, 0, 0, 0); Padding = new Thickness(10, 6, 8, 8);
        Background = Res<Brush>("PanelBrush"); BorderBrush = Res<Brush>("LineBrush"); BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(6);
        _title.Foreground = Res<Brush>("TextBrush"); _sub.Foreground = Res<Brush>("TextSoftBrush"); _hint.Foreground = Res<Brush>("MutedBrush");
        // układ: tytuł i dane na górze; niżej notatka (lewa, rośnie z wysokością paska) i miniatury (prawa, przewijane w pionie)
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(272) });

        var head = new DockPanel { LastChildFill = true };
        var close = new Button { Style = Res<Style>("GhostButton"), Width = 24, Height = 22, Focusable = false, ToolTip = "Close details", Content = new Theme.Icon { Data = Res<Geometry>("IconClose"), Width = 14, Height = 14 } };
        close.Click += (_, _) => Close();
        _aiBtn = new Button { Style = Res<Style>("GhostButton"), Width = double.NaN, MinWidth = 72, Height = 22, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 0), Focusable = false, FontSize = 12, ToolTip = "Talk this trade through with your own AI" };
        _aiBtn.Click += (_, _) => SetJournal(!JournalOpen);
        DockPanel.SetDock(close, Dock.Right); head.Children.Add(close);
        DockPanel.SetDock(_aiBtn, Dock.Right); head.Children.Add(_aiBtn);
        head.Children.Add(_title);
        Grid.SetColumnSpan(head, 2); g.Children.Add(head);
        Grid.SetRow(_sub, 1); Grid.SetColumnSpan(_sub, 2); g.Children.Add(_sub);
        var noteHost = new Grid { Margin = new Thickness(0, 6, 8, 0) };
        noteHost.Children.Add(_note); noteHost.Children.Add(_hint);
        Grid.SetRow(noteHost, 2); g.Children.Add(_noteHost = noteHost);
        var thumbs = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _thumbs, Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetRow(thumbs, 2); Grid.SetColumn(thumbs, 1); g.Children.Add(_thumbsHost = thumbs);
        Grid.SetRow(_journal, 2); Grid.SetColumnSpan(_journal, 2); g.Children.Add(_journal);
        _journal.NoteChanged += () => { if (_hub is { } h && _tradeId is { } t) { _loading = true; _note.Text = h.Notebook.NoteOf(t); _loading = false; } };
        Child = g;

        _note.TextChanged += (_, _) =>
        {
            _hint.Visibility = _note.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_loading) return;
            _save.Stop(); _save.Start();
        };
        _note.LostKeyboardFocus += (_, _) => Flush();
        _note.SizeChanged += (_, _) => TopAlign();
        _save.Tick += (_, _) => Flush();
        Unloaded += (_, _) => Flush();
        ZoneWatch.On(this, () => { if (Visibility == Visibility.Visible) Refresh(); });
        Visibility = Visibility.Collapsed;
    }

    /// <summary>Szablon pola tekstowego centruje treść w pionie i chowa pasek — pole notatki: tekst od góry, pasek przewijania gdy trzeba.</summary>
    private void TopAlign()
    {
        if (_note.Template?.FindName("PART_ContentHost", _note) is ScrollViewer sv && sv.VerticalAlignment != VerticalAlignment.Stretch)
        {
            sv.VerticalAlignment = VerticalAlignment.Stretch;
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sv.Margin = new Thickness(2, 4, 2, 4);
        }
    }

    /// <summary>Otwarty: TRADE (tradeId) albo notatka sesji (null).</summary>
    public bool IsOpen => Visibility == Visibility.Visible;
    public string? TradeId => _tradeId;
    public bool ShowsSession => IsOpen && _tradeId is null;
    /// <summary>Zamknięty krzyżykiem.</summary>
    public event Action? ClosedByUser;

    public void ShowTrade(TradingHub hub, string tradeId) => Open(hub, tradeId);
    public void ShowSession(TradingHub hub) => Open(hub, null);

    private void Open(TradingHub hub, string? tradeId)
    {
        Flush();
        _hub = hub; _tradeId = tradeId; _bookVer = -1;
        Visibility = Visibility.Visible;
        _loading = true;
        _note.Text = tradeId is null ? hub.Notebook.SessionNote : hub.Notebook.NoteOf(tradeId);
        _loading = false;
        _hint.Text = tradeId is null ? "Session note (optional)" : "Note (optional)";
        _aiBtn.Visibility = tradeId is null ? Visibility.Collapsed : Visibility.Visible;
        SetJournal(JournalOpen && tradeId is not null);
        Refresh();
    }

    /// <summary>Zakładka AI journal zamiast notatki i miniatur (zostaje włączona przy przechodzeniu między trade'ami).</summary>
    public bool JournalOpen { get; private set; }

    public void SetJournal(bool on)
    {
        if (on) Flush();
        JournalOpen = on && _tradeId is not null;
        _journal.Visibility = JournalOpen ? Visibility.Visible : Visibility.Collapsed;
        _noteHost.Visibility = _thumbsHost.Visibility = JournalOpen ? Visibility.Collapsed : Visibility.Visible;
        _aiBtn.Content = JournalOpen ? VdReplay.App.Theme.Icon.WithText("IconChevronLeft", "Note", 14, 12) : "AI journal";
        Width = JournalOpen ? 720 : 600;
        if (!JournalOpen && _hub is { } h && _tradeId is { } t) { _loading = true; _note.Text = h.Notebook.NoteOf(t); _loading = false; }
        if (JournalOpen && _hub is { } hub && _tradeId is { } tid) _journal.Show(hub, tid);
    }

    internal AiJournalView Journal => _journal;

    public void Close()
    {
        Flush();
        Visibility = Visibility.Collapsed;
        _tradeId = null; _hub = null;
        ClosedByUser?.Invoke();
    }

    /// <summary>Po zmianie stanu brokera / zrzutów: dane i miniatury (pole notatki zostaje); trade, którego już nie ma, zamyka panel.</summary>
    public void Refresh()
    {
        if (!IsOpen || _hub is not { Broker: { } b } hub) { if (IsOpen) Close(); return; }
        if (_tradeId is { } id && !TradeNotebook.TradeExists(b, id)) { _save.Stop(); Visibility = Visibility.Collapsed; _tradeId = null; _hub = null; ClosedByUser?.Invoke(); return; }
        if (_tradeId is { } tid) Describe(b, tid);
        else { _title.Text = "Session notes"; _sub.Text = "Manual screenshots taken without an open position"; }
        if (_bookVer == hub.Notebook.Version) return;
        _bookVer = hub.Notebook.Version;
        BuildThumbs(hub);
    }

    private void Describe(SimBroker b, string tid)
    {
        var rows = b.History.Where(h => h.TradeId == tid).ToList();
        var open = b.Trades.FirstOrDefault(t => t.Id == tid);
        var first = rows.FirstOrDefault();
        var sym = first?.Symbol ?? open?.Symbol ?? "";
        var side = (first?.Side ?? open?.Side ?? 1) == 1 ? "Long" : "Short";
        var qty = rows.Sum(r => r.Qty) + (open?.Qty ?? 0);
        var spec = b.Spec(sym);
        var entry = first?.Entry ?? open?.Entry ?? 0;
        var entryUs = first?.EntryUs ?? open?.EntryUs ?? 0;
        _title.Text = $"{sym} {side} {qty.ToString(Inv)} @ {Sizing.FormatPrice(spec, entry)} · {Time(entryUs)}";
        var pnl = rows.Sum(r => r.Pnl);
        var r = rows.All(x => x.R is not null) && rows.Count > 0 ? rows.Sum(x => x.R!.Value) : (double?)null;
        var exits = rows.Count == 0 ? "open" : rows.Count == 1 ? $"exit {Sizing.FormatPrice(spec, rows[0].Exit)} {rows[0].Reason.ToString().ToUpperInvariant()} · {Time(rows[0].ExitUs)}"
            : $"{rows.Count} exits · last {Time(rows[^1].ExitUs)}";
        _sub.Text = $"{exits} · {Signed(pnl)}{(r is { } rv ? " · " + rv.ToString("+0.00;-0.00;0.00", Inv) + " R" : "")}{(open is not null && rows.Count > 0 ? " · still open " + open.Qty.ToString(Inv) : "")}";
        _sub.Foreground = Res<Brush>(rows.Count == 0 || pnl == 0 ? "TextSoftBrush" : pnl > 0 ? "AccentBrush" : "DangerBrush");
    }

    private void BuildThumbs(TradingHub hub)
    {
        _thumbs.Children.Clear();
        var shots = (_tradeId is { } t ? hub.Notebook.ShotsOf(t) : hub.Notebook.SessionShots()).ToList();
        if (shots.Count == 0 || hub.SessionDir is not { } dir)
        {
            _thumbs.Children.Add(new TextBlock { Text = "No screenshots", FontSize = 11.5, Foreground = Res<Brush>("MutedBrush"), Margin = new Thickness(0, 4, 0, 4) });
            return;
        }
        var paths = shots.Select(s => TradeNotebook.FullPath(dir, s)).ToList();
        var captions = shots.Select(Caption).ToList();
        for (var i = 0; i < shots.Count; i++)
        {
            var idx = i;
            var img = new Image { Width = 108, Height = 61, Stretch = Stretch.Uniform, Source = LoadImage(paths[i], 122) };
            var label = new TextBlock { Text = captions[i], FontSize = 10.5, Foreground = Res<Brush>("TextSoftBrush"), Margin = new Thickness(0, 2, 0, 0) };
            var stack = new StackPanel(); stack.Children.Add(img); stack.Children.Add(label);
            var cell = new Border
            {
                Child = stack, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(3), CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand,
                BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(1), Background = Res<Brush>("InsetBrush"), ToolTip = "Open full size",
            };
            cell.MouseEnter += (_, _) => cell.BorderBrush = Res<Brush>("AccentBrush");
            cell.MouseLeave += (_, _) => cell.BorderBrush = Res<Brush>("LineStrongBrush");
            cell.MouseLeftButtonUp += (_, _) => ShotPreview.Show(this, paths, captions, idx);
            _thumbs.Children.Add(cell);
        }
    }

    internal static string Caption(ShotRecord s) =>
        $"{s.Kind}{(s.Window > 0 ? " · w" + (s.Window + 1).ToString(Inv) : "")} · {PlTime.ToLocal(s.Us).ToString("HH:mm:ss", Inv)}";

    /// <summary>Obraz z pliku bez blokowania pliku (cofnięcie może go usunąć); null = brak / jeszcze się zapisuje.</summary>
    internal static BitmapSource? LoadImage(string path, int decodeHeight = 0)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeHeight > 0) bi.DecodePixelHeight = decodeHeight;
            bi.StreamSource = fs;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>Zapis notatki (po pauzie w pisaniu, utracie fokusu, zmianie trade'u i zamknięciu).</summary>
    public void Flush()
    {
        _save.Stop();
        if (_hub is not { } hub || !IsOpen) return;
        if (_tradeId is { } id) { if (TradeNotebook.TradeExists(hub.Broker!, id)) hub.SetNote(id, _note.Text); }
        else hub.SetSessionNote(_note.Text);
        hub.SaveNotes();
    }

    /// <summary>Zrzuty: wpisz tekst notatki tak, jakby pisał użytkownik.</summary>
    internal void TypeForSnapshot(string text) { _note.Text = text; Flush(); }

    private static string Time(long us) => VdReplay.Core.Replay.BlindDates.Format(PlTime.ToLocal(us), "dd.MM HH:mm:ss");
    private static string Signed(double v) => (v < 0 ? "-$" : v > 0 ? "+$" : "$") + Math.Abs(v).ToString("#,0.00", Inv);
}
