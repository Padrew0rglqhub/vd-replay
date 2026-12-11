using System.Collections.ObjectModel;
using System.Windows.Input;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Okno dialogowe w obrębie głównego okna (ciemna nakładka) — bez natywnych okien Windows.</summary>
public abstract class DialogBase : ObservableBase
{
    private string _error = "";
    protected DialogBase() { CancelCommand = new RelayCommand(() => CloseAction?.Invoke()); }

    public Action? CloseAction { get; set; }
    public ICommand CancelCommand { get; }
    public string Error { get => _error; protected set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
    public bool HasError => _error.Length > 0;
}

/// <summary>Jedno pole tekstowe (zmiana nazwy sesji).</summary>
public sealed class PromptDialog : DialogBase
{
    private string _text;
    private readonly Action<string> _ok;

    public PromptDialog(string title, string label, string text, string okText, Action<string> ok)
    {
        Title = title; Label = label; _text = text; OkText = okText; _ok = ok;
        OkCommand = new RelayCommand(() =>
        {
            if (string.IsNullOrWhiteSpace(_text)) { Error = "Name cannot be empty"; return; }
            CloseAction?.Invoke(); _ok(_text.Trim());
        });
    }

    public string Title { get; }
    public string Label { get; }
    public string OkText { get; }
    public ICommand OkCommand { get; }
    public string Text { get => _text; set { if (Set(ref _text, value)) Error = ""; } }
}

public sealed class ConfirmDialog : DialogBase
{
    public ConfirmDialog(string title, string message, string okText, Action ok)
    {
        Title = title; Message = message; OkText = okText;
        OkCommand = new RelayCommand(() => { CloseAction?.Invoke(); ok(); });
    }

    public string Title { get; }
    public string Message { get; }
    public string OkText { get; }
    public ICommand OkCommand { get; }
}

/// <summary>AI journal — przy pierwszym włączeniu: informacja o kosztach u dostawcy usera (zrzuty = dużo więcej tokenów). Trzeba potwierdzić.</summary>
public sealed class AiCostDialog : DialogBase
{
    public AiCostDialog(string provider, Action ok)
    {
        Provider = provider;
        OkCommand = new RelayCommand(() => { CloseAction?.Invoke(); ok(); });
    }

    public string Provider { get; }
    public string Message1 => "The AI journal talks to YOUR AI (" + Provider + "). Every conversation is billed to your account with that provider — VD Replay does not pay for it and cannot limit it.";
    public string Message2 => "Reading screenshots costs much more than text: one picture is worth hundreds to thousands of tokens. The option “AI reads screenshots” is OFF by default — then only the trade numbers and your words are sent.";
    public string Message3 => "Programs on your computer (CLI) use your subscription or key in the same way.";
    public System.Windows.Input.ICommand OkCommand { get; }
}

/// <summary>Skok do daty i godziny (czas PL) — tylko do przodu.</summary>
public sealed class JumpDateDialog : DialogBase
{
    private string _date, _time;
    private readonly long _now, _end;
    private readonly Func<long, Task> _go;

    public JumpDateDialog(long nowUs, long endUs, Func<long, Task> go)
    {
        _now = nowUs; _end = endUs; _go = go;
        (_date, _time) = PlTime.Split(nowUs + 3_600_000_000L);
        GoCommand = new RelayCommand(() => _ = GoAsync());
        Hint = $"Now: {PlTime.Format(nowUs)} - jumping back is not possible, start a new session instead";
    }

    public string Hint { get; }
    public ICommand GoCommand { get; }
    public string DateText { get => _date; set { if (Set(ref _date, value)) Error = ""; } }
    public string TimeText { get => _time; set { if (Set(ref _time, value)) Error = ""; } }

    private async Task GoAsync()
    {
        if (!PlTime.TryParse(_date, _time, out var us, out var err)) { Error = err; return; }
        if (us < _now) { Error = "That moment is in the past - jumping back is not possible"; return; }
        if (us > _end) { Error = "That moment is after the end of the archive"; return; }
        CloseAction?.Invoke();
        await _go(us);
    }
}
