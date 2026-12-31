using System.Globalization;
using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>Kolor rodziny poziomu na wykresie Flow map.</summary>
public enum FlowColor { Day, Value, Cw, Overnight, Asia, London, Ny, Plan }

/// <summary>Grupa odchylenia delty: pasma ceny o wyjątkowo dużej delcie (jedna strona) połączone w grupę; <see cref="Contrib"/> = świece (minuty), które ją zbudowały.</summary>
public sealed class FlowGroup
{
    public double Lo, Hi, Delta;
    public int Sign;
    public List<FlowContrib> Contrib = [];
    /// <summary>T = uwięzieni: kupujący, gdy cena zeszła pod grupę; sprzedający, gdy wyszła nad nią.</summary>
    public bool Trapped(double last) => Sign > 0 ? last < Lo : last > Hi;
}

public readonly record struct FlowContrib(long Time, double Share);

/// <summary>Zakończony profil (poprzedni dzień RTH, poprzedni tydzień, bieżący tydzień): OHLC, VAH/POC/VAL i struktura (strefy małego wolumenu, single prints).</summary>
public sealed class FlowFin
{
    public double O, H, L, C, Vah, Poc, Val;
    public bool Has;
    public long StartSec;
    public List<(double Lo, double Hi)> Lva = [], Sp = [];
}

public sealed class FlowLevel
{
    public double Price;
    public string Name = "";
    public int Rank;
    public FlowColor Color;
    /// <summary>Początek linii (s UTC); -1 = bez linii (VWAP-y: kropki, tylko etykieta).</summary>
    public long StartSec = -1;
    public bool ZoneSrc, Plan;
}

public sealed class FlowZone
{
    public double Lo, Hi;
    public int Base, Holds, Abs, Score;
    public bool Flipped, Travel;
    public List<string> Why = [];
    /// <summary>1 = opór (nad ceną), -1 = wsparcie (pod ceną), 0 = cena wewnątrz (IN).</summary>
    public int Side;
    public string Tag = "";
}

/// <summary>Minuta do oceny stref: wysokość, niska, zamknięcie, delta i średnia |delty| z ostatnich 30 minut (z tą włącznie).</summary>
public readonly record struct FlowBar(long Time, double High, double Low, double Close, double Delta, double AvgAbsDelta);

public sealed class FlowTag
{
    public FlowLevel Best = null!;
    public List<FlowLevel> Extras = [];
    public int Rest;
}

/// <summary>Czysta logika Flow map (bez wejścia/wyjścia): grupy odchyleń, kontrybutorzy, profile zakończone, strefy z gwiazdkami, tagi poziomów.</summary>
public static class FlowLogic
{
    private const double Eps = 1e-9;
    private static readonly string[] ExtremeNames = ["ONH", "ONL", "PDH", "PDL", "PWH", "PWL", "Asia IBH", "Asia IBL", "LDN IBH", "LDN IBL", "NY IBH", "NY IBL"];

    public static string Fmt(double v) => v.ToString("+#,0;-#,0;0", CultureInfo.InvariantCulture);

    // ───────────────────────── grupy odchyleń ─────────────────────────
    /// <summary>Pasma ceny (<see cref="FlowMapSettings.OutlierRowPts"/>) o |delta| &gt;= mult × średnia |delta| pasm, sklejone gdy ta sama strona i bliżej niż MergePts; najsilniejsze (|delta| &gt;= MinDelta) pierwsze.</summary>
    public static List<FlowGroup> Groups(IReadOnlyList<FpLevel> levels, double tick, FlowMapSettings s, bool quiet)
    {
        var res = new List<FlowGroup>();
        if (levels.Count == 0 || quiet) return res;
        var orp = s.OutlierRowPts > 0 ? s.OutlierRowPts : 1;
        var bands = new SortedDictionary<long, double>();
        foreach (var l in levels)
        {
            var key = (long)Math.Floor(l.Idx * tick / orp + Eps);
            bands[key] = bands.GetValueOrDefault(key) + (l.Buy - l.Sell);
        }
        var mean = bands.Values.Average(Math.Abs);
        if (mean <= 0) return res;
        FlowGroup? cur = null;
        foreach (var (key, d) in bands)
        {
            if (Math.Abs(d) < s.OutlierMult * mean) continue;
            var sg = d > 0 ? 1 : -1; var lo = key * orp;
            if (cur is not null && cur.Sign == sg && lo - cur.Hi <= s.MergePts + Eps) { cur.Hi = lo + orp; cur.Delta += d; }
            else res.Add(cur = new FlowGroup { Lo = lo, Hi = lo + orp, Delta = d, Sign = sg });
        }
        return res.Where(g => Math.Abs(g.Delta) >= s.MinDelta).OrderByDescending(g => Math.Abs(g.Delta)).Take(Math.Max(0, s.MaxOutliers)).ToList();
    }

    /// <summary>Dla każdej grupy minuty o udziale w jej delcie &gt;= MinSharePct (najwięksi, max MaxContrib albo 3).</summary>
    public static void Contributors(List<FlowGroup> groups, IEnumerable<FootprintBar> minutes, double tick, FlowMapSettings s)
    {
        if (groups.Count == 0) return;
        var per = groups.Select(_ => new Dictionary<long, double>()).ToList();
        foreach (var bar in minutes)
            foreach (var l in bar.Levels)
            {
                var price = l.Idx * tick;
                for (var gi = 0; gi < groups.Count; gi++)
                    if (price >= groups[gi].Lo - Eps && price < groups[gi].Hi - Eps) per[gi][bar.Time] = per[gi].GetValueOrDefault(bar.Time) + (l.Buy - l.Sell);
            }
        var keep = Math.Max(3, s.MaxContrib);
        for (var gi = 0; gi < groups.Count; gi++)
        {
            var g = groups[gi]; g.Contrib = [];
            if (g.Delta == 0) continue;
            g.Contrib = per[gi].Select(p => new FlowContrib(p.Key, p.Value / g.Delta)).Where(c => c.Share * 100 >= s.MinSharePct)
                .OrderByDescending(c => c.Share).ThenBy(c => c.Time).Take(keep).ToList();
        }
    }

    // ───────────────────────── profil zakończony ─────────────────────────
    private static int Row(double price, double rp) => (int)Math.Floor(price / rp + Eps);

    /// <summary>OHLC z minut, VAH/POC/VAL z poziomów (tick), strefy małego wolumenu i single prints na wierszach RowPts. Has=false, gdy za mało danych.</summary>
    public static FlowFin Finish(FootprintBar? bar, M1Bar[] m1, double tick, FlowMapSettings s, long startSec)
    {
        var f = new FlowFin();
        if (bar is null || bar.Levels.Length < 3 || m1.Length == 0) return f;
        var rp = s.RowPts > 0 ? s.RowPts : 5;
        var vol = new SortedDictionary<int, double>();
        foreach (var l in bar.Levels) { var r = Row(l.Idx * tick, rp); vol[r] = vol.GetValueOrDefault(r) + l.Volume; }
        var p = VolumeProfile.Build(bar, VaField.Volume, 1, 70);
        if (p.Poc < 0) return f;
        f.Vah = p.Idx[p.Vah] * tick; f.Poc = p.Idx[p.Poc] * tick; f.Val = p.Idx[p.Val] * tick;
        f.O = m1[0].Open; f.C = m1[^1].Close; f.H = m1.Max(b => b.High); f.L = m1.Min(b => b.Low); f.Has = true; f.StartSec = startSec;

        var r0 = vol.Keys.First(); var r1 = vol.Keys.Last(); var n = r1 - r0 + 1;
        var v = new double[n];
        foreach (var (r, x) in vol) v[r - r0] = x;
        var tpo = new int[n]; var lastPer = new Dictionary<int, long>();
        foreach (var b in m1)
        {
            var per = b.Time / 1800;
            for (var r = Math.Max(r0, Row(b.Low, rp)); r <= Math.Min(r1, Row(b.High, rp)); r++)
                if (!lastPer.TryGetValue(r, out var lp) || lp != per) { lastPer[r] = per; tpo[r - r0]++; }
        }
        var sm = new double[n];
        for (var i = 0; i < n; i++)
        {
            double sum = v[i]; var k = 1;
            if (i > 0) { sum += v[i - 1]; k++; }
            if (i < n - 1) { sum += v[i + 1]; k++; }
            sm[i] = sum / k;
        }
        var run = -1;
        for (var i = 0; i <= n; i++)
        {
            var isL = false;
            if (i < n)
            {
                double ma = 0, mb = 0;
                for (var j = 1; j <= 20; j++) { if (i + j < n) ma = Math.Max(ma, sm[i + j]); if (i - j >= 0) mb = Math.Max(mb, sm[i - j]); }
                isL = ma > 0 && mb > 0 && sm[i] <= s.LvaPct * Math.Min(ma, mb);
            }
            if (isL && run < 0) run = i;
            if (!isL && run >= 0) { if (i - run >= 2 && (i - run) * rp <= s.MaxZoneW) f.Lva.Add(((r0 + run) * rp, (r0 + i) * rp)); run = -1; }
        }
        var cmax = tpo.Max(); var spc = Math.Max(1, (int)Math.Round(cmax * 0.05));
        run = -1;
        for (var i = 0; i <= n; i++)
        {
            var isS = i < n && tpo[i] > 0 && tpo[i] <= spc;
            if (isS && run < 0) run = i;
            if (!isS && run >= 0) { if (i - run >= 2 && (i - run) * rp <= s.MaxZoneW) f.Sp.Add(((r0 + run) * rp, (r0 + i) * rp)); run = -1; }
        }
        return f;
    }

    /// <summary>VAH/POC/VAL z poziomów footprintu (tick), bez struktury — dla tygodnia bieżącego i Globex.</summary>
    public static (double Vah, double Poc, double Val)? Value(FootprintBar? bar, double tick)
    {
        if (bar is null || bar.Levels.Length < 3) return null;
        var p = VolumeProfile.Build(bar, VaField.Volume, 1, 70);
        return p.Poc < 0 ? null : (p.Idx[p.Vah] * tick, p.Idx[p.Poc] * tick, p.Idx[p.Val] * tick);
    }

    // ───────────────────────── poziomy użytkownika ─────────────────────────
    public static List<(double Price, string Label)> ParseExtra(string? text)
    {
        var res = new List<(double, string)>();
        foreach (var part in (text ?? "").Split(','))
        {
            var pt = part.Trim();
            if (pt.Length == 0) continue;
            var sp = pt.IndexOf(' ');
            var num = sp > 0 ? pt[..sp] : pt;
            var lab = sp > 0 ? pt[(sp + 1)..].Trim() : "PLAN";
            if (lab.Length == 0) lab = "PLAN";
            if (double.TryParse(num, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) res.Add((d, lab));
        }
        return res;
    }

    // ───────────────────────── strefy ─────────────────────────
    private static void AddZone(List<FlowZone> zs, double lo, double hi, string why, int pts, FlowMapSettings s)
    {
        var travel = why.Contains("low-vol") || why.Contains("single prints");
        foreach (var z in zs)
            if (lo <= z.Hi + 1 && hi >= z.Lo - 1 && Math.Max(hi, z.Hi) - Math.Min(lo, z.Lo) <= s.MaxZoneW)
            {
                z.Lo = Math.Min(lo, z.Lo); z.Hi = Math.Max(hi, z.Hi);
                if (travel) z.Travel = true;
                if (!z.Why.Contains(why)) { z.Why.Add(why); z.Base += pts; }
                return;
            }
        var nz = new FlowZone { Lo = lo, Hi = hi, Base = pts, Travel = travel };
        nz.Why.Add(why);
        zs.Add(nz);
    }

    public static bool IsExtreme(FlowZone z) => z.Why.Any(w => ExtremeNames.Contains(w));

    /// <summary>
    /// Strefy z gwiazdkami: jedna gwiazdka za źródło (struktura TPO/wolumenu: obszary małego wolumenu i single prints poprzedniego dnia/tygodnia, krawędzie wartości, ekstrema, poziomy użytkownika;
    /// order flow: grupy odchyleń, 2 gwiazdki od 2×MinDelta), +1 za każde utrzymanie dziś (max 2), +1 za utrzymanie z absorpcją. <paramref name="closedBars"/> = zamknięte minuty od początku dnia handlowego.
    /// </summary>
    public static List<FlowZone> BuildZones(FlowFin? pd, FlowFin? pw, IReadOnlyList<FlowLevel> levels, IReadOnlyList<FlowGroup> groups, Func<FlowGroup, string> groupTime,
        IReadOnlyList<FlowBar> closedBars, double close, FlowMapSettings s)
    {
        var zs = new List<FlowZone>();
        if (pd is { Has: true }) { foreach (var a in pd.Lva) AddZone(zs, a.Lo, a.Hi, "PD low-vol", 1, s); }
        if (pw is { Has: true }) { foreach (var a in pw.Lva) AddZone(zs, a.Lo, a.Hi, "PW low-vol", 1, s); }
        if (pd is { Has: true }) { foreach (var a in pd.Sp) AddZone(zs, a.Lo, a.Hi, "PD single prints", 1, s); }
        if (pw is { Has: true }) { foreach (var a in pw.Sp) AddZone(zs, a.Lo, a.Hi, "PW single prints", 1, s); }
        foreach (var l in levels) if (l.ZoneSrc) AddZone(zs, l.Price - s.LineHalf, l.Price + s.LineHalf, l.Name, 1, s);
        foreach (var g in groups)
        {
            var t = groupTime(g);
            AddZone(zs, g.Lo - 2, g.Hi + 2, (g.Sign > 0 ? "buyers " : "sellers ") + Fmt(g.Delta) + (t.Length > 0 ? " " + t : ""), Math.Abs(g.Delta) >= 2 * s.MinDelta ? 2 : 1, s);
        }
        var near = zs.Where(z => z.Hi >= close - s.ZoneRange && z.Lo <= close + s.ZoneRange).ToList();
        foreach (var z in near)
        {
            var side = 0; bool inT = false, absNow = false;
            foreach (var cd in closedBars)
            {
                if (side == 0) { side = cd.Close > z.Hi ? 1 : cd.Close < z.Lo ? -1 : 0; continue; }
                var touch = cd.Low <= z.Hi && cd.High >= z.Lo;
                if (touch)
                {
                    if (!inT) { inT = true; absNow = false; }
                    if (cd.AvgAbsDelta > 0 && Math.Abs(cd.Delta) >= s.AbsMult * cd.AvgAbsDelta && Math.Sign(cd.Delta) == -side) absNow = true;
                }
                else if (inT)
                {
                    inT = false;
                    if (side == 1)
                    {
                        if (cd.Close > z.Hi) { z.Holds++; if (absNow) z.Abs++; }
                        else if (cd.Close < z.Lo) { z.Flipped = true; side = -1; z.Holds = 0; z.Abs = 0; }
                    }
                    else
                    {
                        if (cd.Close < z.Lo) { z.Holds++; if (absNow) z.Abs++; }
                        else if (cd.Close > z.Hi) { z.Flipped = true; side = 1; z.Holds = 0; z.Abs = 0; }
                    }
                }
            }
            z.Score = z.Base + Math.Min(2, z.Holds) + (z.Abs > 0 ? 1 : 0);
        }
        var res = new List<FlowZone>();
        res.AddRange(near.Where(z => z.Lo > close && z.Score >= s.MinStars).OrderBy(z => z.Lo).Take(Math.Max(0, s.ZonesEach)));
        res.AddRange(near.Where(z => z.Hi < close && z.Score >= s.MinStars).OrderByDescending(z => z.Hi).Take(Math.Max(0, s.ZonesEach)));
        var inside = near.Where(z => z.Lo <= close && z.Hi >= close && z.Score >= s.MinStars).OrderByDescending(z => z.Score).FirstOrDefault();
        if (inside is not null) res.Add(inside);
        int up = 0, dn = 0;
        foreach (var z in res.Where(z => z.Lo > close).OrderBy(z => z.Lo)) { z.Side = 1; z.Tag = "R" + ++up; }
        foreach (var z in res.Where(z => z.Hi < close).OrderByDescending(z => z.Hi)) { z.Side = -1; z.Tag = "S" + ++dn; }
        foreach (var z in res.Where(z => z.Lo <= close && z.Hi >= close)) { z.Side = 0; z.Tag = "IN"; }
        return res;
    }

    // ───────────────────────── tagi poziomów ─────────────────────────
    /// <summary>Tagi poziomów: poziomy bliżej niż LabMerge łączą się w jeden tag (najlepsza ranga + do 3 kluczowych + „+n”); tylko w LabRange od ceny; od góry.</summary>
    public static List<FlowTag> Cluster(IEnumerable<FlowLevel> levels, double close, FlowMapSettings s)
    {
        var near = levels.Where(l => Math.Abs(l.Price - close) <= s.LabRange).OrderByDescending(l => l.Price).ToList();
        var res = new List<FlowTag>();
        var k = 0;
        while (k < near.Count)
        {
            var best = near[k]; var cnt = 1; var k2 = k + 1;
            while (k2 < near.Count && near[k].Price - near[k2].Price <= s.LabMerge + Eps) { if (near[k2].Rank < best.Rank) best = near[k2]; cnt++; k2++; }
            var members = near.GetRange(k, k2 - k); k = k2;
            var extras = members.Where(m => m != best && (m.Rank <= 2 || m.Name is "Asia VWAP" or "LDN VWAP" or "NY VWAP")).OrderBy(m => m.Rank).Take(3).ToList();
            res.Add(new FlowTag { Best = best, Extras = extras, Rest = cnt - 1 - extras.Count });
        }
        return res;
    }
}
