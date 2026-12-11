using System.Diagnostics;
using VdReplay.Core.Replay;
using VdReplay.Core.Stats;

namespace VdReplay.App;

/// <summary>
/// Śledzenie aktywności sesji (e7g): czas w backteście (zdarzenia: wejście od usera w aktywnym oknie i klatki odtwarzania;
/// przerwa &gt; 5 min nie liczy się, okno nieaktywne przerywa ciąg), czas rynku i ticki przerobione (tylko ruch kursora do przodu,
/// zakres już widziany liczony raz; ticki z dni wczytanych przez replay). Zapis razem z sesją (session.json „Activity”).
/// </summary>
public sealed partial class ReplayViewModel
{
    private readonly ActiveTimeCounter _activeTime = new();
    private readonly Stopwatch _activeSw = Stopwatch.StartNew();
    private long _trackUs;
    private double _lastPlayEvent = double.MinValue;

    private SessionLibrary? _library;

    /// <summary>Sesje i statystyki dashboardu (cache per sesja); null bez magazynu sesji.</summary>
    internal SessionLibrary? Library => _library ??= _store is null ? null : new SessionLibrary(System.IO.Path.GetDirectoryName(_store.Root)!);

    /// <summary>Archiwum ticków (MFE dla dashboardu).</summary>
    internal string? ArchiveRoot => _svc?.ArchiveRoot;

    internal void MarkSettingsDirty() => SettingsDirty?.Invoke();

    /// <summary>Widoczny dashboard: wejście od usera nie jest czasem backtestu.</summary>
    internal bool OnDashboard { get; set; }

    /// <summary>Okno apki aktywne (ustawia MainWindow; w trybie zrzutów zawsze true).</summary>
    internal bool WindowActive { get; set; } = true;

    private void BeginTracking(SessionInfo info, long cursor)
    {
        info.Activity ??= SessionActivity.SeedFrom(info.StartUs, cursor);   // sesja sprzed e7g: dotychczasowy zakres jako szacunek
        _trackUs = cursor;
        _activeTime.Break();
        ActivityEvent();
    }

    private void EndTracking()
    {
        ActivityEvent();
        _activeTime.Break();
    }

    /// <summary>Wejście od usera (klawisz, mysz) w oknie apki.</summary>
    public void UserInput() { if (WindowActive && !OnDashboard) ActivityEvent(); }

    /// <summary>Okno straciło fokus: dolicza czas do tej chwili i przerywa ciąg.</summary>
    public void WindowDeactivated() { ActivityEvent(); _activeTime.Break(); WindowActive = false; }

    /// <summary>Przejście na dashboard: dolicza czas do tej chwili i przerywa ciąg.</summary>
    internal void BreakActivity() { ActivityEvent(); _activeTime.Break(); }

    private void ActivityEvent()
    {
        if (_active?.Activity is not { } a) return;
        var credit = _activeTime.Event(_activeSw.Elapsed.TotalSeconds);
        if (credit > 0) a.AddActive(DateTime.Now, credit);
    }

    /// <summary>Kursor replaya w <paramref name="us"/>: ruch do przodu dopisuje zakres rynku i ticki z nowej części; odtwarzanie liczy się jako aktywność (co ≥ 1 s).</summary>
    private void TrackCursor(long us)
    {
        if (_active?.Activity is not { } a) return;
        if ((_playing || _holding) && WindowActive && !OnDashboard)
        {
            var now = _activeSw.Elapsed.TotalSeconds;
            if (now - _lastPlayEvent >= 1) { _lastPlayEvent = now; ActivityEvent(); }
        }
        if (us <= _trackUs) { _trackUs = us; return; }
        var fresh = a.AddCovered(_trackUs, us);
        _trackUs = us;
        if (fresh.Count == 0) return;
        foreach (var (ui, store) in _stores)
        {
            long n = 0;
            foreach (var (from, to) in fresh)
                for (var d = DayOf(from); d <= DayOf(to); d = d.AddDays(1))
                    if (store.TryGet(d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), out var td)) n += MfeCalc.CountTicks(td, from, to);
            a.AddTicks(ui, n);
        }
    }

    private static DateOnly DayOf(long us) => DateOnly.FromDateTime(VdReplay.Core.Charting.MarketTime.Epoch.AddTicks(us * 10));
}
