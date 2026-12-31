using System.Text.Json.Serialization;
using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>Co pokazać: wszystkie bańki, tylko pochłonięte (Absorbed) albo wszystkie poza pochłoniętymi.</summary>
public enum BubbleShow { All, AbsorbedOnly, HideAbsorbed }

/// <summary>Wygląd bańki: Glossy (gradient + poświata), Flat (pełny kolor z jasną obwódką), Ring (blade wypełnienie + gruby pierścień).</summary>
public enum BubbleStyle { Glossy, Flat, Ring }

/// <summary>Los bańki po zakończeniu zlecenia: Watching = jeszcze nie rozstrzygnięte (rysowana jak zwykła), FollowedThrough = cena poszła dalej w stronę zlecenia, Absorbed = okno minęło bez takiego ruchu.</summary>
public enum BubbleState { Watching, FollowedThrough, Absorbed }

/// <summary>Order bubbles: zlecenia (serie transakcji jednej strony w odstępach do <see cref="AggregationMs"/>) o rozmiarze co najmniej <see cref="MinSize"/> jako bańki na wykresie.</summary>
public sealed class OrderBubbleSettings
{
    public const string DefaultBuy = "#26D68C";
    public const string DefaultSell = "#FF5260";

    public bool Enabled { get; set; }

    // ── filtr (wykrywanie) ──
    public int MinSize { get; set; } = 200;
    /// <summary>Największy odstęp między kolejnymi transakcjami tej samej strony, które tworzą jedno zlecenie [ms]; 0 = tylko identyczne znaczniki czasu.</summary>
    public int AggregationMs { get; set; } = 5;

    // ── absorpcja (wykrywanie) ──
    public bool DetectAbsorption { get; set; } = true;
    public int AbsorbTicks { get; set; } = 4;
    public int AbsorbSeconds { get; set; } = 10;
    public BubbleShow ShowMode { get; set; } = BubbleShow.All;

    // ── wygląd ──
    public BubbleStyle Style { get; set; } = BubbleStyle.Glossy;
    public int MinRadius { get; set; } = 5;
    public int MaxRadius { get; set; } = 28;
    /// <summary>Krycie 0–255.</summary>
    public int Opacity { get; set; } = 170;
    public bool CenterOnBar { get; set; } = true;
    public bool ShowText { get; set; } = true;
    /// <summary>W replayu: biały pierścień na bańkach, które skończyły się w ciągu tylu sekund przed T, i na otwartej grupie (0 = wyłączone).</summary>
    public int NewestSeconds { get; set; } = 10;
    public int LineCount { get; set; } = 3;
    /// <summary>Kolory kupna/sprzedaży (HEX; null = domyślne).</summary>
    public string? BuyColor { get; set; } = DefaultBuy;
    public string? SellColor { get; set; } = DefaultSell;
    /// <summary>History: bańki tylko dla ticków od granicy (replay: od T wstecz); domyślnie 4 godziny.</summary>
    public HistorySpan History { get; set; } = HistorySpan.Hours(4);

    public void Normalize()
    {
        History ??= HistorySpan.Hours(4); History.Normalize();
        MinSize = Math.Clamp(MinSize, 1, 10_000_000);
        AggregationMs = Math.Clamp(AggregationMs, 0, 10_000);
        AbsorbTicks = Math.Clamp(AbsorbTicks, 1, 1000);
        AbsorbSeconds = Math.Clamp(AbsorbSeconds, 1, 600);
        if (!Enum.IsDefined(ShowMode)) ShowMode = BubbleShow.All;
        if (!Enum.IsDefined(Style)) Style = BubbleStyle.Glossy;
        MinRadius = Math.Clamp(MinRadius, 2, 60); MaxRadius = Math.Clamp(MaxRadius, MinRadius, 120);
        Opacity = Math.Clamp(Opacity, 20, 255);
        NewestSeconds = Math.Clamp(NewestSeconds, 0, 3600);
        LineCount = Math.Clamp(LineCount, 0, 10);
        BuyColor = ProfileColor.Normalize(BuyColor); SellColor = ProfileColor.Normalize(SellColor);
    }

    /// <summary>Podpis ustawień wpływających na wykrywanie (cache); ustawienia wyglądu go nie zmieniają, więc nie powodują ponownego skanu.</summary>
    public int Signature() => HashCode.Combine(MinSize, AggregationMs, DetectAbsorption, AbsorbTicks, AbsorbSeconds);

    [JsonIgnore] public bool Any => Enabled;
}

/// <summary>Bańka na wykresie: zlecenie (seria transakcji jednej strony). <c>IsOpen</c> = grupa jeszcze się nie zakończyła na chwili T.</summary>
public readonly record struct OrderBubble(long StartUs, long LastUs, long Size, double AvgPrice, bool Buy, BubbleState State, bool IsOpen);

/// <summary>
/// Wykrywanie Order bubbles z ticków: kolejne transakcje tej samej strony (agresora) z odstępem do ostatniej transakcji grupy ≤ AggregationMs tworzą jedno zlecenie
/// (cena = VWAP, rozmiar = suma). Grupa kończy się transakcją przeciwnej strony albo po odstępie. Zlecenia o rozmiarze ≥ MinSize są bańkami; jeszcze otwarta grupa też, jeśli już ma tyle.
/// Absorpcja: po zakończeniu bańki obserwujemy transakcje z czasem większym niż jej ostatnia, do <c>Last + AbsorbSeconds</c>. Ruch w stronę zlecenia (kupno: max − VWAP, sprzedaż: VWAP − min)
/// o co najmniej AbsorbTicks ticków = FollowedThrough od razu; okno bez takiego ruchu = Absorbed. W replayu okno „mija” dopiero, gdy czas replaya je minie.
/// Skan jest wznawialny (jak <see cref="PowerTrades.Scan"/>): każda klatka dokłada tylko nowe ticki, wynik jest identyczny z jednorazowym przebiegiem. Tylko ticki z czasem &lt; toUs.
/// </summary>
public static class OrderBubbles
{
    /// <summary>Podpis skanu: ustawienia wykrywania i tick (inny podpis = skan do wyrzucenia).</summary>
    public static int SigOf(OrderBubbleSettings s, double tickSize) => HashCode.Combine(s.Signature(), tickSize);

    /// <summary>Jednorazowe wykrywanie od <paramref name="fromUs"/> do <paramref name="toUs"/> (wyłącznie); <paramref name="nowUs"/> = czas replaya (okna absorpcji, które minęły przed nim, są rozstrzygnięte).</summary>
    public static List<OrderBubble> Detect(TickDay td, long fromUs, long toUs, long nowUs, OrderBubbleSettings s, double tickSize)
    {
        var sc = new Scan(td, fromUs);
        Advance(sc, toUs, s, tickSize);
        return sc.Snapshot(toUs, nowUs, s);
    }

    /// <summary>Zlecenie zakończone (albo, dla Watching, jeszcze obserwowane) z dopisanym stanem śledzenia absorpcji.</summary>
    internal sealed class Done
    {
        public long StartUs, LastUs, Size; public double AvgPrice; public bool Buy;
        public bool Followed; public double Max = double.MinValue, Min = double.MaxValue;
    }

    public sealed class Scan
    {
        public TickDay Td { get; }
        internal int Next;
        /// <summary>Granica przeskanowanych ticków (wyłącznie): ticki o czasie &lt; ScannedToUs zostały zobaczone.</summary>
        public long ScannedToUs { get; internal set; }
        public int Sig { get; internal set; } = int.MinValue;
        /// <summary>Liczba ticków przeskanowanych tym obiektem (testy, pomiary).</summary>
        public int Scanned { get; internal set; }
        internal readonly List<Done> Finished = [];
        internal readonly List<Done> Watch = [];
        // otwarta grupa
        internal bool Open; internal bool OBuy; internal long OStart, OLast, OSize; internal double OPv;
        private List<OrderBubble>? _snap; private long _snapTo = long.MinValue, _snapNow = long.MinValue; private int _snapSig, _snapCount = -1;

        public Scan(TickDay td, long fromUs) { Td = td; Next = LowerBound(td, fromUs); ScannedToUs = fromUs; }

        /// <summary>Bańki na chwilę: zakończone + otwarta grupa (jeśli ma ≥ MinSize). Ostatni wynik jest pamiętany (przewijanie nie liczy nic).</summary>
        public List<OrderBubble> Snapshot(long toUs, long nowUs, OrderBubbleSettings s)
        {
            var sig = s.Signature();
            if (_snap is not null && _snapTo == toUs && _snapNow == nowUs && _snapSig == sig && _snapCount == Scanned) return _snap;
            var res = new List<OrderBubble>(Finished.Count + 1);
            var absorb = s.DetectAbsorption;
            var winUs = s.AbsorbSeconds * 1_000_000L;
            var seenTo = ScannedToUs;
            foreach (var b in Finished) res.Add(Make(b, absorb, winUs, nowUs, seenTo));
            if (Open && OSize >= s.MinSize)
            {
                var effNow = Math.Min(nowUs, seenTo - 1);
                var aggUs = s.AggregationMs * 1000L;
                var avg = OPv / OSize;
                if (effNow - OLast > aggUs)
                {
                    // grupa już na pewno skończona (czas minął, tylko nie przyszła jeszcze następna transakcja): okno absorpcji liczy się od jej ostatniej transakcji
                    var d = new Done { StartUs = OStart, LastUs = OLast, Size = OSize, AvgPrice = avg, Buy = OBuy };
                    res.Add(Make(d, absorb, winUs, nowUs, seenTo));
                }
                else res.Add(new OrderBubble(OStart, OLast, OSize, avg, OBuy, BubbleState.Watching, true));
            }
            _snap = res; _snapTo = toUs; _snapNow = nowUs; _snapSig = sig; _snapCount = Scanned;
            return res;
        }

        private static OrderBubble Make(Done b, bool absorb, long winUs, long nowUs, long seenTo)
        {
            var st = BubbleState.Watching;
            if (absorb)
            {
                if (b.Followed) st = BubbleState.FollowedThrough;
                else
                {
                    var winEnd = b.LastUs + winUs;
                    if (winEnd < nowUs && winEnd < seenTo) st = BubbleState.Absorbed;
                }
            }
            return new OrderBubble(b.StartUs, b.LastUs, b.Size, b.AvgPrice, b.Buy, st, false);
        }
    }

    /// <summary>Dokłada do <paramref name="sc"/> ticki o czasie &lt; <paramref name="toUs"/>.</summary>
    public static void Advance(Scan sc, long toUs, OrderBubbleSettings s, double tickSize)
    {
        var td = sc.Td;
        sc.Sig = SigOf(s, tickSize);
        var end = LowerBound(td, toUs);
        if (toUs > sc.ScannedToUs) sc.ScannedToUs = toUs;
        if (sc.Next >= end) return;
        var from = sc.Next;
        var aggUs = s.AggregationMs * 1000L;
        var winUs = s.AbsorbSeconds * 1_000_000L;
        var need = s.AbsorbTicks * tickSize - tickSize * 0.01;
        for (var r = from; r < end; r++)
        {
            var side = td.Aggressor[r];
            if (side != TickDay.AggrBuy && side != TickDay.AggrSell) continue;
            long t = td.TimeUs[r]; var p = td.Price[r]; var v = td.Volume[r];
            var buy = side == TickDay.AggrBuy;
            if (sc.Open && (buy != sc.OBuy || t - sc.OLast > aggUs))
            {
                Finish(sc, s);
                sc.Open = false;
            }
            if (!sc.Open) { sc.Open = true; sc.OBuy = buy; sc.OStart = t; sc.OSize = 0; sc.OPv = 0; }
            sc.OLast = t; sc.OSize += v; sc.OPv += p * v;
            if (s.DetectAbsorption && sc.Watch.Count > 0) Observe(sc, t, p, winUs, need);
        }
        sc.Scanned += end - from;
        sc.Next = end;
    }

    private static void Finish(Scan sc, OrderBubbleSettings s)
    {
        if (sc.OSize < s.MinSize) return;
        var d = new Done { StartUs = sc.OStart, LastUs = sc.OLast, Size = sc.OSize, AvgPrice = sc.OPv / sc.OSize, Buy = sc.OBuy };
        sc.Finished.Add(d);
        if (s.DetectAbsorption) sc.Watch.Add(d);
    }

    /// <summary>Transakcja (czas t, cena p) dla obserwowanych baniek: tylko t &gt; ostatnia transakcja bańki i t ≤ koniec okna; po oknie bańka wypada z obserwacji.</summary>
    private static void Observe(Scan sc, long t, double p, long winUs, double need)
    {
        var w = sc.Watch;
        for (var i = w.Count - 1; i >= 0; i--)
        {
            var b = w[i];
            if (t <= b.LastUs) continue;
            if (t > b.LastUs + winUs) { w.RemoveAt(i); continue; }      // okno minęło bez ruchu = Absorbed (wynika ze stanu czasu)
            if (p > b.Max) b.Max = p; if (p < b.Min) b.Min = p;
            var move = b.Buy ? b.Max - b.AvgPrice : b.AvgPrice - b.Min;
            if (move >= need) { b.Followed = true; w.RemoveAt(i); }
        }
    }

    private static int LowerBound(TickDay td, long us)
    {
        int lo = 0, hi = td.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (td.TimeUs[m] < us) lo = m + 1; else hi = m; }
        return lo;
    }
}

/// <summary>Czysta logika rysowania baniek (testowalna bez WPF): promień, napis rozmiaru.</summary>
public static class BubbleMarker
{
    /// <summary>Promień [px]: refMax = max(największy rozmiar widocznych, MinSize×4); k = sqrt((size−MinSize)/(refMax−MinSize)).</summary>
    public static double Radius(long size, long maxSize, OrderBubbleSettings s)
    {
        var refMax = Math.Max(maxSize, s.MinSize * 4L);
        var k = Math.Sqrt(Math.Max(0, size - s.MinSize) / (double)Math.Max(1, refMax - s.MinSize));
        return s.MinRadius + (s.MaxRadius - s.MinRadius) * Math.Min(1, k);
    }

    /// <summary>12k, 1.2k, 120.</summary>
    public static string SizeText(long size)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (size >= 10_000) return (size / 1000.0).ToString("0", inv) + "k";
        if (size >= 1000) return (size / 1000.0).ToString("0.0", inv) + "k";
        return size.ToString(inv);
    }

    /// <summary>Czy bańka przechodzi filtr trybu pokazywania.</summary>
    public static bool Visible(BubbleShow mode, BubbleState st) => mode switch
    {
        BubbleShow.AbsorbedOnly => st == BubbleState.Absorbed,
        BubbleShow.HideAbsorbed => st != BubbleState.Absorbed,
        _ => true,
    };
}
