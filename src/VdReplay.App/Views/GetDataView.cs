using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.App.Views;

/// <summary>
/// Okno „Get data” (e7f): lista instrumentów z liczbą dni danych, darmowe dane Dukascopy (pobieranie tylko po kliknięciu) i import własnego pliku CSV/parquet.
/// Instrumenty usera = pliki <c>&lt;data&gt;/instruments/*.json</c>; format opisany w <c>docs/DATA-FORMAT.md</c>.
/// </summary>
internal sealed partial class GetDataView : Border
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);
    private readonly StackPanel _host = new() { Margin = new Thickness(20, 14, 20, 20) };
    private readonly StackPanel _list = new();
    private readonly SettingsKit _k;

    /// <summary>Instrument, przy którym otwarto okno (wykres bez danych) — podpowiedź w imporcie.</summary>
    public string? FocusSymbol { get; }

    public GetDataView(string? focus = null)
    {
        FocusSymbol = focus;
        if (DataHub.DataDir.Length > 0) DataHub.Reload();   // pliki JSON dodane ręcznie widać od razu
        _k = new SettingsKit(_host, () => { });
        Background = Res<Brush>("BackBrush");
        TextBlock.SetForeground(this, Res<Brush>("TextBrush"));
        TextBlock.SetFontFamily(this, Res<FontFamily>("UiFont"));
        TextBlock.SetFontSize(this, 12.5);
        Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _host };
        Build();
        Loaded += (_, _) => DataHub.Changed += OnDataChanged;
        Unloaded += (_, _) => { DataHub.Changed -= OnDataChanged; OnUnloaded(); };
    }

    private void OnDataChanged() => FillList();

    private void Build()
    {
        _k.Building = true;
        _k.Reset();
        _k.Title("Get data", "Market data for the replay. Everything stays on this computer; nothing is downloaded unless you press Download.");
        _k.Section("Instruments");
        _k.Add(_list);
        FillList();
        BuildDemo();
        BuildDukascopy();
        BuildImport();
        _k.Section("Your own data format");
        _k.Note("Tick files: one parquet file per UTC day in <data>/tiki/<NAME>/YYYY-MM-DD.parquet, plus <data>/instruments/<NAME>.json. "
            + "The full description (columns, time, sessions, a Python example) is in docs/DATA-FORMAT.md. An AI connected over MCP can add data with vdr_instrument_add and vdr_data_import.");
        _k.Building = false;
    }

    partial void BuildDemo();
    partial void BuildDukascopy();
    partial void BuildImport();
    partial void OnUnloaded();

    /// <summary>Wiersze instrumentów: nazwa, rodzaj danych, dni z plikami (pierwszy–ostatni).</summary>
    internal void FillList()
    {
        _list.Children.Clear();
        var any = false;
        foreach (var inst in Instrument.All)
        {
            var (days, first, last) = DataHub.DaysOf(inst);
            if (days == 0 && !inst.IsUser) continue;
            any |= days > 0;
            var kind = inst.HasTradeData ? "trades" : "quotes";
            var src = inst.IsUser ? (inst.Description ?? "your instrument") : TickImport.BuiltinWritable(DataHub.DataDir, DataHub.ArchiveRoot) ? "built-in" : "built-in (CME archive)";
            var range = days == 0 ? "no files yet" : $"{days} day file{(days == 1 ? "" : "s")} · {first} → {last}";
            _list.Children.Add(Line(inst.UiName, $"{src} · {kind}", range, UpdateButton(inst, last), inst.IsUser ? RemoveButton(inst) : null));
        }
        if (!any) _list.Children.Insert(0, Hint("No market data yet. Download free data below or import your own tick file."));
        foreach (var e in DataHub.LoadErrors) _list.Children.Add(Hint("Instrument file skipped — " + e, "DangerBrush"));
    }

    /// <summary>„Update” przy instrumencie: Dukascopy = pobierz od dnia po ostatnim do wczoraj; reszta (CME / własne pliki) = wybierz folder z plikami,
    /// gotowe dni są pomijane bez czytania, dochodzą tylko nowe.</summary>
    private Button? UpdateButton(Instrument inst, string? last)
    {
        if (last is null) return null;
        var b = new Button { Content = "Update", MinHeight = 24, Padding = new Thickness(10, 1, 10, 1), Margin = new Thickness(10, 0, 0, 0) };
        if (Dukascopy.Find(inst.UiName) is { } sym && !inst.HasTradeData)
        {
            b.ToolTip = "Download the days after " + last + " up to yesterday (UTC). Can take a while — you can keep working.";
            b.Click += (_, _) =>
            {
                var from = DateOnly.ParseExact(last, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddDays(1);
                var to = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
                if (from > to) { ShowDukaError($"{inst.UiName} is already up to date (last day {last})."); return; }
                SetDuka(sym.Name, from, to);
                _ = StartDukaAsync();
            };
        }
        else
        {
            b.ToolTip = "Pick the folder with your tick files — only days newer than what you have are added (existing days are skipped).";
            b.Click += (_, _) => PickImportFolder(inst.UiName);
        }
        return b;
    }

    /// <summary>„Remove” przy instrumencie usera: JSON + pliki dnia do Kosza Windows (po potwierdzeniu); wbudowanych nie usuwamy.</summary>
    private Button RemoveButton(Instrument inst)
    {
        var b = new Button { Content = "Remove", MinHeight = 24, Padding = new Thickness(10, 1, 10, 1), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Move this instrument and its data files to the Recycle Bin" };
        b.Click += (_, _) =>
        {
            if (MessageBox.Show(Window.GetWindow(this), $"Remove {inst.UiName} and its data files? They go to the Recycle Bin, so you can restore them.", "Remove instrument",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            try
            {
                const Microsoft.VisualBasic.FileIO.UIOption ui = Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs;
                const Microsoft.VisualBasic.FileIO.RecycleOption bin = Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
                var dir = inst.TickDir(DataHub.DataDir);
                if (Directory.Exists(dir)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir, ui, bin);
                var json = Path.Combine(DataHub.DataDir, "instruments", inst.UiName + ".json");
                if (File.Exists(json)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(json, ui, bin);
                CrashLog.Info($"instrument removed: {inst.UiName}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            { MessageBox.Show(Window.GetWindow(this), ex.Message, "Remove instrument", MessageBoxButton.OK, MessageBoxImage.Error); }
            DataHub.DataAdded(inst.UiName);
            FillList();
        };
        return b;
    }

    private static Grid Line(string name, string what, string range, Button? action = null, Button? remove = null)
    {
        var g = new Grid { MinHeight = 28 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (action is not null) { Grid.SetColumn(action, 3); g.Children.Add(action); }
        if (remove is not null) { Grid.SetColumn(remove, 4); g.Children.Add(remove); }
        var a = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var b = new TextBlock { Text = what, Foreground = Res<Brush>("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var c = new TextBlock { Text = range, Foreground = Res<Brush>("TextSoftBrush"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(b, 1); Grid.SetColumn(c, 2);
        g.Children.Add(a); g.Children.Add(b); g.Children.Add(c);
        return g;
    }

    private static TextBlock Hint(string text, string brush = "MutedBrush") =>
        new() { Text = text, Foreground = Res<Brush>(brush), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
}

/// <summary>Okno „Get data” (jedno na raz, bez paska systemowego — jak zębatka AI).</summary>
public sealed class GetDataWindow : Window
{
    private static GetDataWindow? _current;

    public static void Open(Window? owner, string? focus = null)
    {
        if (_current is { IsLoaded: true } w) { w.Activate(); return; }
        _current = new GetDataWindow(focus) { Owner = owner };
        _current.Closed += (_, _) => _current = null;
        _current.Show();
    }

    private GetDataWindow(string? focus)
    {
        Width = 760; Height = 800; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 600; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "Get data";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        Content = AiSettingsWindow.Frame(new GetDataView(focus), "Get data", Close, DragMove);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };
    }
}
