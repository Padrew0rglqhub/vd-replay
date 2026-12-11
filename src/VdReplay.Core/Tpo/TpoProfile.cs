using VdReplay.Core.Charting;

namespace VdReplay.Core.Tpo;

/// <summary>Litera TPO (§7.1.4 TPOChartLetter): znak z alfabetu 52 liter, numer świecy w profilu, kierunek świecy, flagi, migrating POC.</summary>
public struct TpoLetter
{
    public byte Letter;
    public int Bar;
    public TpoDir Dir;
    public TpoLetterType Type;
    public bool MigPoc;

    public readonly char Char => TpoProfile.Alphabet[Letter];
}

/// <summary>
/// Jeden profil TPO (§7.1.4 TPOChartItem): wiersze cen z literami świec i statystyki (§7.1.6). Ceny trzymane jako poziomy kroku: cena = poziom × <see cref="Inc"/>.
/// Budowa z gotowych świec — profil bieżący jest budowany od nowa po każdej zmianie świecy (wynik ten sam co „usuń litery bieżącej świecy i dodaj ponownie”).
/// </summary>
public sealed class TpoProfile
{
    public const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    public const int OverloadLimit = 5000;

    public long From, To;
    /// <summary>Zakres świec źródłowych (indeksy w tablicy świec wykresu, włącznie).</summary>
    public int First, Last;
    public int Bars => Last - First + 1;
    public TpoState State;
    public bool PocRay;
    public int StartLetter;
    public long UndoAt = -1;
    /// <summary>Numer wersji (nowy przy każdej przebudowie) — klucz pamięci podręcznej rysunku.</summary>
    public int Version;

    public double Tick, Inc;
    public int Step;
    public int MinLvl, MaxLvl;
    /// <summary>Wiersze: indeks = poziom − <see cref="MinLvl"/>; pusty wiersz (luka cenowa między świecami) = lista pusta.</summary>
    public List<TpoLetter>[] Rows = [];
    /// <summary>Czas początku każdej świecy profilu (indeks = numer świecy w profilu).</summary>
    public long[] BarTimes = [];
    /// <summary>Poziom migrating POC po każdej świecy (indeks = numer świecy).</summary>
    public int[] MigratingPoc = [];

    public bool Overloaded;
    public int OpenLvl, CloseLvl;
    public TpoDir Direction;
    public double High = double.MinValue, Low = double.MaxValue;
    public int Tpo, PocLvl, MidLvl, VahLvl, ValLvl, PocCount, TpoUp, TpoDown, Rf, BaseWidth;
    public bool HasVa;
    public List<int> Singles = [];
    public int IbHighLvl = int.MinValue, IbLowLvl = int.MaxValue, IbBars;
    public long Volume, IbVolume;

    public bool HasIb => IbHighLvl != int.MinValue;
    public double Price(int lvl) => lvl * Inc;
    public double Poc => Price(PocLvl);
    public double Mid => Price(MidLvl);
    public double Vah => HasVa ? Price(VahLvl) : 0;
    public double Val => HasVa ? Price(ValLvl) : 0;
    public double Open => Price(OpenLvl);
    public double Close => Price(CloseLvl);
    public double Range => (MaxLvl - MinLvl) * Inc;
    public double VaRange => Vah - Val;
    public double IbHigh => HasIb ? Price(IbHighLvl) : double.NaN;
    public double IbLow => HasIb ? Price(IbLowLvl) : double.NaN;
    public double IbRange => HasIb ? (IbHighLvl - IbLowLvl) * Inc : double.NaN;
    public double IbMid => HasIb ? (IbHigh + IbLow) / 2 : double.NaN;
    public int RowCount(int lvl) => lvl < MinLvl || lvl > MaxLvl ? 0 : Rows[lvl - MinLvl].Count;
    public List<TpoLetter>? Row(int lvl) => lvl < MinLvl || lvl > MaxLvl ? null : Rows[lvl - MinLvl];

    /// <summary>Poziom ceny (zaokrąglenie do wielokrotności kroku, połówki od zera).</summary>
    public static int Level(double price, double inc) => (int)Math.Round(price / inc, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Buduje profil ze świec <paramref name="first"/>..<paramref name="last"/> (§7.1.6): litery, flagi, migrating POC, IB, potem statystyki.
    /// <paramref name="ibSeconds"/> = długość Initial Balance; <paramref name="vaPercent"/> = Value Area w procentach.
    /// </summary>
    public static TpoProfile Build(Candle[] c, int first, int last, double tick, int step, int vaPercent, long ibSeconds, int startLetter = 0)
    {
        var p = new TpoProfile { First = first, Last = last, Tick = tick, Step = Math.Max(1, step), StartLetter = startLetter };
        p.Inc = tick * p.Step;
        var n = last - first + 1;
        p.BarTimes = new long[Math.Max(0, n)];
        p.MigratingPoc = new int[Math.Max(0, n)];
        if (n <= 0) return p;
        int lo = int.MaxValue, hi = int.MinValue;
        for (var i = first; i <= last; i++)
        {
            lo = Math.Min(lo, Level(c[i].Low, p.Inc)); hi = Math.Max(hi, Level(c[i].High, p.Inc));
            p.High = Math.Max(p.High, c[i].High); p.Low = Math.Min(p.Low, c[i].Low);
        }
        p.MinLvl = lo; p.MaxLvl = hi;
        if ((long)hi - lo + 1 > OverloadLimit) { p.Overloaded = true; p.BarTimes = []; return p; }
        p.Rows = new List<TpoLetter>[hi - lo + 1];
        for (var r = 0; r < p.Rows.Length; r++) p.Rows[r] = [];
        var letter = ((startLetter % TpoSettings.Letters) + TpoSettings.Letters) % TpoSettings.Letters;
        var t0 = c[first].Time;
        int curLo = int.MaxValue, curHi = int.MinValue;
        for (var i = first; i <= last; i++)
        {
            ref readonly var k = ref c[i];
            var bar = i - first;
            p.BarTimes[bar] = k.Time;
            int l = Level(k.Low, p.Inc), h = Level(k.High, p.Inc), o = Level(k.Open, p.Inc), cl = Level(k.Close, p.Inc), mid = Level((k.High + k.Low) / 2, p.Inc);
            var dir = cl > o ? TpoDir.Up : o > cl ? TpoDir.Down : TpoDir.None;
            bool isFirst = i == first, isLast = i == last;
            for (var lv = l; lv <= h; lv++)
            {
                TpoLetterType type;
                if (isFirst && lv == o) type = TpoLetterType.OpenOfProfile | TpoLetterType.OpenOfBar;
                else if (isLast && lv == cl) type = TpoLetterType.CloseOfProfile | TpoLetterType.CloseOfBar;
                else
                {
                    type = TpoLetterType.None;
                    if (lv == o) type |= TpoLetterType.OpenOfBar;
                    if (lv == cl) type |= TpoLetterType.CloseOfBar;
                    if (lv == mid) type |= TpoLetterType.Halfback;
                }
                var row = p.Rows[lv - lo];
                if (row.Count >= OverloadLimit) { p.Overloaded = true; return p; }
                row.Add(new TpoLetter { Letter = (byte)letter, Bar = bar, Dir = dir, Type = type });
            }
            curLo = Math.Min(curLo, l); curHi = Math.Max(curHi, h);
            letter = (letter + 1) % TpoSettings.Letters;
            // migrating POC stanu po tej świecy: wiersz o największej liczbie liter najbliższy środka (remis odległości → niższa cena)
            var midNow = MidLevel(curHi, curLo);
            int best = int.MinValue, bestCount = -1;
            for (var lv = curLo; lv <= curHi; lv++)
            {
                var cnt = p.Rows[lv - lo].Count;
                if (cnt > bestCount || (cnt == bestCount && Math.Abs(lv - midNow) < Math.Abs(best - midNow))) { best = lv; bestCount = cnt; }
            }
            p.MigratingPoc[bar] = best;
            var br = p.Rows[best - lo];
            if (br.Count > 0) { var x = br[^1]; x.MigPoc = true; br[^1] = x; }
            // Initial Balance
            if (k.Time - t0 < ibSeconds)
            {
                p.IbHighLvl = Math.Max(p.IbHighLvl, h); p.IbLowLvl = Math.Min(p.IbLowLvl, l);
                p.IbVolume += k.Volume; p.IbBars = bar + 1;
            }
            p.Volume += k.Volume;
        }
        p.OpenLvl = Level(c[first].Open, p.Inc); p.CloseLvl = Level(c[last].Close, p.Inc);
        p.Direction = p.CloseLvl > p.OpenLvl ? TpoDir.Up : p.OpenLvl > p.CloseLvl ? TpoDir.Down : TpoDir.None;
        p.Rf = RotationFactor(c, first, last);
        p.Recalculate(vaPercent);
        return p;
    }

    /// <summary>Środek zakresu poziomów: round((max+min)/2), połówki od zera.</summary>
    public static int MidLevel(int hi, int lo) => (int)Math.Round((hi + (double)lo) / 2, MidpointRounding.AwayFromZero);

    /// <summary>Rotation Factor: od drugiej świecy +1/−1 za wyższe/niższe High i +1/−1 za wyższe/niższe Low (równe = 0).</summary>
    public static int RotationFactor(Candle[] c, int first, int last)
    {
        var rf = 0;
        for (var i = first + 1; i <= last; i++)
        {
            rf += Math.Sign(c[i].High - c[i - 1].High);
            rf += Math.Sign(c[i].Low - c[i - 1].Low);
        }
        return rf;
    }

    /// <summary>Statystyki po zbudowaniu (§7.1.6): TPO, MidPoint, POC (remis → najbliżej MidPoint, potem niższa), Value Area (remis sąsiadów → oba), Singles, TPO Up/Down.</summary>
    public void Recalculate(int vaPercent)
    {
        Tpo = 0; BaseWidth = 0;
        foreach (var r in Rows) { Tpo += r.Count; BaseWidth = Math.Max(BaseWidth, r.Count); }
        MidLvl = MidLevel(MaxLvl, MinLvl);
        // POC
        var best = int.MinValue; var bestCount = -1;
        for (var lv = MinLvl; lv <= MaxLvl; lv++)
        {
            var cnt = RowCount(lv);
            if (cnt > bestCount || (cnt == bestCount && Math.Abs(lv - MidLvl) < Math.Abs(best - MidLvl))) { best = lv; bestCount = cnt; }
        }
        PocLvl = best; PocCount = Math.Max(0, bestCount);
        // wiersze z literami, malejąco po cenie
        var rows = new List<int>();
        for (var lv = MaxLvl; lv >= MinLvl; lv--) if (RowCount(lv) > 0) rows.Add(lv);
        var va = ValueArea(rows.Select(RowCount).ToArray(), rows.IndexOf(PocLvl), (int)Math.Round(Tpo * vaPercent / 100.0, MidpointRounding.AwayFromZero));
        HasVa = va.Ok;
        VahLvl = va.Ok ? rows[va.Up] : 0; ValLvl = va.Ok ? rows[va.Down] : 0;
        // Singles: kierunek profilu decyduje, od której strony szukamy
        Singles = SinglePrints(Direction == TpoDir.Up ? Enumerable.Reverse(rows).ToList() : rows, RowCount);
        TpoUp = TpoDown = 0;
        foreach (var lv in rows) { if (lv > PocLvl) TpoUp += RowCount(lv); else if (lv < PocLvl) TpoDown += RowCount(lv); }
    }

    /// <summary>
    /// Value Area na liście wierszy posortowanej malejąco po cenie (<paramref name="counts"/> = liczby liter): od POC dołączany większy z sąsiadów (górny = indeks−1,
    /// dolny = indeks+1, poza listą = 0), przy remisie oba, aż suma ≥ <paramref name="target"/>. Zwraca indeksy górnej i dolnej granicy.
    /// </summary>
    public static (bool Ok, int Up, int Down) ValueArea(int[] counts, int poc, int target)
    {
        if (poc < 0 || poc >= counts.Length) return (false, 0, 0);
        int up = poc, dn = poc, sum = counts[poc];
        while (sum < target)
        {
            var cu = up - 1 >= 0 ? counts[up - 1] : 0;
            var cd = dn + 1 < counts.Length ? counts[dn + 1] : 0;
            if (up - 1 < 0 && dn + 1 >= counts.Length) break;
            if (cu > cd) { up--; sum += cu; }
            else if (cd > cu) { dn++; sum += cd; }
            else
            {
                if (up - 1 >= 0) { up--; sum += cu; }
                if (dn + 1 < counts.Length) { dn++; sum += cd; }
            }
        }
        return (true, up, dn);
    }

    /// <summary>
    /// Single prints (§7.1.6): na wierszach w kolejności <paramref name="ordered"/> (rosnąco dla profilu Up, malejąco dla Down/None) — między pierwszym a ostatnim
    /// wierszem z &gt; 1 literą każdy ciąg kolejnych wierszy z dokładnie 1 literą to jedna cena (pierwsza ciągu). Brzegi profilu się nie liczą.
    /// </summary>
    public static List<int> SinglePrints(List<int> ordered, Func<int, int> count)
    {
        var res = new List<int>();
        var a = ordered.FindIndex(l => count(l) > 1); var b = ordered.FindLastIndex(l => count(l) > 1);
        if (a < 0 || b <= a) return res;
        var inRun = false;
        for (var i = a; i < b; i++)
        {
            var single = count(ordered[i]) == 1;
            if (single && !inRun) res.Add(ordered[i]);
            inRun = single;
        }
        return res;
    }

    /// <summary>Numer świecy profilu (0..Bars-1), do której należy czas <paramref name="t"/> (ostatnia o początku ≤ t); -1 przed profilem.</summary>
    public int BarAt(long t)
    {
        var i = Array.BinarySearch(BarTimes, t);
        return i >= 0 ? i : ~i - 1;
    }

    /// <summary>Szerokość profilu w komórkach wg trybu (§7.1.10): Standard = max liter w wierszu, Split = liczba świec, złożenia = świece + Standard + 1.</summary>
    public int WidthCells => State switch
    {
        TpoState.Split => Bars,
        TpoState.StandardAndSplit or TpoState.SplitAndStandard => Bars + BaseWidth + 1,
        _ => BaseWidth,
    };
}
