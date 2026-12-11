using VdReplay.Core.Ai;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Jedna wypowiedź w czacie (tekst rośnie w trakcie strumienia).</summary>
public sealed class ChatLine(AiRole role, string text = "")
{
    public AiRole Role { get; } = role;
    public string Text { get; internal set; } = text;
    public bool IsError { get; internal set; }
}

/// <summary>
/// AI assistant (Analytics): czat o analizie technicznej. Z każdym pytaniem idzie kontekst tekstowy aktywnego wykresu (symbol, interwał,
/// czas replaya PL, ostatnie świece do bieżącego czasu replaya). Bez dostępu do dziennika i notatek. Rozmowa nie jest zapisywana.
/// </summary>
public sealed class AiAssistantViewModel(ChartWorkspace owner, PanelSpec spec) : PanelViewModel(owner, spec)
{
    private const int HistoryTurns = 8;
    private CancellationTokenSource? _cts;

    public override string Title => "AI assistant";
    public List<ChatLine> Lines { get; } = [];
    public bool Busy { get; private set; }
    public event Action? Changed;
    private void Touch() => Changed?.Invoke();

    internal static AiService Ai => AiService.Current;
    public bool Enabled => Ai.Settings.AssistantOn;
    public string ProviderText => Ai.AssistantOnOwn ? "Your AI · " + AiProviders.Describe(Ai.Settings) : "Free · Pollinations";

    /// <summary>Kontekst aktywnego wykresu w tej chwili replaya.</summary>
    public string Context()
    {
        var c = Owner.Active;
        var dec = Math.Max(0, (int)Math.Ceiling(-Math.Log10(c.Instrument.TickSize) - 1e-9));
        return AssistantContext.Build(c.Instrument.UiName, c.Interval, Owner.TimeUs, c.Candles, AssistantContext.DefaultCandles, dec);
    }

    public async Task SendAsync(string question)
    {
        question = (question ?? "").Trim();
        if (question.Length == 0 || Busy || !Enabled) return;
        var history = Lines.Where(l => !l.IsError).TakeLast(HistoryTurns * 2)
            .Select(l => l.Role == AiRole.User ? AiMessage.User(l.Text) : AiMessage.Assistant(l.Text)).ToList();
        if (history.Count > 0 && history[0].Role == AiRole.Assistant) history.RemoveAt(0);
        history.Add(AiMessage.User(AssistantContext.Question(Context(), question)));
        Lines.Add(new ChatLine(AiRole.User, question));
        var answer = new ChatLine(AiRole.Assistant);
        Lines.Add(answer);
        Busy = true; Touch();
        var cts = _cts = new CancellationTokenSource();
        try
        {
            var p = Ai.Assistant(Owner.Trading.SessionDir);
            await foreach (var piece in p.StreamAsync(new AiRequest { System = AssistantContext.SystemPrompt, Messages = history, MaxTokens = 900 }, cts.Token))
            {
                answer.Text += piece;
                Touch();
            }
            if (answer.Text.Trim().Length == 0) { answer.Text = "(no answer)"; answer.IsError = true; }
        }
        catch (AiException ex) { answer.Text = ex.Message; answer.IsError = true; }
        catch (OperationCanceledException) { answer.Text = answer.Text.Length == 0 ? "Stopped." : answer.Text + " …"; answer.IsError = answer.Text == "Stopped."; }
        catch (Exception ex) { CrashLog.Write("AI assistant", ex); answer.Text = FreeAiProvider.Unavailable; answer.IsError = true; }
        finally { Busy = false; if (_cts == cts) _cts = null; cts.Dispose(); Touch(); }
    }

    public void Stop() => _cts?.Cancel();
    public void Clear() { if (Busy) return; Lines.Clear(); Touch(); }
    public override void Dispose() => _cts?.Cancel();
}
