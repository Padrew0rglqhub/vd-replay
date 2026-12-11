using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.Ai;

namespace VdReplay.App.Views;

/// <summary>
/// Treść okna zębatka AI: darmowy asystent (wyłącznik, informacja o prywatności, adres serwisu), własne AI usera (API w formacie OpenAI z presetami,
/// Anthropic, programy CLI z wykrywaniem w PATH, własna komenda), testy połączenia i lista modeli, sekcja AI journal (część C).
/// </summary>
internal sealed partial class AiSettingsView : Border
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);
    private readonly AiService _ai;
    private readonly StackPanel _host = new() { Margin = new Thickness(20, 14, 20, 20) };
    private readonly SettingsKit _k;
    private AiSettings S => _ai.Settings;
    private CancellationTokenSource? _test;

    /// <summary>Wynik wykrycia programów w PATH (null = brak); podmieniane w zrzutach.</summary>
    internal static Func<string, string?> Find { get; set; } = exe => CliDetect.Find(exe);

    public AiSettingsView(AiService ai)
    {
        _ai = ai;
        _k = new SettingsKit(_host, () => _ai.Touch());
        Background = Res<Brush>("BackBrush");
        TextBlock.SetForeground(this, Res<Brush>("TextBrush"));
        TextBlock.SetFontFamily(this, Res<FontFamily>("UiFont"));
        TextBlock.SetFontSize(this, 12.5);
        Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _host };
        Build();
    }

    private void Build()
    {
        _k.Building = true;
        _k.Reset();
        _k.Title("AI", "Free assistant for chart questions, and an AI journal for people who connect their own AI.");

        // ── darmowy asystent ──
        _k.Section("Free assistant");
        _k.SwitchRow("Assistant enabled", () => S.AssistantOn, v => S.AssistantOn = v);
        _k.Add(Text("The free assistant sends your questions and chart data to an external service (Pollinations). Do not type personal data.", "TextSoftBrush", 11.5, new Thickness(0, 2, 0, 6)));
        var useOwn = _k.Segment(("Free", () => !S.AssistantUsesOwn, () => S.AssistantUsesOwn = false), ("My AI", () => S.AssistantUsesOwn, () => S.AssistantUsesOwn = true));
        var useRow = _k.Row("Assistant answers with", useOwn);
        _k.OnRefresh(() => { useRow.IsEnabled = S.HasOwn && S.AssistantOn; if (!S.HasOwn) S.AssistantUsesOwn = false; });
        _k.Row("Free service address", Field(() => S.FreeUrl, v => S.FreeUrl = string.IsNullOrWhiteSpace(v) ? FreeAiProvider.DefaultUrl : v.Trim(), 300));
        _k.Row("Free model", Field(() => S.FreeModel, v => S.FreeModel = string.IsNullOrWhiteSpace(v) ? FreeAiProvider.DefaultModel : v.Trim(), 140));

        // ── własne AI ──
        _k.Section("Your own AI");
        _k.Add(Text("Needed for the AI journal. Conversations go to your account with your provider — you pay for them there.", "MutedBrush", 11.5, new Thickness(0, 0, 0, 6)));
        _k.Row("Provider", _k.Segment(
            ("None", () => S.OwnKind == OwnKind.None, () => S.OwnKind = OwnKind.None),
            ("API (OpenAI format)", () => S.OwnKind == OwnKind.OpenAi, () => S.OwnKind = OwnKind.OpenAi),
            ("Anthropic", () => S.OwnKind == OwnKind.Anthropic, () => S.OwnKind = OwnKind.Anthropic),
            ("Program (CLI)", () => S.OwnKind == OwnKind.Cli, () => S.OwnKind = OwnKind.Cli)));

        var api = Sub(() => S.OwnKind == OwnKind.OpenAi, () =>
        {
            _k.Row("Preset", _k.Dropdown(ApiPresets.All.Select(p => (p.Id, p.Name)), () => S.ApiPreset, id =>
            {
                S.ApiPreset = id;
                if (ApiPresets.Get(id) is { } p && id != ApiPresets.CustomId) { S.BaseUrl = p.BaseUrl; S.Model = p.Model; }
            }, 200));
            _k.Row("Address", Field(() => S.BaseUrl, v => S.BaseUrl = v.Trim(), 300));
            _k.Row("API key", KeyBox(() => S.KeyProtected is not null, v => S.Key = v));
            ModelRow(() => S.Model, v => S.Model = v);
            TestRow();
        });
        var ant = Sub(() => S.OwnKind == OwnKind.Anthropic, () =>
        {
            _k.Row("Address", Text(AnthropicProvider.DefaultBase + "/messages", "MutedBrush", 12));
            _k.Row("API key", KeyBox(() => S.AnthropicKeyProtected is not null, v => S.AnthropicKey = v));
            ModelRow(() => S.AnthropicModel, v => S.AnthropicModel = v);
            TestRow();
        });
        var cli = Sub(() => S.OwnKind == OwnKind.Cli, () =>
        {
            _k.Add(Text("A program installed on this computer answers as a chat — agent tools are switched off where the program allows it. It runs without a console window, in the session folder.", "MutedBrush", 11.5, new Thickness(0, 0, 0, 6)));
            foreach (var p in CliPresets.All) _k.Add(CliRow(p));
            _k.Add(CliRow(null));
            _k.Row("Custom command", Field(() => S.CustomCommand, v => S.CustomCommand = v, 300, "e.g. mytool --ask {prompt}  (without {prompt}: stdin)"));
            _k.Row("Model (optional)", Field(() => S.CliModel, v => S.CliModel = v.Trim(), 160));
            TestRow();
        });
        _ = api; _ = ant; _ = cli;

        BuildJournal();
        BuildMcpPart();
        _k.Building = false;
        _k.Refresh();
    }

    /// <summary>Podsekcja widoczna, gdy warunek spełniony (przełączanie dostawcy bez przebudowy okna).</summary>
    private StackPanel Sub(Func<bool> visible, Action body)
    {
        var p = new StackPanel();
        _k.Add(p);
        _k.Into(p, body);
        _k.OnRefresh(() => p.Visibility = visible() ? Visibility.Visible : Visibility.Collapsed);
        return p;
    }

    private static TextBlock Text(string t, string brush, double size, Thickness? m = null) =>
        new() { Text = t, Foreground = Res<Brush>(brush), FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = m ?? new Thickness(0), LineHeight = size + 4.5 };

    private TextBox Field(Func<string> get, Action<string> set, double width, string? tip = null)
    {
        var tb = _k.TextField(get, set, width, 2000);
        if (tip is not null) tb.ToolTip = tip;
        return tb;
    }

    /// <summary>Pole klucza: nigdy nie pokazuje zapisanego klucza; wpisany zapisuje się zaszyfrowany (DPAPI) po Enter / utracie fokusu.</summary>
    private StackPanel KeyBox(Func<bool> has, Action<string?> set)
    {
        var pb = new PasswordBox
        {
            Width = 236, MinHeight = 26, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 2, 6, 2),
            Background = Res<Brush>("InsetBrush"), Foreground = Res<Brush>("TextBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), CaretBrush = Res<Brush>("TextBrush"),
            ToolTip = "Paste the key and press Enter — it is stored encrypted for your Windows user only",
        };
        var state = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var clear = new Button { Content = "×", MinHeight = 26, MinWidth = 26, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(4, 0, 0, 0), ToolTip = "Forget the saved key" };
        void Sync() { var h = has(); state.Text = h ? "saved (encrypted)" : "not set"; state.Foreground = Res<Brush>(h ? "AccentBrush" : "MutedBrush"); clear.IsEnabled = h; }
        void Commit() { if (pb.Password.Length == 0) return; set(pb.Password.Trim()); pb.Clear(); _k.Changed(); Sync(); }
        pb.LostFocus += (_, _) => Commit();
        pb.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        clear.Click += (_, _) => { set(null); _k.Changed(); Sync(); };
        _k.OnRefresh(Sync);
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(state); p.Children.Add(pb); p.Children.Add(clear);
        return p;
    }

    private void ModelRow(Func<string> get, Action<string> set)
    {
        var box = Field(get, set, 200);
        var pick = new ComboBox { Width = 0, Visibility = Visibility.Collapsed };
        var load = new Button { Content = "Load models", MinHeight = 26, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Ask the server for its model list (/models)" };
        load.Click += async (_, _) =>
        {
            SetStatus("Loading models…", "MutedBrush");
            try
            {
                var list = _ai.Own() switch
                {
                    OpenAiCompatProvider o => await o.ListModelsAsync(),
                    AnthropicProvider a => await a.ListModelsAsync(),
                    _ => throw new AiException(AiErrorKind.Config, "Fill in the address and the key first."),
                };
                if (list.Count == 0) { SetStatus("The server returned no models.", "MutedBrush"); return; }
                pick.Items.Clear();
                foreach (var m in list) pick.Items.Add(m);
                pick.Width = 200; pick.Visibility = Visibility.Visible; box.Visibility = Visibility.Collapsed;
                pick.SelectedItem = list.Contains(get()) ? get() : null;
                SetStatus($"{list.Count} models — pick one.", "AccentBrush");
            }
            catch (AiException ex) { SetStatus(ex.Message, "DangerBrush"); }
        };
        pick.SelectionChanged += (_, _) => { if (pick.SelectedItem is string m) { set(m); box.Text = m; _k.Changed(); } };
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(box); p.Children.Add(pick); p.Children.Add(load);
        _k.Row("Model", p);
    }

    private readonly List<TextBlock> _status = [];
    private void SetStatus(string text, string brush) { foreach (var s in _status) { s.Text = text; s.Foreground = Res<Brush>(brush); } }

    private void TestRow()
    {
        var status = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), MaxWidth = 420 };
        _status.Add(status);
        var btn = new Button { Content = "Test connection", MinHeight = 28, Padding = new Thickness(12, 3, 12, 3) };
        btn.Click += async (_, _) => await TestAsync();
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        p.Children.Add(btn); p.Children.Add(status);
        _k.Add(p);
    }

    /// <summary>API: krótkie pytanie „odpowiedz OK”. CLI: tylko wykrycie programu i <c>--version</c> (bez wysyłania promptu).</summary>
    private async Task TestAsync()
    {
        _test?.Cancel();
        var cts = _test = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        SetStatus("Testing…", "MutedBrush");
        try
        {
            if (S.OwnKind == OwnKind.Cli)
            {
                var preset = S.CliPreset == CliPresets.CustomId ? CliPresets.Custom(S.CustomCommand) : CliPresets.Get(S.CliPreset)!;
                var exe = Find(preset.Exe) ?? throw new AiException(AiErrorKind.MissingProgram, $"“{preset.Exe}” was not found in PATH.");
                var sb = new System.Text.StringBuilder();
                await foreach (var s in new ProcessCliRunner().RunAsync(exe, ["--version"], null, _ai.DataDir, cts.Token)) sb.Append(s);
                SetStatus($"Found: {exe} · {sb.ToString().Trim().Split('\n')[0]}", "AccentBrush");
                return;
            }
            var p = _ai.Own() ?? throw new AiException(AiErrorKind.Config, "Fill in the address, the key and the model first.");
            var answer = await p.CompleteAsync(new AiRequest { MaxTokens = 20, Messages = [AiMessage.User("Reply with the single word OK.")] }, cts.Token);
            SetStatus("Connected · answer: " + (answer.Trim().Length == 0 ? "(empty)" : answer.Trim()[..Math.Min(40, answer.Trim().Length)]), "AccentBrush");
        }
        catch (AiException ex) { SetStatus(ex.Message, "DangerBrush"); }
        catch (OperationCanceledException) { SetStatus("No answer in 45 s.", "DangerBrush"); }
    }

    /// <summary>Wiersz programu CLI: wybór, nazwa, wykryta ścieżka (szary, gdy brak w PATH), znacznik „unverified”, opis. null = własna komenda.</summary>
    private Border CliRow(CliPreset? p)
    {
        var id = p?.Id ?? CliPresets.CustomId;
        var path = p is null ? null : Find(p.Exe);
        var name = new TextBlock { Text = p?.Name ?? "Custom command", FontWeight = FontWeights.SemiBold, FontSize = 12.5 };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(name);
        if (p is { Verified: false }) head.Children.Add(Badge("unverified", "PocBrush"));
        if (p is { ReadsImages: true }) head.Children.Add(Badge("reads screenshots", "AccentBrush"));
        if (p is not null) head.Children.Add(Badge(path is null ? "not found in PATH" : "found", path is null ? "MutedBrush" : "AccentBrush"));
        var body = new StackPanel();
        body.Children.Add(head);
        var sub = p is null ? "Your own program; {prompt} = the conversation as an argument, otherwise it goes through stdin."
            : $"{p.Exe} {string.Join(' ', p.Args.Where(a => !a.StartsWith('{')).Select(a => a.Length == 0 ? "\"\"" : a.Contains(' ') ? "\"" + a + "\"" : a))}";
        body.Children.Add(Text(sub, "MutedBrush", 11, new Thickness(0, 2, 0, 0)));
        if (p is not null) body.Children.Add(Text(p.Note, "TextSoftBrush", 11, new Thickness(0, 1, 0, 0)));
        var b = new Border
        {
            Child = body, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 4), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
            Opacity = p is not null && path is null ? 0.55 : 1,
        };
        _k.OnRefresh(() =>
        {
            var sel = S.CliPreset == id;
            b.BorderBrush = Res<Brush>(sel ? "AccentBrush" : "LineBrush");
            b.Background = Res<Brush>(sel ? "InsetBrush" : "PanelBrush");
        });
        b.MouseLeftButtonUp += (_, _) => { S.CliPreset = id; _k.Changed(); };
        return b;
    }

    private static Border Badge(string text, string brush) => new()
    {
        Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(6, 0, 6, 1), CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1),
        BorderBrush = Res<Brush>(brush), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = Res<Brush>(brush) },
    };

    partial void BuildJournalPart();
    partial void BuildMcpPart();
    private void BuildJournal() => BuildJournalPart();

    /// <summary>Otwiera plik w domyślnym programie (Notatnik itp.).</summary>
    internal static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { CrashLog.Write("Open file", ex); }
    }
}

/// <summary>Okno zębatka AI (jedno na raz, bez paska systemowego — jak okna ustawień TPO).</summary>
public sealed class AiSettingsWindow : Window
{
    private static AiSettingsWindow? _current;

    public static void Open(Window? owner)
    {
        if (_current is { IsLoaded: true } w) { w.Activate(); return; }
        _current = new AiSettingsWindow { Owner = owner };
        _current.Closed += (_, _) => _current = null;
        _current.Show();
    }

    private AiSettingsWindow()
    {
        Width = 720; Height = 760; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 560; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "AI settings";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        Content = Frame(new AiSettingsView(AiService.Current), "AI settings", Close, DragMove);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox and not PasswordBox) Close(); };
    }

    /// <summary>Pasek tytułu z krzyżykiem + treść (też do zrzutów bez okna).</summary>
    internal static Grid Frame(FrameworkElement body, string title, Action onClose, Action? drag = null)
    {
        var root = new Grid { Background = (Brush)Application.Current.FindResource("BackBrush") };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid { Background = (Brush)Application.Current.FindResource("BackBrush") };
        bar.Children.Add(new TextBlock { Text = title, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = (Brush)Application.Current.FindResource("TextSoftBrush") });
        if (drag is not null) bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) drag(); };
        var close = new Button { Style = (Style)Application.Current.FindResource("CaptionCloseButton"), HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Close" };
        close.Content = new Theme.Icon { Data = (Geometry)Application.Current.FindResource("IconClose"), Width = 18, Height = 18 };
        close.Click += (_, _) => onClose();
        Grid.SetRow(bar, 0); root.Children.Add(bar);
        root.Children.Add(close);
        var b = new Border { Child = body, BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(b, 1); root.Children.Add(b);
        return root;
    }
}
