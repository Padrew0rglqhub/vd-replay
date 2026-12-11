using VdReplay.Core.Charting;

namespace VdReplay.Core.Replay;

/// <summary>Wynik operacji zegara: jak <see cref="AdvanceResult"/>, ale przy oczekiwaniu wskazuje też źródło ticków, z którego trzeba wczytać dzień.</summary>
public readonly record struct ClockResult(AdvanceStatus Status, ITickDayProvider? Provider = null, string? Day = null)
{
    public static readonly ClockResult Done = new(AdvanceStatus.Done);
    public static readonly ClockResult End = new(AdvanceStatus.End);
    public static readonly ClockResult Rejected = new(AdvanceStatus.Rejected);
    public static ClockResult Waiting(ITickDayProvider? p, string day) => new(AdvanceStatus.Waiting, p, day);

    /// <summary>Wczytuje brakujący dzień (blokuje — poza wątkiem UI). Nic nie robi, gdy wynik nie jest oczekiwaniem.</summary>
    public void LoadPending() { if (Status == AdvanceStatus.Waiting && Provider is not null && Day is not null) Provider.Load(Day); }
}

/// <summary>
/// Jeden zegar replaya dla wielu wykresów (silników). Czas sesji T (µs, epoch UTC) przesuwają wspólnie: odtwarzanie, krok, skok. Żaden silnik
/// nie zużywa ticków późniejszych niż T — także gdy symbole są różne. „Krok tick” = najwcześniejszy następny tick z dowolnego silnika;
/// „krok świeca” = koniec bieżącej świecy wskazanego (aktywnego) silnika. Silnik, którego dane zaczynają się po T (np. krótsze archiwum
/// innego symbolu), czeka bez zmian, aż T go dogoni. Wszystkie wywołania z jednego wątku naraz.
/// </summary>
public sealed class ReplayClock(long startUs)
{
    private readonly List<ReplayEngine> _engines = [];

    public long TimeUs { get; private set; } = startUs;
    public bool RthSkip { get; set; } = true;
    /// <summary>Silnik, którego godziny RTH rządzą automatycznym przeskokiem poza sesją (zwykle aktywny wykres); null = pierwszy.</summary>
    public ReplayEngine? Lead { get; set; }
    public IReadOnlyList<ReplayEngine> Engines => _engines;

    public void Add(ReplayEngine e) { if (!_engines.Contains(e)) _engines.Add(e); }
    public void Remove(ReplayEngine e) { _engines.Remove(e); if (Lead == e) Lead = null; }

    /// <summary>Wszystkie silniki doszły do końca swoich archiwów.</summary>
    public bool AllAtEnd => _engines.Count == 0 || _engines.All(e => e.AtEnd);

    /// <summary>Ustawia T (tylko do przodu) i ustawia wszystkie silniki na ten czas (świece z cache + minuta w budowie z ticków). Powtarzalne po oczekiwaniu.</summary>
    public ClockResult Seek(long target)
    {
        if (target < TimeUs) return ClockResult.Rejected;
        TimeUs = target;
        foreach (var e in _engines)
        {
            if (e.Initialized && e.CursorUs > target) continue;   // dane tego symbolu zaczynają się później niż T
            var r = e.Seek(target);
            if (r.Status == AdvanceStatus.Waiting) return ClockResult.Waiting(e.Provider, r.Day!);
        }
        return ClockResult.Done;
    }

    /// <summary>Czas sesji został cofnięty do T (µs) — punkt zaczepienia dla konta/zleceń (etap 5: sim-broker cofa wtedy trade'y późniejsze niż T, jak <c>rewind</c> w starej platformie).</summary>
    public event Action<long>? Rewound;

    /// <summary>
    /// Cofa T (tylko do tyłu lub bez zmiany) i ustawia wszystkie silniki na ten czas — każdy przelicza stan od nowa (świece, minuta w budowie), więc nic z przyszłości nie zostaje.
    /// Silnik, którego dane zaczynają się po T, zostaje na swoim początku. Powtarzalne po oczekiwaniu na dzień ticków.
    /// </summary>
    public ClockResult Rewind(long target)
    {
        if (target > TimeUs) return ClockResult.Rejected;
        TimeUs = target;
        foreach (var e in _engines)
        {
            if (!e.Initialized || e.CursorUs <= target) continue;
            var r = e.Rewind(target);
            if (r.Status == AdvanceStatus.Waiting) return ClockResult.Waiting(e.Provider, r.Day!);
        }
        Rewound?.Invoke(target);
        return ClockResult.Done;
    }

    /// <summary>
    /// Krok świecy wstecz: kursor na tuż przed początkiem ostatniej widocznej świecy silnika <paramref name="active"/> (formująca się też jest widoczna) — ta świeca znika.
    /// Nie cofa poniżej <paramref name="floorUs"/> (przy T == floorUs: Rejected). Cel jest wyliczony z ostatniej świecy, więc kolejne wywołania cofają świeca po świecy także przez luki.
    /// </summary>
    public ClockResult StepBack(ReplayEngine active, long floorUs = long.MinValue)
    {
        if (active.Count == 0 || TimeUs <= floorUs) return ClockResult.Rejected;
        var target = active.Items[active.Count - 1].Time * 1_000_000L - 1;   // ticki <= T: świeca zaczynająca się o S znika dla T = S - 1 µs
        if (target >= TimeUs) target = TimeUs - 1;
        return Rewind(Math.Max(target, floorUs));
    }

    /// <summary>
    /// Cofanie ciągłe (przytrzymana ←): o <paramref name="deltaUs"/> czasu rynkowego, z przeskokiem luk bez danych (weekend, przerwa) i — w RTH z opcją — nocy do poprzedniego zamknięcia.
    /// Nie cofa poniżej <paramref name="floorUs"/> (przy T == floorUs: Rejected).
    /// </summary>
    public ClockResult RewindBy(long deltaUs, long floorUs = long.MinValue)
    {
        if (TimeUs <= floorUs) return ClockResult.Rejected;
        var target = TimeUs - deltaUs;
        var lead = Lead ?? _engines.FirstOrDefault();
        if (lead is not null)
        {
            if (RthSkip && lead.Mode == SessionMode.Rth) { if (!lead.IsRth(target)) target = Math.Min(target, lead.PrevRthCloseUs(target)); }
            else
            {
                var prevEnd = lead.PrevDataEndUs(TimeUs);
                if (TimeUs - prevEnd > ReplayEngine.GapSkipUs) target = Math.Min(target, prevEnd);
            }
        }
        return Rewind(Math.Max(target, floorUs));
    }

    /// <summary>Doprowadza do T silniki, które zostały w tyle (po oczekiwaniu na dzień ticków).</summary>
    public ClockResult Sync() => AdvanceEngines(TimeUs, null);

    public ClockResult AdvanceTo(long target)
    {
        if (target < TimeUs) return ClockResult.Rejected;
        TimeUs = target;
        return AdvanceEngines(target, null);
    }

    /// <summary>Odtwarzanie: o <paramref name="deltaUs"/> czasu rynkowego z przeskokiem przerw bez ticków (i nocy poza RTH, gdy włączone).</summary>
    public ClockResult Play(long deltaUs)
    {
        var s = Sync();
        if (s.Status == AdvanceStatus.Waiting) return s;
        if (AllAtEnd) return ClockResult.End;
        var target = TimeUs + deltaUs;
        var lead = Lead ?? _engines.FirstOrDefault();
        if (RthSkip && lead is { Mode: SessionMode.Rth })
        {
            if (!lead.IsRth(TimeUs)) target = lead.NextRthOpenUs(TimeUs);
            else { var close = lead.RthCloseUs(TimeUs); if (target > close) target = close; }
        }
        else if (PeekNext(out var nt, out _, out _) == AdvanceStatus.Done && nt - TimeUs > ReplayEngine.GapSkipUs && nt > target) target = nt;
        return AdvanceTo(target);
    }

    /// <summary>Krok: następny tick z dowolnego silnika (najwcześniejszy po T).</summary>
    public ClockResult StepTick()
    {
        var s = Sync();
        if (s.Status == AdvanceStatus.Waiting) return s;
        var st = PeekNext(out var t, out var p, out var day);
        if (st == AdvanceStatus.Waiting) return ClockResult.Waiting(p, day!);
        if (st != AdvanceStatus.Done) return ClockResult.End;
        return AdvanceTo(Math.Max(t, TimeUs));
    }

    /// <summary>Krok: do początku następnej świecy silnika <paramref name="active"/>; pozostałe silniki dochodzą do tego samego T.</summary>
    public ClockResult StepCandle(ReplayEngine active)
    {
        var s = Sync();
        if (s.Status == AdvanceStatus.Waiting) return s;
        if (active.AtEnd) return ClockResult.End;
        var r = active.StepCandle();
        if (r.Status == AdvanceStatus.Waiting) return ClockResult.Waiting(active.Provider, r.Day!);
        if (active.CursorUs > TimeUs) TimeUs = active.CursorUs;
        var o = AdvanceEngines(TimeUs, active);
        if (o.Status == AdvanceStatus.Waiting) return o;
        return r.Status == AdvanceStatus.End || AllAtEnd ? ClockResult.End : ClockResult.Done;
    }

    /// <summary>Czas następnego ticka spośród wszystkich silników (Waiting — któryś potrzebuje dnia ticków).</summary>
    public AdvanceStatus PeekNext(out long timeUs, out ITickDayProvider? provider, out string? waitDay)
    {
        timeUs = long.MaxValue; provider = null; waitDay = null;
        foreach (var e in _engines)
        {
            if (e.AtEnd) continue;
            var st = e.PeekNext(out var t, out var day);
            if (st == AdvanceStatus.Waiting) { provider = e.Provider; waitDay = day; timeUs = 0; return AdvanceStatus.Waiting; }
            if (st == AdvanceStatus.Done && t < timeUs) timeUs = t;
        }
        if (timeUs == long.MaxValue) { timeUs = 0; return AdvanceStatus.End; }
        return AdvanceStatus.Done;
    }

    private ClockResult AdvanceEngines(long target, ReplayEngine? except)
    {
        foreach (var e in _engines)
        {
            if (e == except || !e.Initialized || e.AtEnd || e.CursorUs >= target) continue;   // ticki <= kursor są już zużyte
            var r = e.AdvanceTo(target);
            if (r.Status == AdvanceStatus.Waiting) return ClockResult.Waiting(e.Provider, r.Day!);
        }
        return AllAtEnd ? ClockResult.End : ClockResult.Done;
    }
}
