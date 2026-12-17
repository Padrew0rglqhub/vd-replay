using VdReplay.Core.Charting;

namespace VdReplay.Core.Drawing;

/// <summary>Punkt na ekranie wykresu [px] (Core nie zna WPF).</summary>
public readonly record struct Px(double X, double Y)
{
    public static Px operator -(Px a, Px b) => new(a.X - b.X, a.Y - b.Y);
    public static Px operator +(Px a, Px b) => new(a.X + b.X, a.Y + b.Y);
    public double Length => Math.Sqrt(X * X + Y * Y);
}

/// <summary>Czysta geometria rysunków (bez WPF): odległości trafień, kąt 45°, magnes do OHLC, poziomy Fibonacciego, pomiar Ruler, Price targets.</summary>
public static class DrawingGeometry
{
    /// <summary>Promień trafienia linii [px] i uchwytu [px].</summary>
    public const double HitLine = 5, HitHandle = 9;

    /// <summary>Słaby magnes (wszystkie narzędzia): domyślny zasięg [px] — O/H/L/C świecy przyciąga punkt tylko z tej odległości od kursora; dalej cena = kursor zaokrąglony do ticka.
    /// Zasięg ustawia user suwakiem przy przycisku magnesu (<see cref="DrawingPrefs.MagnetStrength"/>, <see cref="MagnetMaxPx"/> max).</summary>
    public const double MagnetPx = 8, MagnetMaxPx = 30;

    /// <summary>Słaby magnes: kandydat O/H/L/C (y na ekranie) przyciąga punkt tylko, gdy leży ≤ <paramref name="px"/> od kursora (0 = nigdy, zostaje tick).</summary>
    public static bool MagnetReaches(double snapY, double cursorY, double px = MagnetPx) => px > 0 && Math.Abs(snapY - cursorY) <= px;

    /// <summary>Ile punktów zapisuje obiekt: zwykle tyle co kliknięć; Price targets ma trzeci (cel) wyliczany przy tworzeniu.</summary>
    public static int StoredPoints(DrawingToolDef d) => d.Id == DrawingTools.PriceTargets ? 3 : d.Clicks;

    /// <summary>Poprawna liczba zapisanych punktów: stała (<see cref="StoredPoints"/>) albo w granicach min–max narzędzia o zmiennej liczbie punktów.</summary>
    public static bool ValidPointCount(DrawingToolDef d, int n) => d.Variable ? n >= d.Min && n <= d.Clicks : n == StoredPoints(d);

    public static double DistToSegment(Px p, Px a, Px b)
    {
        var d = b - a; var len2 = d.X * d.X + d.Y * d.Y;
        if (len2 < 1e-9) return (p - a).Length;
        var t = Math.Clamp(((p.X - a.X) * d.X + (p.Y - a.Y) * d.Y) / len2, 0, 1);
        return (p - new Px(a.X + t * d.X, a.Y + t * d.Y)).Length;
    }

    /// <summary>Odcinek a–b przedłużony promieniami do granic [x0, x1] pola wykresu (lewy: za a, prawy: za b). Pionowy odcinek zostaje bez zmian.</summary>
    public static (Px A, Px B) Extend(Px a, Px b, bool leftRay, bool rightRay, double x0, double x1)
    {
        var dx = b.X - a.X;
        if (Math.Abs(dx) < 1e-9) return (a, b);
        var k = (b.Y - a.Y) / dx;
        Px At(double x) => new(x, a.Y + k * (x - a.X));
        var ra = a; var rb = b;
        if (leftRay) ra = At(dx > 0 ? x0 : x1);
        if (rightRay) rb = At(dx > 0 ? x1 : x0);
        return (ra, rb);
    }

    /// <summary>Shift: kąt odcinka od <paramref name="a"/> do <paramref name="b"/> zaokrąglony do wielokrotności 45° (długość zachowana) — 3b.1.4(6).</summary>
    public static Px Snap45(Px a, Px b)
    {
        var d = b - a; var len = d.Length;
        if (len < 1e-9) return b;
        var th = Math.Atan2(d.Y, d.X);
        var q = Math.Floor((th + Math.PI / 8) / (Math.PI / 4)) * (Math.PI / 4);
        return new Px(a.X + len * Math.Cos(q), a.Y + len * Math.Sin(q));
    }

    /// <summary>
    /// Kandydat magnesu (<c>geometry.ts magnetPrice</c>): najbliższe kursorowi O/H/L/C świecy pod kursorem. Od 08.12 magnes jest słaby — kandydat wygrywa tylko,
    /// gdy <see cref="MagnetReaches"/> (≤ <see cref="MagnetPx"/> px od kursora); inaczej punkt zostaje przy kursorze (tick).
    /// Remis wygrywa kolejność Open, High, Low, Close.
    /// </summary>
    public static double MagnetPrice(in Candle c, double price) => MagnetValue(c.Open, c.High, c.Low, c.Close, price);

    /// <summary>Kandydat magnesu dla dowolnej świecy (także świeca wskaźnika w podoknie: CVD O/H/L/C, Delta 0/max/min/delta): najbliższa z czterech wartości, remis = kolejność O, H, L, C.</summary>
    public static double MagnetValue(double open, double high, double low, double close, double v)
    {
        var best = open;
        if (Math.Abs(high - v) < Math.Abs(best - v)) best = high;
        if (Math.Abs(low - v) < Math.Abs(best - v)) best = low;
        if (Math.Abs(close - v) < Math.Abs(best - v)) best = close;
        return best;
    }

    /// <summary>
    /// Okno rysunku na ekranie: pas [<see cref="Y0"/>, Y0 + <see cref="H"/>] z zakresem wartości [<see cref="Lo"/>, <see cref="Hi"/>] (główny wykres: cena, podokno: wartość wskaźnika).
    /// Punkt spoza pasa jest przycinany do jego krawędzi (rysunek nie wychodzi ze swojego okna).
    /// </summary>
    public readonly record struct PaneBand(double Y0, double H, double Lo, double Hi)
    {
        public double Y(double v) => Y0 + H - (v - Lo) / (Hi - Lo) * H;
        public double Value(double y) => Lo + (Y0 + H - y) / H * (Hi - Lo);
        public double Clamp(double y) => Math.Clamp(y, Y0, Y0 + H);
        public bool Contains(double y) => y >= Y0 && y <= Y0 + H;
    }

    /// <summary>Wygląd uchwytu: okrągły = narożnik / punkt (rusza czas i cenę punktu), kwadratowy = jedna krawędź albo przesunięcie całości.</summary>
    public enum HandleShape { Round, Square }

    /// <summary>
    /// Uchwyt rysunku: położenie na ekranie, kształt i co rusza — czas punktu <see cref="TPoint"/> i cenę punktu <see cref="PPoint"/> (-1 = nic);
    /// <see cref="Whole"/> = przeciąga cały obiekt (środek linii).
    /// </summary>
    public readonly record struct Handle(Px At, HandleShape Shape, int TPoint, int PPoint, bool Whole = false);

    /// <summary>
    /// Uchwyty narzędzia dla punktów na ekranie <paramref name="pts"/> (w kolejności punktów obiektu). Prostokąt: 4 narożniki (0, 1 = punkty obiektu, 2, 3 = pozostałe)
    /// + 4 środki boków (górny/dolny bok = cena jednego punktu, lewy/prawy = czas). Line: oba końce + środek (przesuwa całość). Price targets: wejście, stop, cel
    /// + prawa krawędź na wysokości wejścia (czas stopu i celu). Pozostałe: każdy punkt.
    /// </summary>
    public static List<Handle> Handles(string tool, IReadOnlyList<Px> pts)
    {
        var h = new List<Handle>(8);
        switch (tool)
        {
            case DrawingTools.Rect or DrawingTools.GannBox when pts.Count >= 2:
            {
                Px a = pts[0], b = pts[1];
                double mx = (a.X + b.X) / 2, my = (a.Y + b.Y) / 2;
                h.Add(new(a, HandleShape.Round, 0, 0)); h.Add(new(b, HandleShape.Round, 1, 1));
                h.Add(new(new Px(a.X, b.Y), HandleShape.Round, 0, 1)); h.Add(new(new Px(b.X, a.Y), HandleShape.Round, 1, 0));
                h.Add(new(new Px(mx, a.Y), HandleShape.Square, -1, 0)); h.Add(new(new Px(mx, b.Y), HandleShape.Square, -1, 1));
                h.Add(new(new Px(a.X, my), HandleShape.Square, 0, -1)); h.Add(new(new Px(b.X, my), HandleShape.Square, 1, -1));
                break;
            }
            case DrawingTools.Line or DrawingTools.AngledLine or DrawingTools.LineArrow when pts.Count >= 2:
                h.Add(new(pts[0], HandleShape.Round, 0, 0)); h.Add(new(pts[1], HandleShape.Round, 1, 1));
                h.Add(new(new Px((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2), HandleShape.Square, -1, -1, Whole: true));
                break;
            case DrawingTools.PriceTargets when pts.Count >= 3:
                h.Add(new(pts[0], HandleShape.Round, 0, 0)); h.Add(new(pts[1], HandleShape.Round, 1, 1)); h.Add(new(pts[2], HandleShape.Round, 2, 2));
                h.Add(new(new Px(Math.Max(pts[1].X, pts[0].X + 8), pts[0].Y), HandleShape.Square, 1, -1));
                break;
            case DrawingTools.MinotauroUp or DrawingTools.MinotauroDown when pts.Count >= 4:
                // punkty 1–2 = ruch (czas i cena); 3–4 = lewy i prawy bok pudełek extension — tylko czas, rysowane na wysokości punktu 2
                h.Add(new(pts[0], HandleShape.Round, 0, 0)); h.Add(new(pts[1], HandleShape.Round, 1, 1));
                h.Add(new(new Px(pts[2].X, pts[1].Y), HandleShape.Square, 2, -1)); h.Add(new(new Px(pts[3].X, pts[1].Y), HandleShape.Square, 3, -1));
                break;
            case DrawingTools.Regression:
                // końce kanału ruszają tylko czas (cena wynika z regresji zamknięć) — kwadratowe
                for (var i = 0; i < pts.Count; i++) h.Add(new(pts[i], HandleShape.Square, i, -1));
                break;
            case DrawingTools.Brush or DrawingTools.Marker or DrawingTools.FixedText:
                break;   // bez uchwytów: Brush/Marker przesuwa się w całości, Fixed text za ramkę
            default:
                for (var i = 0; i < pts.Count; i++) h.Add(new(pts[i], HandleShape.Round, i, i));
                break;
        }
        return h;
    }

    // ───────────────────────── fala 2: geometria narzędzi (piksele ekranu) ─────────────────────────

    /// <summary>Kąt odcinka a→b w stopniach na ekranie (w górę = dodatni; oś Y ekranu rośnie w dół): Angled line.</summary>
    public static double AngleDeg(Px a, Px b) => Math.Atan2(-(b.Y - a.Y), b.X - a.X) * 180 / Math.PI;

    /// <summary>Price channel: odcinek a–b przesunięty równolegle tak, by przechodził przez c (w pionie; pionowy odcinek — w poziomie).</summary>
    public static (Px A, Px B) Parallel(Px a, Px b, Px c)
    {
        var dx = b.X - a.X;
        if (Math.Abs(dx) < 1e-9) { var ox = c.X - a.X; return (new Px(a.X + ox, a.Y), new Px(b.X + ox, b.Y)); }
        var oy = c.Y - (a.Y + (b.Y - a.Y) / dx * (c.X - a.X));
        return (new Px(a.X, a.Y + oy), new Px(b.X, b.Y + oy));
    }

    /// <summary>Prosta regresji y = Intercept + Slope·x (x = 0..n−1) i odchylenie standardowe reszt σ.</summary>
    public readonly record struct Fit(double Intercept, double Slope, double Sigma)
    {
        public double At(double x) => Intercept + Slope * x;
    }

    /// <summary>Regression channel: liniowa regresja metodą najmniejszych kwadratów wartości <paramref name="y"/> (zamknięcia świec między punktami) i σ reszt.</summary>
    public static Fit Regression(IReadOnlyList<double> y)
    {
        var n = y.Count;
        if (n == 0) return new Fit(0, 0, 0);
        if (n == 1) return new Fit(y[0], 0, 0);
        double sx = 0, sy = 0, sxx = 0, sxy = 0;
        for (var i = 0; i < n; i++) { sx += i; sy += y[i]; sxx += (double)i * i; sxy += i * y[i]; }
        var slope = (n * sxy - sx * sy) / (n * sxx - sx * sx);
        var icp = (sy - slope * sx) / n;
        double ss = 0;
        for (var i = 0; i < n; i++) { var r = y[i] - (icp + slope * i); ss += r * r; }
        return new Fit(icp, slope, Math.Sqrt(ss / n));
    }

    /// <summary>Andrews' pitchfork: środek odcinka b–c (przez niego idzie linia mediany z a) i kierunek mediany.</summary>
    public static (Px Mid, Px Dir) PitchforkMedian(Px a, Px b, Px c)
    {
        var m = new Px((b.X + c.X) / 2, (b.Y + c.Y) / 2);
        return (m, m - a);
    }

    /// <summary>Punkt p + t·dir przedłużony do pionu x = <paramref name="x"/> (promień w stronę dir); null, gdy dir pionowy albo x leży za plecami.</summary>
    public static Px? RayTo(Px p, Px dir, double x)
    {
        if (Math.Abs(dir.X) < 1e-9) return null;
        var t = (x - p.X) / dir.X;
        return t < 0 ? null : new Px(x, p.Y + t * dir.Y);
    }

    /// <summary>Łuk okręgu przez trzy punkty: od <paramref name="a"/> przez <paramref name="m"/> do <paramref name="b"/>. Kąty w radianach w układzie ekranu (Y w dół),
    /// Sweep &gt; 0 = zgodnie z ruchem wskazówek zegara na ekranie. null = punkty współliniowe (rysuje się odcinek).</summary>
    public static (Px Center, double R, double Start, double Sweep)? ArcThrough(Px a, Px m, Px b)
    {
        var d = 2 * (a.X * (m.Y - b.Y) + m.X * (b.Y - a.Y) + b.X * (a.Y - m.Y));
        if (Math.Abs(d) < 1e-6) return null;
        double A2 = a.X * a.X + a.Y * a.Y, M2 = m.X * m.X + m.Y * m.Y, B2 = b.X * b.X + b.Y * b.Y;
        var cx = (A2 * (m.Y - b.Y) + M2 * (b.Y - a.Y) + B2 * (a.Y - m.Y)) / d;
        var cy = (A2 * (b.X - m.X) + M2 * (a.X - b.X) + B2 * (m.X - a.X)) / d;
        var c = new Px(cx, cy);
        var r = (a - c).Length;
        if (r > 1e6) return null;
        static double Norm(double x) { x %= 2 * Math.PI; return x < 0 ? x + 2 * Math.PI : x; }
        var ta = Math.Atan2(a.Y - cy, a.X - cx); var tm = Math.Atan2(m.Y - cy, m.X - cx); var tb = Math.Atan2(b.Y - cy, b.X - cx);
        var sab = Norm(tb - ta); var sam = Norm(tm - ta);
        return (c, r, ta, sam <= sab ? sab : sab - 2 * Math.PI);
    }

    /// <summary>Ellipse: oś wielka = odcinek a–b (środek i obrót), trzeci punkt c leży na elipsie (półoś mała dobrana do niego; przy c na końcu osi — odległość od osi).</summary>
    public static (Px Center, double Rx, double Ry, double AngleDeg) EllipseThrough(Px a, Px b, Px c)
    {
        var center = new Px((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var ab = b - a; var len = ab.Length;
        var d = c - center;
        if (len < 1e-9) return (center, 0, d.Length, 0);
        var ux = ab.X / len; var uy = ab.Y / len;
        var rx = len / 2;
        var cu = d.X * ux + d.Y * uy; var cv = -d.X * uy + d.Y * ux;
        var ry = Math.Abs(cv) / Math.Sqrt(Math.Max(0.05, 1 - cu * cu / (rx * rx)));
        return (center, rx, ry, Math.Atan2(uy, ux) * 180 / Math.PI);
    }

    /// <summary>Podpis punktu <paramref name="i"/> (0..4) fali Elliotta.</summary>
    public static string WaveLabel(WaveLabels f, int i)
    {
        string[] num = ["1", "2", "3", "4", "5"], let = ["A", "B", "C", "D", "E"], rom = ["i", "ii", "iii", "iv", "v"];
        var k = Math.Clamp(i, 0, 4);
        return f switch
        {
            WaveLabels.Numbers => num[k], WaveLabels.NumbersBrackets => $"({num[k]})",
            WaveLabels.Letters => let[k], WaveLabels.LettersBrackets => $"({let[k]})",
            WaveLabels.Roman => rom[k], _ => $"({rom[k]})",
        };
    }

    /// <summary>
    /// Przeciągnięcie uchwytu <paramref name="h"/> do punktu danych <paramref name="np"/> (już po magnesie/ticku): nowe punkty obiektu z oryginalnych <paramref name="orig"/>.
    /// Price targets: stop i cel mają wspólną prawą krawędź (zmiana czasu jednego ustawia oba).
    /// </summary>
    public static List<DrawPoint> MoveHandle(string tool, IReadOnlyList<DrawPoint> orig, Handle h, DrawPoint np)
    {
        var pts = new List<DrawPoint>(orig);
        if (h.TPoint >= 0) { var q = pts[h.TPoint]; q.T = np.T; pts[h.TPoint] = q; }
        if (h.PPoint >= 0) { var q = pts[h.PPoint]; q.P = np.P; pts[h.PPoint] = q; }
        if (tool == DrawingTools.PriceTargets && h.TPoint is 1 or 2 && pts.Count >= 3)
        {
            var t = pts[h.TPoint].T;
            for (var i = 1; i <= 2; i++) { var q = pts[i]; q.T = t; pts[i] = q; }
        }
        return pts;
    }

    /// <summary>
    /// Cena poziomu Fibonacciego retracement (3b.1.9): L% = A − (A−B)·L/100, A = P1, B = P0 (0% przy drugim kliknięciu, 100% przy pierwszym); Reverse zamienia A i B.
    /// </summary>
    public static double FibPrice(double p0, double p1, double levelPct, bool reverse)
    {
        var (a, b) = reverse ? (p0, p1) : (p1, p0);
        return a - (a - b) * levelPct / 100.0;
    }

    /// <summary>
    /// Minotauro Move Up / Down: ten sam wzór co retracement — Move Up: 0% na drugim punkcie,
    /// 100% na pierwszym, 129–429% dalej za pierwszym; Move Down: 0% na pierwszym, 100% na drugim, rozszerzenia za drugim.
    /// </summary>
    public static double MinotauroPrice(double p0, double p1, double levelPct, bool down) => FibPrice(p0, p1, levelPct, down);

    /// <summary>Pudełko extension poziomu Minotauro: ceny dolnej i górnej krawędzi (od ceny poziomu do ceny poziomu extension).</summary>
    public static (double Lo, double Hi) MinotauroBox(double p0, double p1, double levelPct, double extPct, bool down)
    {
        double a = MinotauroPrice(p0, p1, levelPct, down), b = MinotauroPrice(p0, p1, extPct, down);
        return (Math.Min(a, b), Math.Max(a, b));
    }

    /// <summary>Prawy koniec linii extension Minotauro na ekranie: lewy punkt ruchu + 5 × szerokość ruchu, nie dalej niż prawa krawędź pola.</summary>
    public static double MinotauroLineEnd(double x0, double x1, double right) => Math.Min(Math.Min(x0, x1) + 5 * Math.Abs(x1 - x0), right);

    // ───────────────────────── fala 2, część B: Fibonacci, Gann, Patterns ─────────────────────────

    /// <summary>Fibonacci price expansion (3b.1.9): L% = B − (A−B)·L/100, A = P0, B = P1 (0% przy drugim punkcie, 100% = ruch powtórzony za nim); Reverse zamienia A i B.</summary>
    public static double FibExpansionPrice(double p0, double p1, double levelPct, bool reverse)
    {
        var (a, b) = reverse ? (p1, p0) : (p0, p1);
        return b - (a - b) * levelPct / 100.0;
    }

    /// <summary>
    /// Fibonacci price extension (3b.1.9: <c>(P0 + k·P1)/(1+k) + (P2−P1)</c>, k = (L+1)/(−L), L = poziom/100) po uproszczeniu: P2 + L·(P1 − P0) — ruch P0→P1 odłożony od P2
    ///. Reverse zamienia P0 i P1.
    /// </summary>
    public static double FibExtensionPrice(double p0, double p1, double p2, double levelPct, bool reverse)
    {
        var (a, b) = reverse ? (p1, p0) : (p0, p1);
        return p2 + levelPct / 100.0 * (b - a);
    }

    /// <summary>Fibonacci time expansion / extension: położenie (indeks świecy albo X na ekranie) = <paramref name="from"/> + (x1 − x0)·L/100 (expansion: from = x1, extension: from = x2).</summary>
    public static double FibTime(double x0, double x1, double from, double levelPct) => from + (x1 - x0) * levelPct / 100.0;

    /// <summary>Fibonacci time zone: liczby Fibonacciego (bez powtórzonej jedynki) — odległość w świecach od punktu.</summary>
    public static IEnumerable<int> FibNumbers(int max)
    {
        yield return 0;
        int a = 1, b = 2;
        while (a <= max) { yield return a; (a, b) = (b, a + b); }
    }

    /// <summary>Fibonacci spiral: złota spirala o środku w P0 przez P1 (promień ×1,618 co ćwierć obrotu), od prawie zera do promienia <paramref name="maxR"/>;
    /// <paramref name="ccw"/> = przeciwnie do ruchu wskazówek zegara na ekranie (rosnący promień).</summary>
    public static List<Px> Spiral(Px center, Px through, bool ccw, double maxR)
    {
        var r0 = (through - center).Length;
        var res = new List<Px>(256);
        if (r0 < 1e-6) return res;
        var th0 = Math.Atan2(through.Y - center.Y, through.X - center.X);
        var dir = ccw ? -1 : 1;
        const double Phi = 1.618;
        for (var u = -6 * Math.PI; ; u += Math.PI / 24)
        {
            var r = r0 * Math.Pow(Phi, u / (Math.PI / 2));
            res.Add(new Px(center.X + r * Math.Cos(th0 + dir * u), center.Y + r * Math.Sin(th0 + dir * u)));
            if (r > maxR || res.Count > 600) break;
        }
        return res;
    }

    /// <summary>Promień z <paramref name="p"/> w kierunku <paramref name="dir"/> do brzegu prostokąta [x0, x1] × [y0, y1] (punkt p w środku); null = kierunek zerowy.</summary>
    public static Px? RayToBox(Px p, Px dir, double x0, double x1, double y0, double y1)
    {
        if (Math.Abs(dir.X) < 1e-12 && Math.Abs(dir.Y) < 1e-12) return null;
        var t = double.PositiveInfinity;
        if (dir.X > 1e-12) t = Math.Min(t, (x1 - p.X) / dir.X); else if (dir.X < -1e-12) t = Math.Min(t, (x0 - p.X) / dir.X);
        if (dir.Y > 1e-12) t = Math.Min(t, (y1 - p.Y) / dir.Y); else if (dir.Y < -1e-12) t = Math.Min(t, (y0 - p.Y) / dir.Y);
        t = Math.Max(0, t);
        return new Px(p.X + t * dir.X, p.Y + t * dir.Y);
    }

    /// <summary>Gann fan: kierunek linii o stosunku <paramref name="ratio"/> (8 = „8/1” — 8× bardziej stroma niż 1×1, 0,125 = „1/8”); linia 1×1 przechodzi przez P1. Mirrored = odbicie w pionie.</summary>
    public static Px GannDir(Px p0, Px p1, double ratio, bool mirrored)
    {
        var dy = (p1.Y - p0.Y) * ratio;
        return new Px(p1.X - p0.X, mirrored ? -dy : dy);
    }

    /// <summary>Podpis poziomu Gann fan: „8/1”, „1/1”, „1/3”.</summary>
    public static string GannLabel(double ratio)
    {
        if (ratio >= 1) return $"{Math.Round(ratio, 3).ToString(System.Globalization.CultureInfo.InvariantCulture)}/1";
        var inv = Math.Round(1 / ratio, 2);
        return "1/" + inv.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Gann grid: siatka linii nachylonych jak odcinek a–b i jak jego odbicie, co |b.X − a.X| w poziomie, od a w prawo do <paramref name="xMax"/>
    /// (tylko te, które przechodzą przez pas [y0, y1]); najwyżej <paramref name="cap"/> linii.
    /// </summary>
    public static List<(Px A, Px B)> GannGrid(Px a, Px b, double xMax, double y0, double y1, int cap = 240)
    {
        var res = new List<(Px, Px)>();
        var dx = Math.Abs(b.X - a.X);
        if (dx < 4 || xMax <= a.X) return res;
        var k = (b.Y - a.Y) / (b.X - a.X);
        if (Math.Abs(k) < 1e-9) return res;
        var span = xMax - a.X + Math.Abs(y1 - y0) / Math.Abs(k) + Math.Abs(a.Y - (y0 + y1) / 2) / Math.Abs(k);
        var n = (int)Math.Ceiling(span / dx) + 1;
        foreach (var sign in new[] { 1.0, -1.0 })
            for (var j = -n; j <= n && res.Count < cap; j++)
            {
                double Y(double x) => a.Y + sign * k * (x - a.X - j * dx);
                var p = new Px(a.X, Y(a.X)); var q = new Px(xMax, Y(xMax));
                if (Math.Max(p.Y, q.Y) < y0 || Math.Min(p.Y, q.Y) > y1) continue;
                res.Add((p, q));
            }
        return res;
    }

    /// <summary>Stosunek ruchów wzorca: |c − b| / |b − a| (np. B do XA w Gartleyu); 0 przy zerowym ruchu odniesienia.</summary>
    public static double Ratio(double a, double b, double c) => Math.Abs(b - a) < 1e-12 ? 0 : Math.Abs(c - b) / Math.Abs(b - a);

    /// <summary>Pomiar linijki między świecami i0..i1 (włącznie) i cenami p0 → p1.</summary>
    public readonly record struct RulerStats(double DeltaPrice, int Ticks, double Percent, int Bars, long Seconds, long Volume);

    public static RulerStats Measure(Candle[] c, int n, int i0, int i1, double p0, double p1, double tick, long t0, long t1)
    {
        var a = Math.Clamp(Math.Min(i0, i1), 0, Math.Max(0, n - 1)); var b = Math.Clamp(Math.Max(i0, i1), 0, Math.Max(0, n - 1));
        long vol = 0;
        if (n > 0) for (var i = a; i <= b; i++) vol += c[i].Volume;
        var dp = p1 - p0;
        return new RulerStats(dp, (int)Math.Round(dp / tick), p0 != 0 ? dp / p0 * 100 : 0, Math.Abs(i1 - i0), t1 - t0, vol);
    }

    /// <summary>Wynik Price targets: kierunek, odległości w tickach, R:R, liczba kontraktów, ryzyko i zysk w $.</summary>
    public readonly record struct TargetStats(bool Long, int StopTicks, int TargetTicks, double RiskReward, int Qty, double RiskMoney, double RewardMoney);

    /// <summary>
    /// Price targets bez konta: ryzyko z wpisanej wartości. Money — liczba kontraktów = floor(kwota / (ticki stopa × wartość ticka)) (min. 1);
    /// Contracts — wpisana liczba kontraktów, kwota z odległości stopa. Long, gdy stop pod wejściem.
    /// </summary>
    public static TargetStats Targets(double entry, double stop, double target, double tick, double tickValue, RiskUnit unit, double risk)
    {
        var lng = stop <= entry;
        var st = (int)Math.Round(Math.Abs(entry - stop) / tick);
        var tt = (int)Math.Round(Math.Abs(target - entry) / tick);
        int qty = unit == RiskUnit.Contracts
            ? Math.Max(1, (int)Math.Round(risk))
            : st > 0 && tickValue > 0 ? Math.Max(1, (int)Math.Floor(risk / (st * tickValue) + 1e-9)) : 1;
        return new TargetStats(lng, st, tt, st > 0 ? tt / (double)st : 0, qty, st * tickValue * qty, tt * tickValue * qty);
    }

    /// <summary>Cel przy tworzeniu Price targets: wejście ± R × (wejście − stop) po drugiej stronie stopa, zaokrąglony do ticka.</summary>
    public static double DefaultTarget(double entry, double stop, double r, double tick)
    {
        var t = entry + (entry - stop) * r;
        return tick > 0 ? Math.Round(t / tick) * tick : t;
    }
}

/// <summary>
/// Oś czasu wykresu dla rysunków: czas (s UTC) ↔ ułamkowy indeks świecy. Świeca i obejmuje [Time_i, Time_i + span); czas w luce (noc, weekend) leży na początku następnej świecy;
/// przed pierwszą i za ostatnią świecą indeks jest ekstrapolowany o długość interwału (promienie, cel Price targets w pustym polu po prawej).
/// <paramref name="perCandle"/> (świece V/T bez stałej długości): świeca i obejmuje [Time_i, Time_i+1) — ułamek liczony do otwarcia następnej, <paramref name="span"/> tylko za ostatnią.
/// </summary>
public readonly struct TimeAxis(Candle[] c, int n, long span, bool perCandle = false)
{
    public double Index(long t)
    {
        if (n == 0) return 0;
        if (t < c[0].Time) return (t - c[0].Time) / (double)span;
        int lo = 0, hi = n;   // ostatnia świeca o Time <= t
        while (lo < hi) { var m = (lo + hi) >>> 1; if (c[m].Time <= t) lo = m + 1; else hi = m; }
        var i = lo - 1;
        if (perCandle && i < n - 1) return i + Math.Min((t - c[i].Time) / (double)Math.Max(1, c[i + 1].Time - c[i].Time), 1);
        var f = (t - c[i].Time) / (double)span;
        return i < n - 1 ? i + Math.Min(f, 1) : i + f;
    }

    public long Time(double idx)
    {
        if (n == 0) return 0;
        if (idx < 0) return c[0].Time + (long)Math.Round(idx * span);
        var i = (int)Math.Floor(idx);
        if (i >= n - 1) return c[n - 1].Time + (long)Math.Round((idx - (n - 1)) * span);
        return c[i].Time + (long)Math.Round((idx - i) * (perCandle ? c[i + 1].Time - c[i].Time : span));
    }
}

/// <summary>
/// Maszyna stanów tworzenia rysunku (3b.1.4): LPM w dół przy narzędziu wielopunktowym od razu stawia punkt, LPM w górę stawia punkt, gdy kursor odjechał o &gt; 2 px
/// (rysowanie przeciągnięciem) albo narzędzie ma jeden punkt — działa klik-klik i wciśnij-przeciągnij-puść. PPM i Esc anulują; PPM przy zmiennej liczbie punktów
/// (Polygon, Elliott) kończy, gdy postawiono minimum. Brush / Marker: punkty przy wciśniętym LPM, puszczenie kończy. Shift (narzędzia z kątem 45°) zaokrągla kierunek od punktu 0.
/// Współrzędne: ekran (do progów i kąta) oraz punkt danych (czas, cena) — przelicza wołający.
/// </summary>
public sealed class DrawingCreator
{
    private readonly List<DrawPoint> _placed = [];
    private Px? _down;
    private DrawPoint _cursor;
    private bool _hasCursor;
    private Px _lastAdded;
    private bool _forced;

    /// <summary>Brush / Marker: nowy punkt, gdy kursor odjechał od ostatniego o więcej niż tyle pikseli w X albo Y.</summary>
    public const double BrushStep = 5;

    public DrawingToolDef? Tool { get; private set; }
    public IReadOnlyList<DrawPoint> Placed => _placed;
    public bool Active => Tool is not null;
    /// <summary>Wszystkie klikane punkty postawione (obiekt gotowy) albo rysunek zakończony wcześniej (PPM przy zmiennej liczbie punktów, puszczenie LPM przy Brush).</summary>
    public bool Finished => Tool is not null && (_placed.Count >= Tool.Clicks || _forced);
    /// <summary>LPM jest wciśnięty w trakcie tworzenia (Brush: rysowanie ręczne).</summary>
    public bool Pressed => _down is not null;

    public void Start(DrawingToolDef tool) { Tool = tool; _placed.Clear(); _down = null; _hasCursor = false; _forced = false; }
    public void Cancel() { Tool = null; _placed.Clear(); _down = null; _hasCursor = false; _forced = false; }

    /// <summary>PPM przy narzędziu o zmiennej liczbie punktów (Polygon, Elliott): kończy, gdy postawiono co najmniej minimum. true = obiekt gotowy.</summary>
    public bool FinishShort()
    {
        if (Tool is not { Variable: true, ByMove: false } t || _placed.Count < t.Min) return false;
        _forced = true;
        return true;
    }

    /// <summary>Ruch z wciśniętym LPM. Brush / Marker: punkt co <see cref="BrushStep"/> px; pozostałe narzędzia = zwykły podgląd. true = obiekt gotowy (limit punktów).</summary>
    public bool Drag(Px screen, DrawPoint data)
    {
        Move(data);
        if (Tool is not { ByMove: true } || _down is null || Finished || _placed.Count == 0) return false;
        if (Math.Abs(screen.X - _lastAdded.X) > BrushStep || Math.Abs(screen.Y - _lastAdded.Y) > BrushStep) { _placed.Add(data); _lastAdded = screen; }
        return Finished;
    }

    /// <summary>Ruch bez przycisku: podgląd „gumowej nitki” — niepostawione punkty idą za kursorem.</summary>
    public void Move(DrawPoint data) { _cursor = data; _hasCursor = true; }

    /// <summary>LPM w dół. true = obiekt skończony (ostatni punkt postawiony).</summary>
    public bool Down(Px screen, DrawPoint data)
    {
        if (Tool is null || Finished) return false;
        _down = screen; _cursor = data; _hasCursor = true;
        if (Tool.Clicks == 1) return false;
        _placed.Add(data); _lastAdded = screen;
        return Finished;
    }

    /// <summary>LPM w górę. true = obiekt skończony.</summary>
    public bool Up(Px screen, DrawPoint data)
    {
        if (Tool is null || _down is not { } d || Finished) { _down = null; return Finished; }
        _down = null; _cursor = data; _hasCursor = true;
        if (Tool.ByMove)
        {
            // Brush / Marker: puszczenie kończy rysunek (punkt końcowy, gdy kursor odjechał od ostatniego); sam klik bez ruchu nic nie rysuje — narzędzie zostaje
            if (Math.Abs(screen.X - _lastAdded.X) + Math.Abs(screen.Y - _lastAdded.Y) > 2) _placed.Add(data);
            if (_placed.Count >= Tool.Min) { _forced = true; return true; }
            _placed.Clear();
            return false;
        }
        var moved = Math.Abs(screen.X - d.X) + Math.Abs(screen.Y - d.Y) > 2;
        if (Tool.Clicks == 1 || (moved && _placed.Count > 0)) _placed.Add(data);
        return Finished;
    }

    /// <summary>Punkty do narysowania podglądu: postawione + kursor w miejscu brakujących (null, gdy nic jeszcze nie ma).</summary>
    public List<DrawPoint>? Preview()
    {
        if (Tool is null || (!_hasCursor && _placed.Count == 0)) return null;
        var pts = new List<DrawPoint>(_placed);
        if (Tool.ByMove) { if (_down is not null && _hasCursor) pts.Add(_cursor); return pts.Count >= 2 ? pts : null; }   // Brush: tylko w trakcie rysowania
        var want = Tool.Variable ? Math.Min(Tool.Clicks, _placed.Count + 1) : Tool.Clicks;   // zmienna liczba: postawione + kursor
        while (pts.Count < want) pts.Add(_hasCursor ? _cursor : _placed[^1]);
        return pts;
    }
}
