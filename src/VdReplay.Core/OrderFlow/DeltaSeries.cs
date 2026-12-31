using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.OrderFlow;

/// <summary>Kiedy zeruje się cumulative delta: o otwarciu dnia handlowego (18:00 NY), o otwarciu RTH instrumentu albo nigdy (None: suma od początku historii podokna).</summary>
public enum CvdReset { TradingDay, RthOpen, None }

/// <summary>Podokna Delta i Cumulative delta pod wykresem (per wykres, zapisywane w sesji).</summary>
public sealed class IndicatorSettings
{
    public bool Delta { get; set; }
    public bool Cvd { get; set; }
    /// <summary>Słupki wolumenu na dole wykresu; domyślnie wyłączone, także dla starych zapisów bez tego pola.</summary>
    public bool Volume { get; set; }
    /// <summary>Heatmapa księgi (e7d) pod świecami; domyślnie wyłączona.</summary>
    public bool Heatmap { get; set; }
    /// <summary>Ustawienia heatmapy (zostają po usunięciu wskaźnika, na wypadek ponownego dodania).</summary>
    public global::VdReplay.Core.Depth.HeatmapSettings Heat { get; set; } = new();
    /// <summary>Profile levels (dzień/tydzień/sesje z POC, VA, węzłami); dodany = <see cref="ProfileLevelsSettings.Enabled"/>. Zostaje po usunięciu wskaźnika.</summary>
    public ProfileLevelsSettings ProfileLevels { get; set; } = new();
    /// <summary>Flow map (pasek profilu delta/wolumen, poziomy, strefy z gwiazdkami); dodany = <see cref="FlowMapSettings.Enabled"/>. Zostaje po usunięciu wskaźnika.</summary>
    public FlowMapSettings FlowMap { get; set; } = new();
    /// <summary>Któryś z wskaźników rysowanych z poziomów ticków (jak footprint) jest dodany — wykres potrzebuje danych poziomów.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool NeedsLevels => ProfileLevels.Enabled || FlowMap.Enabled;
    public double DeltaHeight { get; set; } = 110;
    public double CvdHeight { get; set; } = 110;
    public CvdReset Reset { get; set; } = CvdReset.TradingDay;
    /// <summary>Średnia kroczoąca z zamknięć CVD; domyślnie wyłączona.</summary>
    public bool CvdMa { get; set; }
    public int CvdMaPeriod { get; set; } = 20;
    /// <summary>History podokien Delta i Cumulative delta (liczonych z ticków): słupki tylko od granicy; domyślnie 1 dzień.</summary>
    public HistorySpan History { get; set; } = HistorySpan.Defaults.Panes;
    public bool Any => Delta || Cvd;

    /// <summary>Identyfikatory (z <see cref="IndicatorRegistry"/>) wskaźników dodanych, ale ukrytych okiem w legendzie: nie rysują się, wiersz legendy zostaje wyszarzony.</summary>
    public List<string> Hidden { get; set; } = [];
    /// <summary>Legenda wskaźników zwinięta przyciskiem ^ (nazwy wszystkich wskaźników schowane; nic nie jest wyłączone).</summary>
    public bool LegendCollapsed { get; set; }
    /// <summary>Własne wskaźniki (e6h) na wykresie, w kolejności dodania.</summary>
    public List<CustomIndicatorState> Custom { get; set; } = [];
    /// <summary>Własne kolory wbudowanych wskaźników (klucz slotu z <see cref="IndicatorLook.ColorSlots"/> → HEX); brak = kolor z motywu.</summary>
    public Dictionary<string, string> Colors { get; set; } = [];
    /// <summary>Na jakich interwałach rysuje się wskaźnik (id → zakresy); brak = na wszystkich.</summary>
    public Dictionary<string, IntervalVisibility> Visibility { get; set; } = [];

    public string? ColorOf(string slot) => Colors.TryGetValue(slot, out var c) ? c : null;
    public void SetColor(string slot, string? hex) { if (ProfileColor.Normalize(hex) is { } h) Colors[slot] = h; else Colors.Remove(slot); }
    /// <summary>Zakresy widoczności do edycji (tworzone przy pierwszym użyciu).</summary>
    public IntervalVisibility VisibilityOf(string id) => Visibility.TryGetValue(id, out var v) ? v : Visibility[id] = new();
    public bool ShowsOn(string id, ChartInterval iv) => !Visibility.TryGetValue(id, out var v) || v.Shows(iv);
    public CustomIndicatorState? CustomState(string id) => global::VdReplay.Core.Custom.CustomCatalog.NameOf(id) is { } n ? Custom.FirstOrDefault(c => c.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) : null;

    public bool IsAdded(string id) => IndicatorRegistry.Find(id)?.GetAdded(this) ?? false;
    public bool IsHidden(string id) => Hidden.Contains(id);
    /// <summary>Wskaźnik dodany i nieukryty = rysuje się.</summary>
    public bool IsShown(string id) => IsAdded(id) && !IsHidden(id);

    /// <summary>Dodaje wskaźnik (już dodany zostaje bez zmian, nie dubluje się); false = nieznany identyfikator.</summary>
    public bool Add(string id)
    {
        if (IndicatorRegistry.Find(id) is not { } d) return false;
        if (!d.GetAdded(this)) { d.SetAdded(this, true); Hidden.Remove(id); }
        return true;
    }

    /// <summary>Usuwa wskaźnik z wykresu (kosz w legendzie); jego ustawienia zostają na wypadek ponownego dodania, ukrycie nie.</summary>
    public void Remove(string id)
    {
        IndicatorRegistry.Find(id)?.SetAdded(this, false);
        Hidden.Remove(id);
    }

    public void SetHidden(string id, bool hidden)
    {
        Hidden.Remove(id);
        if (hidden) Hidden.Add(id);
    }

    /// <summary>Czy jest co zapisać w sesji (stare sesje bez wskaźników mają tu null — tak zostaje).</summary>
    public bool HasState => Delta || Cvd || Volume || Heatmap || NeedsLevels || CvdMa || LegendCollapsed || Hidden.Count > 0 || Reset != CvdReset.TradingDay || CvdMaPeriod != 20 || Custom.Count > 0 || Colors.Count > 0 || Visibility.Count > 0;

    public IndicatorSettings Clone() { var c = (IndicatorSettings)MemberwiseClone(); c.History = (History ?? HistorySpan.Defaults.Panes).Clone(); c.Hidden = [.. Hidden ?? []]; c.Custom = (Custom ?? []).Select(x => x.Clone()).ToList(); c.Heat = (Heat ?? new()).Clone(); c.ProfileLevels = JsonClone(ProfileLevels ?? new()); c.FlowMap = JsonClone(FlowMap ?? new()); c.Colors = new(Colors ?? []); c.Visibility = (Visibility ?? []).ToDictionary(kv => kv.Key, kv => kv.Value.Clone()); return c; }

    /// <summary>Głęboka kopia obiektu ustawień przez JSON (te same klasy zapisują się w sesji).</summary>
    internal static T JsonClone<T>(T x) => System.Text.Json.JsonSerializer.Deserialize<T>(System.Text.Json.JsonSerializer.Serialize(x))!;

    public void Normalize()
    {
        ProfileLevels ??= new(); ProfileLevels.Normalize();
        FlowMap ??= new(); FlowMap.Normalize();
        Hidden =(Hidden ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();   // nieznane id (np. przyszłe własne wskaźniki) zostają
        History ??= HistorySpan.Defaults.Panes; History.Normalize();
        Custom = (Custom ?? []).Where(c => c is not null && global::VdReplay.Core.Custom.CustomCatalog.ValidName(c.Name)).DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var c in Custom) { c.Inputs ??= []; c.Colors ??= []; c.Height = double.IsNaN(c.Height) ? 110 : Math.Clamp(c.Height, 40, 600); }
        DeltaHeight = double.IsNaN(DeltaHeight) ? 110 : Math.Clamp(DeltaHeight, 40, 600);
        CvdHeight = double.IsNaN(CvdHeight) ? 110 : Math.Clamp(CvdHeight, 40, 600);
        CvdMaPeriod = Math.Clamp(CvdMaPeriod, 2, 500);
        if (!Enum.IsDefined(Reset)) Reset = CvdReset.TradingDay;
        Heat ??= new(); Heat.Normalize();
        Colors = (Colors ?? []).Select(kv => (kv.Key, V: ProfileColor.Normalize(kv.Value))).Where(x => !string.IsNullOrWhiteSpace(x.Key) && x.V is not null).ToDictionary(x => x.Key, x => x.V!);
        Visibility = (Visibility ?? []).Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var v in Visibility.Values) v.Normalize();
    }
}

/// <summary>Świeca wskaźnika Delta: open = 0, close = Delta, high/low = ekstrema delty narastającej w świecy.</summary>
public readonly record struct DeltaBar(bool Has, long Delta, long High, long Low);

/// <summary>Świeca Cumulative delta: open = CVD na początku świecy, close na końcu, high/low = ekstrema narastającej (z open i close włącznie).</summary>
public readonly record struct CvdBar(bool Has, long Open, long High, long Low, long Close);

public static class DeltaSeries
{
    /// <summary>
    /// Delta i CVD dla świec <paramref name="c"/>[from..last] z minut M1 (Buy/Sell/DMax/DMin). Minuty sprzed ticków (<paramref name="firstTickSec"/>) nie mają
    /// delty (świeca bez danych = dziura). W replayu (<paramref name="engine"/> != null) tylko minuty zamknięte przed kursorem + minuta w budowie z ticków do T.
    /// Wynik: tablice o długości last-from+1, element k = świeca from+k.
    /// </summary>
    public static (DeltaBar[] Delta, CvdBar[] Cvd) Compute(Candle[] c, int from, int last, M1Bar[] m1, long firstTickSec, ChartInterval iv, SessionMode mode,
                                                          Instrument inst, CvdReset reset, ReplayEngine? engine, long noneAnchorSec = 0)
    {
        from = Math.Max(0, from);
        if (last < from || m1.Length == 0 || iv.IsTickBased) return ([], []);   // delta/CVD po M1 — świece V/T: etap B
        var cnt = last - from + 1;
        var delta = new DeltaBar[cnt]; var cvd = new CvdBar[cnt];

        var loc = new CandleLocator(iv, mode, inst);
        var off = new MarketTime.OffsetCursor(MarketTime.NewYork);
        var rthOpen = (int)inst.RthOpen.TotalSeconds;
        long Key(long t)
        {
            var local = t + off.At(t);
            if (reset == CvdReset.None) return 0;
            return M1Builder.FloorDiv(reset == CvdReset.RthOpen ? local - rthOpen : local + 6 * 3600, 86400);
        }

        var limit = engine is null ? long.MaxValue : engine.OpenMinuteSec;
        var partial = engine?.Partial;

        // początek sesji CVD, w której leży pierwsza liczona świeca
        var tFrom = c[from].Time;
        var idx = LowerBound(m1, reset == CvdReset.None ? Math.Min(tFrom, Math.Max(firstTickSec, noneAnchorSec)) : tFrom);
        var key0 = Key(idx < m1.Length ? m1[idx].Time : tFrom);
        for (var back = 0; reset != CvdReset.None && idx > 0 && back < 6000 && m1[idx - 1].Time >= firstTickSec && Key(m1[idx - 1].Time) == key0; back++) idx--;

        long running = 0; long curKey = long.MinValue;
        var j = from;
        var candleOpen = 0L; long dmax = 0, dmin = 0, candleClose = 0; var inCandle = -1;

        void Finish()
        {
            if (inCandle < 0) return;
            var close = candleClose;
            if (inCandle >= from && inCandle <= last)
            {
                delta[inCandle - from] = new DeltaBar(true, close - candleOpen, dmax, dmin);
                cvd[inCandle - from] = new CvdBar(true, candleOpen, Math.Max(Math.Max(candleOpen, close), candleOpen + dmax), Math.Min(Math.Min(candleOpen, close), candleOpen + dmin), close);
            }
            inCandle = -1;
        }

        bool Step(in M1Bar m)
        {
            if (m.Time < firstTickSec) return true;
            var k = Key(m.Time);
            if (k != curKey) { curKey = k; running = 0; }
            if (loc.TryStart(m.Time, out var st))
            {
                while (j <= last && c[j].Time < st) j++;
                if (j > last) { Finish(); return false; }
                if (c[j].Time == st)
                {
                    if (inCandle != j) { Finish(); inCandle = j; candleOpen = running; dmax = long.MinValue; dmin = long.MaxValue; }
                    var rel = running - candleOpen;
                    if (rel + m.DMax > dmax) dmax = rel + m.DMax;
                    if (rel + m.DMin < dmin) dmin = rel + m.DMin;
                }
            }
            running += m.Buy - m.Sell;
            if (inCandle >= 0 && loc.TryStart(m.Time, out var st2) && c[inCandle].Time == st2) candleClose = running;
            return true;
        }

        for (var i = idx; i < m1.Length; i++)
        {
            ref readonly var m = ref m1[i];
            if (m.Time >= limit) break;
            if (!Step(in m)) return (delta, cvd);
        }
        if (partial is { } p && engine is not null)
        {
            if (!Step(in p)) return (delta, cvd);
        }
        Finish();
        return (delta, cvd);
    }

    /// <summary>
    /// Delta i CVD świec V/T <paramref name="c"/>[from..last] z order flow zebranego przez <see cref="TickCandleBuilder"/> (kupno - sprzedaż agresora z transakcji świecy;
    /// transakcja podzielona na progu liczy się w obu świecach swoją częścią). CVD zeruje się według <paramref name="reset"/> po czasie otwarcia świecy
    /// (świeca przecinająca moment zerowania należy do sesji, w której się otworzyła); początek bufora (jeszcze nie doczytane starsze dni) liczy CVD od najstarszej świecy.
    /// <paramref name="noneAnchorIdx"/> = pierwsza świeca sumy dla <see cref="CvdReset.None"/>. Wynik jak w <see cref="Compute"/>: element k = świeca from+k.
    /// </summary>
    public static (DeltaBar[] Delta, CvdBar[] Cvd) ComputeTick(Candle[] c, int from, int last, TickCandleBuilder vt, Instrument inst, CvdReset reset, int noneAnchorIdx = 0)
    {
        from = Math.Max(0, from); last = Math.Min(last, Math.Min(vt.Count, c.Length) - 1);
        if (last < from) return ([], []);
        var cnt = last - from + 1;
        var delta = new DeltaBar[cnt]; var cvd = new CvdBar[cnt];
        var off = new MarketTime.OffsetCursor(MarketTime.NewYork);
        var rthOpen = (int)inst.RthOpen.TotalSeconds;
        long Key(long t)
        {
            if (reset == CvdReset.None) return 0;
            var local = t + off.At(t);
            return M1Builder.FloorDiv(reset == CvdReset.RthOpen ? local - rthOpen : local + 6 * 3600, 86400);
        }

        var start = from;
        if (reset == CvdReset.None) start = Math.Clamp(Math.Min(from, noneAnchorIdx), 0, from);
        else { var k0 = Key(c[from].Time); while (start > 0 && Key(c[start - 1].Time) == k0) start--; }

        long running = 0, curKey = long.MinValue;
        for (var i = start; i <= last; i++)
        {
            var k = Key(c[i].Time);
            if (k != curKey) { curKey = k; running = 0; }
            var b = vt.BarAt(i);
            if (b is null || b.Trades == 0) continue;
            var open = running;
            running += b.Buy - b.Sell;
            if (i < from) continue;
            delta[i - from] = new DeltaBar(true, b.Buy - b.Sell, b.DMax, b.DMin);
            cvd[i - from] = new CvdBar(true, open, Math.Max(Math.Max(open, running), open + b.DMax), Math.Min(Math.Min(open, running), open + b.DMin), running);
        }
        return (delta, cvd);
    }

    /// <summary>Średnia kroczoąca z zamknięć CVD (prosta), element k = świeca from+k; null/NaN tam, gdzie brakuje danych.</summary>
    public static double[] Sma(CvdBar[] cvd, int period)
    {
        var res = new double[cvd.Length];
        for (var i = 0; i < cvd.Length; i++)
        {
            res[i] = double.NaN;
            if (i + 1 < period) continue;
            double sum = 0; var ok = true;
            for (var k = i - period + 1; k <= i; k++) { if (!cvd[k].Has) { ok = false; break; } sum += cvd[k].Close; }
            if (ok) res[i] = sum / period;
        }
        return res;
    }

    private static int LowerBound(M1Bar[] a, long time)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (a[m].Time < time) lo = m + 1; else hi = m; }
        return lo;
    }
}
