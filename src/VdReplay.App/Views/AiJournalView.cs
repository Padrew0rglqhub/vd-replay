using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.Core.Ai;
using VdReplay.Core.Trading;

namespace VdReplay.App.Views;

/// <summary>
/// AI journal w szczegółach trade'u (tylko z własnym AI usera — darmowy dostawca jest tu zablokowany). Stany:
/// brak własnego AI → informacja i przycisk do zębatka AI; pierwsze włączenie → okienko kosztów do potwierdzenia; brak profilu współpracy → onboarding
/// (jedna rozmowa w ogóle, nie per trade, wynik zapisany jako profil); potem rozmowa o trade'zie zapisywana w sessions/&lt;id&gt;/ai/&lt;tradeId&gt;.json.
/// „Insert into note” dopisuje podsumowanie AI do notatki — nic nie nadpisujemy bez kliknięcia.
/// </summary>
internal sealed class AiJournalView : Grid
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);
    public const int ShotWidth = 1280, MaxShots = 4;

    private readonly StackPanel _lines = new() { Margin = new Thickness(0, 2, 6, 2) };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _state = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBox _input;
    private readonly FrameworkElement _inputRow;
    private readonly Button _send;
    private TradingHub? _hub;
    private string? _tradeId;
    private AiChat? _chat;          // rozmowa trade'u albo onboardingu
    private bool _onboarding;
    private bool _busy;
    private CancellationTokenSource? _cts;

    /// <summary>Notatka zmieniona przez „Insert into note” (panel szczegółów odświeża pole).</summary>
    public event Action? NoteChanged;
    private static AiService Ai => AiService.Current;

    public AiJournalView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _state.Foreground = Res<Brush>("MutedBrush");
        var top = new DockPanel { Margin = new Thickness(0, 6, 0, 4) };
        DockPanel.SetDock(_actions, Dock.Right);
        top.Children.Add(_actions); top.Children.Add(_state);
        Children.Add(top);
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _lines };
        Grid.SetRow(_scroll, 1); Children.Add(_scroll);
        _input = ChatKit.Input("Answer… (Enter = send, Shift+Enter = new line)", Send, out var host);
        _send = ChatKit.Small("Send", "Send (Enter)", () => { if (_busy) _cts?.Cancel(); else Send(); }, primary: true);
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(_send, Dock.Right);
        row.Children.Add(_send); row.Children.Add(host);
        Grid.SetRow(row, 2); Children.Add(_inputRow = row);
        Loaded += (_, _) => Ai.Changed += OnSettings;
        Unloaded += (_, _) => Ai.Changed -= OnSettings;
    }

    private void OnSettings() => Dispatcher.BeginInvoke(() => { if (_hub is not null && !_busy) Load(); });

    public bool Busy => _busy;
    internal AiChat? Chat => _chat;
    internal bool Onboarding => _onboarding;

    public void Show(TradingHub hub, string tradeId)
    {
        if (_hub == hub && _tradeId == tradeId && _chat is not null) { Render(); return; }
        _cts?.Cancel();
        _hub = hub; _tradeId = tradeId;
        Load();
    }

    /// <summary>Stan: własne AI → koszty → onboarding → rozmowa o trade'zie.</summary>
    private void Load()
    {
        _chat = null; _onboarding = false;
        if (Ai.Settings.HasOwn && Ai.Settings.JournalCostAccepted)
        {
            if (!Ai.HasProfile) { _onboarding = true; _chat = AiChatStore.Load(Ai.OnboardingPath) ?? new AiChat { TradeId = "onboarding" }; }
            else if (_hub?.SessionDir is { } dir && _tradeId is { } t) _chat = AiChatStore.Load(AiChatStore.PathOf(dir, t)) ?? new AiChat { TradeId = t };
        }
        Render();
    }

    private void Render()
    {
        _actions.Children.Clear();
        _lines.Children.Clear();
        var s = Ai.Settings;
        if (!s.HasOwn)
        {
            Info("AI journal talks through each trade with you — why the level, how price reacted, when you entered — and keeps a short summary next to your note.",
                 "It needs your own AI (API key or a program installed on this computer). The free assistant is not used here.");
            _actions.Children.Add(ChatKit.Small("Connect your AI…", "Open AI settings", () => AiSettingsWindow.Open(Window.GetWindow(this)), primary: true));
            _state.Text = "Not connected";
            _inputRow.Visibility = Visibility.Collapsed;
            return;
        }
        if (!s.JournalCostAccepted)
        {
            Info("AI journal uses your AI: " + AiProviders.Describe(s) + ".", "Conversations are billed to your account with that provider. Reading screenshots costs much more than text.");
            _actions.Children.Add(ChatKit.Small("Turn on AI journal", "Shows the cost notice first", AskCost, primary: true));
            _state.Text = AiProviders.Describe(s);
            _inputRow.Visibility = Visibility.Collapsed;
            return;
        }
        var provider = Ai.Own(_hub?.SessionDir);
        var readsShots = provider?.ReadsImages == true;
        _state.Text = (_onboarding ? "Getting to know you · " : "") + AiProviders.Describe(s)
            + (_onboarding ? "" : s.JournalReadsShots ? (readsShots ? " · reads screenshots" : " · this provider does not read screenshots") : " · text only");
        if (!_onboarding)
        {
            var shots = new CheckBox { Style = Res<Style>("SettingsCheck"), Content = "AI reads screenshots", IsChecked = s.JournalReadsShots, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = readsShots ? "Send this trade's entry/exit screenshots (resized to 1280 px) — costs much more" : "This provider does not read screenshots" };
            shots.Click += (_, _) => { s.JournalReadsShots = shots.IsChecked == true; Ai.Touch(); };
            _actions.Children.Add(shots);
            var ins = ChatKit.Small("Insert into note", "Add the AI summary to your note (your text stays)", InsertIntoNote);
            ins.IsEnabled = _chat?.LastAssistant is not null && !_busy;
            _actions.Children.Add(ins);
        }
        var started = _chat is { Turns.Count: > 0 };
        if (!started)
        {
            if (_onboarding) Info("First, the AI journal gets to know you: your style, what you expect from journaling and how you want to work together.", "This happens once — the result is saved as your collaboration profile (editable in AI settings).");
            else Info("Talk this trade through with your AI. It asks one short question at a time and ends with a summary: why · how · when.", "Nothing is sent until you start.");
            var start = ChatKit.Small(_onboarding ? "Start" : "Discuss this trade", _onboarding ? "The AI introduces itself and asks a few questions" : "Send the trade data and start", () => _ = StartAsync(), primary: true);
            start.HorizontalAlignment = HorizontalAlignment.Left; start.Margin = new Thickness(0, 8, 0, 0);
            _lines.Children.Add(start);
            _inputRow.Visibility = Visibility.Collapsed;
        }
        else
        {
            foreach (var t in _chat!.Turns)
            {
                if (t.Hidden) { _lines.Children.Add(Chip(t.Shots.Count > 0 ? $"Trade data + {t.Shots.Count} screenshot(s) sent" : _onboarding ? "Onboarding started" : "Trade data sent")); continue; }
                _lines.Children.Add(ChatKit.Bubble(t.IsUser ? AiRole.User : AiRole.Assistant, t.Text.Length == 0 && _busy ? "…" : t.Text, t.Role == "error", 470));
            }
            _inputRow.Visibility = Visibility.Visible;
        }
        _send.Content = _busy ? "Stop" : "Send";
        _scroll.ScrollToEnd();
    }

    private void Info(string a, string b)
    {
        _lines.Children.Add(new TextBlock { Text = a, FontSize = 12.5, Foreground = Res<Brush>("TextSoftBrush"), TextWrapping = TextWrapping.Wrap, LineHeight = 18, Margin = new Thickness(0, 4, 0, 0) });
        _lines.Children.Add(new TextBlock { Text = b, FontSize = 11.5, Foreground = Res<Brush>("MutedBrush"), TextWrapping = TextWrapping.Wrap, LineHeight = 16, Margin = new Thickness(0, 6, 0, 0) });
    }

    private static Border Chip(string text) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8, 1, 8, 2), CornerRadius = new CornerRadius(9),
        BorderBrush = Res<Brush>("LineBrush"), BorderThickness = new Thickness(1),
        Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = Res<Brush>("MutedBrush") },
    };

    /// <summary>Okienko kosztów (raz); po potwierdzeniu journal działa.</summary>
    private void AskCost()
    {
        void Accept() { Ai.Settings.JournalCostAccepted = true; Ai.Touch(); Load(); }
        var d = new AiCostDialog(AiProviders.Describe(Ai.Settings), Accept);
        if (Ai.ShowDialog is { } show) show(d);
        else if (MessageBox.Show(d.Message1 + "\n\n" + d.Message2, "AI journal costs", MessageBoxButton.OKCancel) == MessageBoxResult.OK) Accept();
    }

    private async Task StartAsync()
    {
        if (_chat is null || _busy) return;
        if (_onboarding) _chat.Add("user", "(The trader opened the AI journal for the first time. Introduce yourself and start getting to know them.)", hidden: true);
        else
        {
            var (facts, shots) = Facts();
            _chat.Add("user", facts + "\nStart the journal conversation for this trade.", hidden: true, shots: shots);
        }
        await AskAsync();
    }

    private void Send()
    {
        var q = _input.Text.Trim();
        if (q.Length == 0 || _busy || _chat is null) return;
        _input.Text = "";
        _chat.Add("user", q);
        _ = AskAsync();
    }

    internal Task SendForSnapshot(string text) { _chat!.Add("user", text); return AskAsync(); }
    internal Task StartForSnapshot() => StartAsync();

    /// <summary>Dane trade'u (wiersze z trades.json + otwarta reszta) i zrzuty entry/exit do wysłania (gdy user tak chce i dostawca je czyta).</summary>
    private (string Facts, List<string> Shots) Facts()
    {
        var hub = _hub!; var b = hub.Broker!; var tid = _tradeId!;
        var rows = b.History.Where(h => h.TradeId == tid).Select(h => TradeRow.Of(h, b.Spec(h.Symbol))).ToList();
        var open = b.Trades.FirstOrDefault(t => t.Id == tid);
        string? openPart = open is null ? null
            : $"Still open: {open.Symbol} {(open.Side == 1 ? "long" : "short")} {open.Qty} @ {open.Entry.ToString(System.Globalization.CultureInfo.InvariantCulture)}, opened {SimStore.IsoLocal(open.EntryUs)[..19].Replace('T', ' ')} ({VdReplay.Core.Charting.MarketTime.IanaOf(VdReplay.Core.Charting.MarketTime.Display)})";
        var all = hub.Notebook.ShotsOf(tid).Where(s => s.Kind is ShotRecord.Entry or ShotRecord.ExitKind && s.Window == 0).ToList();
        var send = Ai.Settings.JournalReadsShots && Ai.Own(hub.SessionDir)?.ReadsImages == true ? all.Take(MaxShots).Select(s => s.File).ToList() : [];
        return (JournalPrompts.TradeFacts(rows, openPart, hub.Notebook.NoteOf(tid), send.Count, all.Count), send);
    }

    /// <summary>Wysyła rozmowę do własnego AI i dopisuje odpowiedź strumieniem. Zrzuty idą tylko z wiadomością, która je wnosi (pierwsze zapytanie) — kolejne pytania już ich nie powtarzają.</summary>
    private async Task AskAsync()
    {
        if (_chat is null || _hub is null) return;
        var provider = Ai.Own(_hub.SessionDir);
        var chat = _chat;
        var answer = chat.Add("assistant", "");
        if (provider is null) { answer.Role = "error"; answer.Text = "Your AI is not connected — open AI settings."; Save(chat); Render(); return; }
        var system = _onboarding ? JournalPrompts.OnboardingPrompt : JournalPrompts.TradeSystem(Ai.JournalPrompt(), Ai.Profile);
        var lastUser = chat.Turns.FindLastIndex(t => t.IsUser);
        var msgs = new List<AiMessage>();
        for (var i = 0; i < chat.Turns.Count - 1; i++)
        {
            var t = chat.Turns[i];
            if (t.Role == "error") continue;
            if (!t.IsUser) { msgs.Add(AiMessage.Assistant(t.Text)); continue; }
            var imgs = i == lastUser && t.Shots.Count > 0 && provider.ReadsImages ? LoadShots(t.Shots) : [];
            var text = t.Text + (t.Shots.Count > 0 && imgs.Count == 0 ? "\n(The screenshots were shown earlier in this conversation.)" : "");
            msgs.Add(AiMessage.User(text, imgs));
        }
        _busy = true; Render();
        var cts = _cts = new CancellationTokenSource();
        try
        {
            await foreach (var piece in provider.StreamAsync(new AiRequest { System = system, Messages = msgs, MaxTokens = 1200 }, cts.Token))
            {
                answer.Text += piece;
                Render();
            }
            if (answer.Text.Trim().Length == 0) { answer.Role = "error"; answer.Text = "(no answer)"; }
        }
        catch (AiException ex) { answer.Role = "error"; answer.Text = ex.Message; }
        catch (OperationCanceledException) { if (answer.Text.Length == 0) { answer.Role = "error"; answer.Text = "Stopped."; } }
        catch (Exception ex) { CrashLog.Write("AI journal", ex); answer.Role = "error"; answer.Text = "AI error: " + ex.Message; }
        finally { _busy = false; if (_cts == cts) _cts = null; cts.Dispose(); }
        Save(chat);
        AfterAnswer(chat, answer);
        Render();
    }

    /// <summary>Onboarding: blok PROFILE: = profil współpracy (zapis, przejście do trade'u). Trade: blok SUMMARY: = aiSummary w trades.json.</summary>
    private void AfterAnswer(AiChat chat, AiTurn answer)
    {
        if (answer.Role == "error") return;
        if (_onboarding)
        {
            if (JournalPrompts.After(answer.Text, JournalPrompts.ProfileMarker) is { } profile) { Ai.Profile = profile; Load(); }
            return;
        }
        if (JournalPrompts.Summary(chat) is { } sum && _hub is { } hub && _tradeId is { } tid && TradeNotebook.TradeExists(hub.Broker!, tid))
        {
            hub.SetAiSummary(tid, sum);
            hub.SaveNotes();
        }
    }

    private void Save(AiChat chat)
    {
        try
        {
            if (_onboarding) AiChatStore.Save(Ai.OnboardingPath, chat);
            else if (_hub?.SessionDir is { } dir && _tradeId is { } tid && TradeNotebook.TradeExists(_hub.Broker!, tid)) AiChatStore.Save(AiChatStore.PathOf(dir, tid), chat);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CrashLog.Write("AI journal save", ex); }
    }

    /// <summary>„Insert into note”: podsumowanie AI (albo ostatnia odpowiedź) dopisane pod notatką.</summary>
    private void InsertIntoNote()
    {
        if (_hub is not { } hub || _tradeId is not { } tid || _chat is null) return;
        var sum = JournalPrompts.Summary(_chat) ?? _chat.LastAssistant;
        if (sum is null) return;
        hub.SetNote(tid, JournalPrompts.AppendToNote(hub.Notebook.NoteOf(tid), sum));
        hub.SaveNotes();
        NoteChanged?.Invoke();
    }

    internal void InsertForSnapshot() => InsertIntoNote();
    internal void AskCostForSnapshot() => AskCost();

    /// <summary>Zrzuty zmniejszone do 1280 px szerokości (JPEG) — mniej tokenów.</summary>
    private List<AiImage> LoadShots(IEnumerable<string> files)
    {
        var res = new List<AiImage>();
        if (_hub?.SessionDir is not { } dir) return res;
        foreach (var f in files)
        {
            var path = Path.Combine(dir, f.Replace('/', Path.DirectorySeparatorChar));
            if (Scaled(path, ShotWidth) is { } bytes) res.Add(new AiImage { MediaType = "image/jpeg", Data = bytes });
        }
        return res;
    }

    internal static byte[]? Scaled(string path, int maxWidth)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bi = new BitmapImage();
            bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = fs; bi.EndInit(); bi.Freeze();
            BitmapSource src = bi;
            if (bi.PixelWidth > maxWidth) { var k = (double)maxWidth / bi.PixelWidth; src = new TransformedBitmap(bi, new ScaleTransform(k, k)); }
            var enc = new JpegBitmapEncoder { QualityLevel = 85 };
            enc.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }
}
