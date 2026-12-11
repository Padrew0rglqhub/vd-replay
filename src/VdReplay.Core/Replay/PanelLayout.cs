using System.Text.Json.Serialization;

namespace VdReplay.Core.Replay;

/// <summary>Prostokąt (X, Y, szerokość, wysokość): w ułamkach obszaru roboczego (zapis) albo w pikselach (przeciąganie, przyciąganie).</summary>
public readonly record struct PRect(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;

    public bool Intersects(PRect o, double eps = 1e-6) => X < o.Right - eps && o.X < Right - eps && Y < o.Bottom - eps && o.Y < Bottom - eps;
    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
    public PRect Scale(double sx, double sy) => new(X * sx, Y * sy, W * sx, H * sy);
    public PRect Offset(double dx, double dy) => new(X + dx, Y + dy, W, H);

    public static PRect Union(PRect a, PRect b)
    {
        var x = Math.Min(a.X, b.X); var y = Math.Min(a.Y, b.Y);
        return new(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

    public static PRect Ltrb(double l, double t, double r, double b) => new(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
}

/// <summary>Krawędzie zmieniane przy przeciąganiu okna: przesuw = wszystkie cztery, zmiana rozmiaru = te, za które złapano.</summary>
[Flags]
public enum SnapEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = Left | Top | Right | Bottom }

/// <summary>Panel inny niż wykres (Watchlist, Time &amp; Sales…): rodzaj i jego własny stan.</summary>
public sealed class PanelSpec
{
    public const string KindWatchlist = "Watchlist";
    public const string KindTimeSales = "TimeSales";
    public const string KindTradePanel = "TradePanel";
    public const string KindDom = "Dom";
    public const string KindAccount = "AccountOverview";
    public const string KindPerformance = "AccountPerformance";
    public const string KindNews = "News";
    public const string KindAiAssistant = "AiAssistant";
    public const string KindDomSurface = "DomSurface";
    /// <summary>Rodzaje znane w tej wersji (inne wypadają przy naprawie stanu).</summary>
    public static readonly string[] Known = [KindWatchlist, KindTimeSales, KindTradePanel, KindDom, KindAccount, KindPerformance, KindNews, KindAiAssistant, KindDomSurface];

    public int Id { get; set; }
    public string Kind { get; set; } = KindWatchlist;
    /// <summary>Watchlist: symbole (nazwy w UI) w kolejności; null = domyślna lista.</summary>
    public List<string>? Symbols { get; set; }
    /// <summary>Time &amp; Sales: filtr minimalnej wielkości, próg dużej wielkości, sklejanie i jego okno (ms); null = domyślne.</summary>
    public long? MinSize { get; set; }
    public long? BigSize { get; set; }
    public bool? Aggregate { get; set; }
    public int? DelayMs { get; set; }
    /// <summary>News: minimalna ważność (-1 niska, 0 średnia, 1 wysoka) i znaczniki wysokiej ważności na wykresie.</summary>
    public int? MinImportance { get; set; }
    public bool? Markers { get; set; }
    /// <summary>DOM Surface: ustawienia panelu (null = domyślne).</summary>
    public VdReplay.Core.Depth.DomSurfaceSettings? Surface { get; set; }

    public PanelSpec Clone() => new()
    {
        Id = Id, Kind = Kind, Symbols = Symbols is null ? null : [.. Symbols],
        MinSize = MinSize, BigSize = BigSize, Aggregate = Aggregate, DelayMs = DelayMs, MinImportance = MinImportance, Markers = Markers,
        Surface = Surface?.Clone(),
    };
}

/// <summary>
/// Jedno okno obszaru roboczego (albo dziecko okna Bind / zakładka Group). Rodzaje:
/// <see cref="KindPanel"/> — pojedynczy panel <see cref="Id"/> (wykres <see cref="ChartSpec.Id"/> albo <see cref="PanelSpec.Id"/>);
/// <see cref="KindGroup"/> — zakładki (dzieci = panele, <see cref="Tab"/> = wybrana);
/// <see cref="KindBind"/> — sklejone okna.
/// Okno najwyższego poziomu ma prostokąt w ułamkach obszaru (<see cref="X"/>..<see cref="H"/>), kolejność <see cref="Z"/>,
/// maksymalizację w obszarze i — gdy odpięte do osobnego okna Windows — geometrię tego okna (jednostki WPF ekranu wirtualnego).
/// </summary>
public sealed class PanelNode
{
    public const string KindPanel = "panel";
    public const string KindGroup = "group";
    public const string KindBind = "bind";

    public string Kind { get; set; } = KindPanel;
    public int Id { get; set; }
    public List<PanelNode>? Children { get; set; }
    public int Tab { get; set; }

    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 0.5;
    public double H { get; set; } = 0.5;
    /// <summary>Dziecko Binda: marginesy w % obszaru Binda (lewy, górny, prawy, dolny).</summary>
    public double ML { get; set; }
    public double MT { get; set; }
    public double MR { get; set; }
    public double MB { get; set; }

    public int Z { get; set; }
    public bool Maximized { get; set; }

    public bool Detached { get; set; }
    public double? WinLeft { get; set; }
    public double? WinTop { get; set; }
    public double? WinWidth { get; set; }
    public double? WinHeight { get; set; }
    public bool WinMaximized { get; set; }

    [JsonIgnore] public bool IsPanel => Kind == KindPanel;
    [JsonIgnore] public bool IsGroup => Kind == KindGroup;
    [JsonIgnore] public bool IsBind => Kind == KindBind;
    [JsonIgnore] public PRect Rect { get => new(X, Y, W, H); set { X = value.X; Y = value.Y; W = value.W; H = value.H; } }
    [JsonIgnore] public PRect Margins => new(ML, MT, MR, MB);

    /// <summary>Wszystkie panele w tym oknie (zakładki, dzieci Binda), w kolejności.</summary>
    public IEnumerable<int> PanelIds()
    {
        if (IsPanel) { yield return Id; yield break; }
        foreach (var c in Children ?? []) foreach (var id in c.PanelIds()) yield return id;
    }

    public PanelNode Clone()
    {
        var n = (PanelNode)MemberwiseClone();
        n.Children = Children?.Select(c => c.Clone()).ToList();
        return n;
    }

    public static PanelNode Single(int id, PRect r) => new() { Id = id, Rect = r };
}

/// <summary>Nazwany workspace: cały układ okien i paneli (bez rysunków — te należą do sesji).</summary>
public sealed class WorkspaceEntry
{
    public string Name { get; set; } = "Main";
    public ChartLayoutState Layout { get; set; } = new();

    public WorkspaceEntry Clone() => new() { Name = Name, Layout = Layout.Clone() };
}

/// <summary>
/// Model okien paneli obszaru roboczego (bez WPF): migracja ze starych slotów, przyciąganie krawędzi, wolne miejsce dla nowego panelu,
/// Bind (marginesy %) i Unbind, Group (zakładki), zamykanie, z-order, łączenie workspace'u z sesją.
/// </summary>
public static class PanelLayout
{
    /// <summary>Najmniejszy rozmiar okna w ułamkach obszaru (zapis; widok pilnuje minimum w pikselach).</summary>
    public const double MinFrac = 0.04;

    // ───────────────────────── migracja starego układu (sloty) ─────────────────────────
    /// <summary>Prostokąty slotów starego układu "1", "2h", "2v", "3", "4" z rozdzielaczami a (główna oś) i b (druga oś).</summary>
    public static PRect[] SlotRects(string layout, double a, double b) => layout switch
    {
        "2h" => [new(0, 0, a, 1), new(a, 0, 1 - a, 1)],
        "2v" => [new(0, 0, 1, a), new(0, a, 1, 1 - a)],
        "3" => [new(0, 0, a, 1), new(a, 0, 1 - a, b), new(a, b, 1 - a, 1 - b)],
        "4" => [new(0, 0, a, b), new(a, 0, 1 - a, b), new(0, b, a, 1 - b), new(a, b, 1 - a, 1 - b)],
        _ => [new(0, 0, 1, 1)],
    };

    /// <summary>Stary zapis (sloty + odpięte okna) → okna obszaru: wykres w slocie dostaje prostokąt slotu, odpięty — swoje okno Windows.</summary>
    public static List<PanelNode> Migrate(ChartLayoutState st)
    {
        var rects = SlotRects(ChartLayouts.Normalize(st.Layout), st.SplitA, st.SplitB);
        var nodes = new List<PanelNode>();
        var cascade = 0;
        foreach (var c in st.Charts)
        {
            if (!c.Detached && c.Slot >= 0 && c.Slot < rects.Length) { nodes.Add(PanelNode.Single(c.Id, rects[c.Slot])); continue; }
            var r = new PRect(0.1 + 0.03 * cascade, 0.1 + 0.03 * cascade, 0.5, 0.5); cascade++;
            nodes.Add(new PanelNode
            {
                Id = c.Id, Rect = r, Detached = c.Detached,
                WinLeft = c.Left, WinTop = c.Top, WinWidth = c.Width, WinHeight = c.Height, WinMaximized = c.Maximized,
            });
        }
        for (var i = 0; i < nodes.Count; i++) nodes[i].Z = i + 1;
        return nodes;
    }

    // ───────────────────────── naprawa stanu z pliku ─────────────────────────
    /// <summary>
    /// Nadaje panelom unikalne Id, przelicza stary układ (gdy brak okien), usuwa okna nieznanych paneli i duplikaty, rozpuszcza puste Groupy/Bindy,
    /// panele bez okna dostają wolne miejsce, przycina prostokąty do obszaru, numeruje Z.
    /// </summary>
    public static void Normalize(ChartLayoutState st)
    {
        st.Panels ??= [];
        st.Panels.RemoveAll(p => p is null || !PanelSpec.Known.Contains(p.Kind));
        var used = new HashSet<int>();
        var next = Math.Max(st.Charts.Select(c => c.Id).DefaultIfEmpty(0).Max(), st.Panels.Select(p => p.Id).DefaultIfEmpty(0).Max()) + 1;
        foreach (var c in st.Charts) { if (c.Id <= 0 || !used.Add(c.Id)) { c.Id = next++; used.Add(c.Id); } }
        foreach (var p in st.Panels) { if (p.Id <= 0 || !used.Add(p.Id)) { p.Id = next++; used.Add(p.Id); } }

        st.Windows ??= Migrate(st);
        var seen = new HashSet<int>();
        var fixedNodes = new List<PanelNode>();
        foreach (var n in st.Windows.Where(n => n is not null).OrderBy(n => n.Z))
            if (Clean(n, used, seen) is { } c) fixedNodes.Add(c);
        st.Windows = fixedNodes;
        foreach (var n in st.Windows) { ClampTop(n); if (n.IsBind) foreach (var ch in n.Children!) ClampMargins(ch); }
        foreach (var id in st.Charts.Select(c => c.Id).Concat(st.Panels.Select(p => p.Id)))
            if (!seen.Contains(id)) { var r = FreeSpot(st.Windows.Where(w => !w.Detached).Select(w => w.Rect), 0.3, 0.3) ?? Cascade(st.Windows, 0.02, 0.03, 0.5, 0.5); st.Windows.Add(new PanelNode { Id = id, Rect = r, Z = int.MaxValue }); seen.Add(id); }
        Renumber(st.Windows);
    }

    private static PanelNode? Clean(PanelNode n, HashSet<int> known, HashSet<int> seen)
    {
        n.Kind = n.Kind is PanelNode.KindGroup or PanelNode.KindBind ? n.Kind : PanelNode.KindPanel;
        if (n.IsPanel) { n.Children = null; return known.Contains(n.Id) && seen.Add(n.Id) ? n : null; }
        var kids = new List<PanelNode>();
        foreach (var c in n.Children ?? [])
        {
            if (c is null) continue;
            if (n.IsGroup)
            {
                foreach (var id in c.PanelIds().ToList()) if (known.Contains(id) && seen.Add(id)) kids.Add(new PanelNode { Id = id });   // zakładka = zawsze pojedynczy panel
            }
            else
            {
                if (c.IsBind) { foreach (var gc in c.Children ?? []) if (Clean(gc, known, seen) is { } x) kids.Add(x); continue; }   // Bind w Bindzie spłaszczony
                if (Clean(c, known, seen) is { } k) kids.Add(k);
            }
        }
        if (kids.Count == 0) return null;
        if (kids.Count == 1 && (n.IsGroup || n.IsBind))
        {
            var only = kids[0];
            CopyFrame(n, only);
            return only;
        }
        n.Children = kids;
        if (n.IsGroup) n.Tab = Math.Clamp(n.Tab, 0, kids.Count - 1);
        return n;
    }

    /// <summary>Przenosi „ramę” okna (prostokąt, marginesy w Bindzie, Z, maksymalizację, odpięcie) z <paramref name="from"/> na <paramref name="to"/>.</summary>
    private static void CopyFrame(PanelNode from, PanelNode to)
    {
        to.Rect = from.Rect; to.ML = from.ML; to.MT = from.MT; to.MR = from.MR; to.MB = from.MB;
        to.Z = from.Z; to.Maximized = from.Maximized;
        to.Detached = from.Detached; to.WinLeft = from.WinLeft; to.WinTop = from.WinTop; to.WinWidth = from.WinWidth; to.WinHeight = from.WinHeight; to.WinMaximized = from.WinMaximized;
    }

    private static double Fix(double v, double def) => double.IsNaN(v) || double.IsInfinity(v) ? def : v;

    private static void ClampTop(PanelNode n)
    {
        var w = Math.Clamp(Fix(n.W, 0.5), MinFrac, 1); var h = Math.Clamp(Fix(n.H, 0.5), MinFrac, 1);
        var x = Math.Clamp(Fix(n.X, 0), 0, 1 - w); var y = Math.Clamp(Fix(n.Y, 0), 0, 1 - h);
        n.Rect = new PRect(x, y, w, h);
        n.ML = n.MT = n.MR = n.MB = 0;
    }

    private static void ClampMargins(PanelNode c)
    {
        double l = Math.Clamp(Fix(c.ML, 0), 0, 100), t = Math.Clamp(Fix(c.MT, 0), 0, 100);
        double r = Math.Clamp(Fix(c.MR, 0), 0, 100 - l - 1), b = Math.Clamp(Fix(c.MB, 0), 0, 100 - t - 1);
        c.ML = l; c.MT = t; c.MR = r; c.MB = b;
        c.Detached = false; c.Maximized = false;
    }

    private static void Renumber(List<PanelNode> windows)
    {
        var i = 0;
        foreach (var n in windows.OrderBy(n => n.Z).ToList()) n.Z = ++i;
    }

    // ───────────────────────── wyszukiwanie ─────────────────────────
    /// <summary>Okno najwyższego poziomu, w którym jest panel <paramref name="id"/>.</summary>
    public static PanelNode? TopOf(IEnumerable<PanelNode> windows, int id) => windows.FirstOrDefault(w => w.PanelIds().Contains(id));

    /// <summary>Węzeł pojedynczego panelu i jego rodzic (null = okno najwyższego poziomu).</summary>
    public static (PanelNode? Node, PanelNode? Parent, PanelNode? Top) Find(IEnumerable<PanelNode> windows, int id)
    {
        foreach (var w in windows)
        {
            if (w.IsPanel) { if (w.Id == id) return (w, null, w); continue; }
            foreach (var c in w.Children!)
            {
                if (c.IsPanel) { if (c.Id == id) return (c, w, w); continue; }
                foreach (var g in c.Children!) if (g.Id == id) return (g, c, w);
            }
        }
        return (null, null, null);
    }

    public static void BringToFront(List<PanelNode> windows, PanelNode top)
    {
        if (!windows.Contains(top)) return;
        top.Z = windows.Max(w => w.Z) + 1;
        Renumber(windows);
    }

    // ───────────────────────── wspólne krawędzie ─────────────────────────
    /// <summary>
    /// Okna sklejone z łapaną krawędzią <paramref name="edge"/> okna <paramref name="self"/>:
    /// <c>Opp</c> = okna leżące po drugiej stronie tej krawędzi (ich przeciwna krawędź na tej samej linii),
    /// <c>Same</c> = okna po tej samej stronie, wyrównane do tej linii i stykające się z którymś z <c>Opp</c>.
    /// Przy ciągnięciu krawędzi wszystkie te krawędzie jadą razem, więc sąsiedzi się zmniejszają, zamiast być zasłaniani.
    /// </summary>
    public static (List<int> Same, List<int> Opp) LinkedEdge(PRect self, IReadOnlyList<PRect> others, SnapEdges edge, double tol)
    {
        var opposite = edge switch { SnapEdges.Left => SnapEdges.Right, SnapEdges.Right => SnapEdges.Left, SnapEdges.Top => SnapEdges.Bottom, _ => SnapEdges.Top };
        var vertical = edge is SnapEdges.Left or SnapEdges.Right;
        var pos = EdgeOf(self, edge);
        var same = new List<int>(); var opp = new List<int>();
        var sameRects = new List<PRect> { self }; var oppRects = new List<PRect>();
        bool Touch(PRect a, PRect b) => vertical ? a.Y < b.Bottom - 1 && b.Y < a.Bottom - 1 : a.X < b.Right - 1 && b.X < a.Right - 1;
        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = 0; i < others.Count; i++)
            {
                if (same.Contains(i) || opp.Contains(i)) continue;
                var o = others[i];
                if (Math.Abs(EdgeOf(o, opposite) - pos) <= tol && sameRects.Any(r => Touch(o, r))) { opp.Add(i); oppRects.Add(o); changed = true; }
                else if (Math.Abs(EdgeOf(o, edge) - pos) <= tol && oppRects.Any(r => Touch(o, r))) { same.Add(i); sameRects.Add(o); changed = true; }
            }
        }
        return (same, opp);
    }

    /// <summary>Krawędź prostokąta (pozycja w osi tej krawędzi).</summary>
    public static double EdgeOf(PRect r, SnapEdges edge) => edge switch
    {
        SnapEdges.Left => r.X, SnapEdges.Right => r.Right, SnapEdges.Top => r.Y, _ => r.Bottom,
    };

    /// <summary>Ten sam prostokąt z krawędzią <paramref name="edge"/> przesuniętą na <paramref name="pos"/> (przeciwna stoi).</summary>
    public static PRect WithEdge(PRect r, SnapEdges edge, double pos) => edge switch
    {
        SnapEdges.Left => PRect.Ltrb(pos, r.Y, r.Right, r.Bottom),
        SnapEdges.Right => PRect.Ltrb(r.X, r.Y, pos, r.Bottom),
        SnapEdges.Top => PRect.Ltrb(r.X, pos, r.Right, r.Bottom),
        _ => PRect.Ltrb(r.X, r.Y, r.Right, pos),
    };

    // ───────────────────────── przyciąganie ─────────────────────────
    /// <summary>
    /// Przyciąga przeciągane okno (piksele) do krawędzi obszaru i do krawędzi innych okien leżących obok (w promieniu <paramref name="threshold"/>).
    /// Przy przesuwie okno przesuwa się w całości (rozmiar bez zmian); przy zmianie rozmiaru ruszają się tylko złapane krawędzie.
    /// </summary>
    public static PRect Snap(PRect r, IEnumerable<PRect> others, double areaW, double areaH, double threshold, SnapEdges edges = SnapEdges.Move)
    {
        var list = others.ToList();
        var xs = new List<double> { 0, areaW }; var ys = new List<double> { 0, areaH };
        foreach (var o in list)
        {
            if (o.Y <= r.Bottom + threshold && o.Bottom >= r.Y - threshold) { xs.Add(o.X); xs.Add(o.Right); }
            if (o.X <= r.Right + threshold && o.Right >= r.X - threshold) { ys.Add(o.Y); ys.Add(o.Bottom); }
        }
        double Best(double v, List<double> targets) { var best = double.NaN; var d = threshold + 1e-9; foreach (var t in targets) { var dd = Math.Abs(t - v); if (dd <= d) { d = dd; best = t; } } return best; }

        double l = r.X, t = r.Y, rr = r.Right, b = r.Bottom;
        if (edges == SnapEdges.Move)
        {
            var bl = Best(l, xs); var br = Best(rr, xs);
            var dx = double.IsNaN(bl) ? double.NaN : bl - l; var dx2 = double.IsNaN(br) ? double.NaN : br - rr;
            var mx = double.IsNaN(dx) ? dx2 : double.IsNaN(dx2) ? dx : Math.Abs(dx) <= Math.Abs(dx2) ? dx : dx2;
            var bt = Best(t, ys); var bb = Best(b, ys);
            var dy = double.IsNaN(bt) ? double.NaN : bt - t; var dy2 = double.IsNaN(bb) ? double.NaN : bb - b;
            var my = double.IsNaN(dy) ? dy2 : double.IsNaN(dy2) ? dy : Math.Abs(dy) <= Math.Abs(dy2) ? dy : dy2;
            return r.Offset(double.IsNaN(mx) ? 0 : mx, double.IsNaN(my) ? 0 : my);
        }
        if (edges.HasFlag(SnapEdges.Left) && Best(l, xs) is var a && !double.IsNaN(a)) l = a;
        if (edges.HasFlag(SnapEdges.Right) && Best(rr, xs) is var c && !double.IsNaN(c)) rr = c;
        if (edges.HasFlag(SnapEdges.Top) && Best(t, ys) is var e && !double.IsNaN(e)) t = e;
        if (edges.HasFlag(SnapEdges.Bottom) && Best(b, ys) is var f && !double.IsNaN(f)) b = f;
        return PRect.Ltrb(l, t, rr, b);
    }

    // ───────────────────────── miejsce dla nowego panelu ─────────────────────────
    /// <summary>
    /// Pierwsze wolne miejsce obszaru (ułamki) nie mniejsze niż <paramref name="minW"/>×<paramref name="minH"/>: przeszukuje rogi przy krawędziach okien
    /// (od góry, od lewej) i rozciąga prostokąt do najbliższych przeszkód. null = brak miejsca.
    /// </summary>
    public static PRect? FreeSpot(IEnumerable<PRect> occupied, double minW, double minH)
    {
        var occ = occupied.ToList();
        const double eps = 1e-6;
        var xs = occ.Select(o => o.Right).Prepend(0).Where(x => x < 1 - eps).Distinct().OrderBy(x => x).ToList();
        var ys = occ.Select(o => o.Bottom).Prepend(0).Where(y => y < 1 - eps).Distinct().OrderBy(y => y).ToList();
        foreach (var y in ys)
            foreach (var x in xs)
            {
                if (occ.Any(o => o.Contains(x + eps, y + eps))) continue;
                var right = occ.Where(o => o.X >= x - eps && o.Y < y + minH - eps && o.Bottom > y + eps).Select(o => o.X).Append(1.0).Min();
                var w = right - x;
                if (w < minW - eps) continue;
                var bottom = occ.Where(o => o.Y >= y - eps && o.X < x + w - eps && o.Right > x + eps).Select(o => o.Y).Append(1.0).Min();
                var r = new PRect(x, y, w, bottom - y);
                if (r.H < minH - eps || occ.Any(o => o.Intersects(r))) continue;
                return r;
            }
        return null;
    }

    /// <summary>Kaskada: nad najwyżej leżącym oknem, przesunięta o (dx, dy); rozmiar domyślny, w granicach obszaru.</summary>
    public static PRect Cascade(IEnumerable<PanelNode> windows, double dx, double dy, double w, double h)
    {
        var top = windows.Where(n => !n.Detached).OrderByDescending(n => n.Z).FirstOrDefault();
        var x = top is null ? 0 : top.X + dx; var y = top is null ? 0 : top.Y + dy;
        w = Math.Min(w, 1); h = Math.Min(h, 1);
        if (x + w > 1) x = Math.Max(0, 1 - w);
        if (y + h > 1) y = Math.Max(0, 1 - h);
        return new PRect(x, y, w, h);
    }

    /// <summary>Nowe okno panelu: pierwsze wolne miejsce, a gdy go brak — kaskadą nad innymi. Okno ląduje na wierzchu.</summary>
    public static PanelNode Place(List<PanelNode> windows, int id, double minW, double minH, double dx, double dy, double defW = 0.5, double defH = 0.5)
    {
        var r = FreeSpot(windows.Where(w => !w.Detached).Select(w => w.Maximized ? new PRect(0, 0, 1, 1) : w.Rect), minW, minH)
                ?? Cascade(windows, dx, dy, defW, defH);   // bez wolnego miejsca: luźno, kaskadą — user ustawia sam (user 11.12: automatyczne dzielenie odrzucone)
        var n = new PanelNode { Id = id, Rect = r, Z = windows.Select(w => w.Z).DefaultIfEmpty(0).Max() + 1 };
        windows.Add(n);
        return n;
    }

    // ───────────────────────── Bind ─────────────────────────
    /// <summary>Prostokąt dziecka Binda w ułamkach obszaru (z marginesów % i prostokąta Binda).</summary>
    public static PRect ChildRect(PRect bind, PanelNode child) =>
        PRect.Ltrb(bind.X + child.ML / 100 * bind.W, bind.Y + child.MT / 100 * bind.H, bind.Right - child.MR / 100 * bind.W, bind.Bottom - child.MB / 100 * bind.H);

    private static void SetMargins(PanelNode child, PRect r, PRect bind)
    {
        child.ML = (r.X - bind.X) / bind.W * 100; child.MT = (r.Y - bind.Y) / bind.H * 100;
        child.MR = (bind.Right - r.Right) / bind.W * 100; child.MB = (bind.Bottom - r.Bottom) / bind.H * 100;
    }

    /// <summary>
    /// Skleja okna w jedno okno Bind: prostokąt = suma prostokątów, każde dziecko zachowuje położenie i rozmiar (marginesy % Binda).
    /// Bind wśród wybranych rozpada się na swoje dzieci (bez zagnieżdżania). null = mniej niż 2 okna.
    /// </summary>
    public static PanelNode? CreateBind(List<PanelNode> windows, IEnumerable<PanelNode> pick)
    {
        var tops = pick.Distinct().Where(windows.Contains).Where(n => !n.Detached).ToList();
        var parts = new List<(PanelNode Node, PRect Rect)>();
        foreach (var n in tops)
        {
            var r = n.Rect;
            if (n.IsBind) foreach (var c in n.Children!) parts.Add((c, ChildRect(r, c)));
            else parts.Add((n, r));
        }
        if (parts.Count < 2) return null;
        var u = parts.Skip(1).Aggregate(parts[0].Rect, (a, p) => PRect.Union(a, p.Rect));
        var bind = new PanelNode { Kind = PanelNode.KindBind, Rect = u, Children = [], Z = windows.Max(w => w.Z) + 1 };
        foreach (var (node, r) in parts)
        {
            node.Maximized = false; node.Detached = false; node.Z = 0;
            SetMargins(node, r, u);
            bind.Children!.Add(node);
        }
        foreach (var n in tops) windows.Remove(n);
        windows.Add(bind);
        Renumber(windows);
        return bind;
    }

    /// <summary>Unbind: dzieci wracają jako osobne okna w swoich bieżących miejscach.</summary>
    public static List<PanelNode> Unbind(List<PanelNode> windows, PanelNode bind)
    {
        if (!bind.IsBind || !windows.Contains(bind)) return [];
        var idx = windows.IndexOf(bind);
        windows.Remove(bind);
        var outList = new List<PanelNode>();
        var z = bind.Z;
        foreach (var c in bind.Children!)
        {
            c.Rect = ChildRect(bind.Rect, c);
            c.ML = c.MT = c.MR = c.MB = 0;
            c.Z = z;
            outList.Add(c);
        }
        windows.InsertRange(Math.Min(idx, windows.Count), outList);   // zostają na wysokości Binda (kolejność stabilna)
        Renumber(windows);
        return outList;
    }

    /// <summary>
    /// Rozdzielacz w Bindzie: krawędź na pozycji <paramref name="pos"/> (% Binda, pionowa gdy <paramref name="vertical"/>) przesuwa się na <paramref name="to"/>;
    /// ruszają się wszystkie dzieci, które jej dotykają. Pozycja przycinana tak, by żadne dziecko nie było węższe niż <paramref name="minPct"/>.
    /// </summary>
    public static double MoveBindEdge(PanelNode bind, bool vertical, double pos, double to, double minPct = 5, double tol = 0.5)
    {
        if (!bind.IsBind) return pos;
        var before = new List<PanelNode>(); var after = new List<PanelNode>();
        foreach (var c in bind.Children!)
        {
            var lo = vertical ? c.ML : c.MT; var hi = 100 - (vertical ? c.MR : c.MB);
            if (Math.Abs(hi - pos) <= tol) before.Add(c);
            if (Math.Abs(lo - pos) <= tol) after.Add(c);
        }
        if (before.Count == 0 && after.Count == 0) return pos;
        var min = before.Select(c => (vertical ? c.ML : c.MT) + minPct).Append(minPct).Max();
        var max = after.Select(c => 100 - (vertical ? c.MR : c.MB) - minPct).Append(100 - minPct).Min();
        var gap = before.Count > 0 && after.Count > 0 ? after.Select(c => vertical ? c.ML : c.MT).Min() - before.Select(c => 100 - (vertical ? c.MR : c.MB)).Max() : 0;
        to = Math.Clamp(to, min, Math.Max(min, max));
        foreach (var c in before) { if (vertical) c.MR = 100 - to; else c.MB = 100 - to; }
        foreach (var c in after) { if (vertical) c.ML = to + gap; else c.MT = to + gap; }
        return to;
    }

    // ───────────────────────── Group ─────────────────────────
    /// <summary>
    /// Upuszczenie okna <paramref name="source"/> (panel albo Group najwyższego poziomu) na nagłówek <paramref name="target"/>: jedno okno z zakładkami
    /// w miejscu celu; upuszczony panel jest wybraną zakładką. Cel może być dzieckiem Binda. null = nie da się (np. Bind jako źródło albo cel).
    /// </summary>
    public static PanelNode? Group(List<PanelNode> windows, PanelNode target, PanelNode source)
    {
        if (target == source || source.IsBind || target.IsBind || !windows.Contains(source)) return null;
        var ids = source.PanelIds().ToList();
        PanelNode group;
        if (target.IsGroup) group = target;
        else
        {
            group = new PanelNode { Kind = PanelNode.KindGroup, Children = [new PanelNode { Id = target.Id }] };
            CopyFrame(target, group);
            if (!Replace(windows, target, group)) return null;
        }
        foreach (var id in ids) group.Children!.Add(new PanelNode { Id = id });
        group.Tab = group.Children!.Count - ids.Count;
        windows.Remove(source);
        Renumber(windows);
        return group;
    }

    /// <summary>Wyjmuje zakładkę z Groupy jako osobne okno w <paramref name="rect"/> (ułamki obszaru); Group z jedną zakładką staje się zwykłym panelem.</summary>
    public static PanelNode? Ungroup(List<PanelNode> windows, int id, PRect rect)
    {
        var (node, parent, _) = Find(windows, id);
        if (node is null || parent is not { IsGroup: true } g) return null;
        g.Children!.Remove(node);
        g.Tab = Math.Clamp(g.Tab, 0, g.Children.Count - 1);
        if (g.Children.Count == 1) { var only = g.Children[0]; CopyFrame(g, only); Replace(windows, g, only); }
        var n = new PanelNode { Id = id, Rect = rect, Z = windows.Max(w => w.Z) + 1 };
        windows.Add(n);
        Renumber(windows);
        return n;
    }

    /// <summary>Podmienia węzeł (okno najwyższego poziomu albo dziecko Binda) na inny, zachowując miejsce na liście.</summary>
    private static bool Replace(List<PanelNode> windows, PanelNode old, PanelNode by)
    {
        var i = windows.IndexOf(old);
        if (i >= 0) { windows[i] = by; return true; }
        foreach (var w in windows.Where(w => w.IsBind))
        {
            var j = w.Children!.IndexOf(old);
            if (j >= 0) { w.Children[j] = by; return true; }
        }
        return false;
    }

    // ───────────────────────── zamykanie ─────────────────────────
    /// <summary>Usuwa panel z układu; Group z jedną zakładką → panel, Bind z jednym dzieckiem → zwykłe okno w miejscu tego dziecka.</summary>
    public static bool Remove(List<PanelNode> windows, int id)
    {
        var (node, parent, top) = Find(windows, id);
        if (node is null || top is null) return false;
        if (parent is null) { windows.Remove(node); Renumber(windows); return true; }
        parent.Children!.Remove(node);
        if (parent.IsGroup)
        {
            parent.Tab = Math.Clamp(parent.Tab, 0, Math.Max(0, parent.Children.Count - 1));
            if (parent.Children.Count == 1) { var only = parent.Children[0]; CopyFrame(parent, only); Replace(windows, parent, only); }
            else if (parent.Children.Count == 0) Remove(windows, parent);
        }
        if (top.IsBind && top.Children!.Count == 1)
        {
            var only = top.Children[0];
            var r = ChildRect(top.Rect, only);
            CopyFrame(top, only);
            only.Rect = r; only.ML = only.MT = only.MR = only.MB = 0;
            Replace(windows, top, only);
        }
        else if (top.IsBind && top.Children!.Count == 0) windows.Remove(top);
        Renumber(windows);
        return true;
    }

    private static void Remove(List<PanelNode> windows, PanelNode n)
    {
        if (windows.Remove(n)) return;
        foreach (var w in windows.Where(w => w.IsBind)) w.Children!.Remove(n);
    }

    // ───────────────────────── workspace ↔ sesja ─────────────────────────
    /// <summary>
    /// Układ do otwarcia sesji: okna i panele z workspace'u (globalnego), rysunki z sesji; wykres, który sesja zna (to samo Id), dostaje z sesji
    /// symbol, interwał i ETH/RTH. Wykresy sesji, których workspace nie ma, nie są otwierane (ich rysunki zostają, bo rysunki są per symbol).
    /// </summary>
    public static ChartLayoutState ForSession(ChartLayoutState workspace, ChartLayoutState? session)
    {
        var st = workspace.Clone();
        st.Drawings = session?.Drawings?.Clone();
        if (session is null) return st;
        foreach (var c in st.Charts)
        {
            if (session.Charts.FirstOrDefault(s => s.Id == c.Id) is not { } s || s.IsTpo != c.IsTpo) continue;
            c.Symbol = s.Symbol; c.Mode = s.Mode;
            if (!c.IsTpo) c.Interval = s.Interval;
        }
        if (session.Charts.FirstOrDefault(s => s.Id == st.Charts.ElementAtOrDefault(session.Active)?.Id) is not null) st.Active = session.Active;
        return st;
    }

    /// <summary>Lista workspace'ów po wczytaniu: bez pustych i powtórzonych nazw, co najmniej „Main”; zwraca poprawioną nazwę aktywnego.</summary>
    public static string NormalizeWorkspaces(List<WorkspaceEntry> list, string? active, ChartLayoutState fallback)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        list.RemoveAll(w => w is null || string.IsNullOrWhiteSpace(w.Name) || !names.Add(w.Name.Trim()));
        foreach (var w in list) { w.Name = w.Name.Trim(); w.Layout ??= fallback.Clone(); w.Layout.Drawings = null; }
        if (list.Count == 0) { var main = fallback.Clone(); main.Drawings = null; list.Add(new WorkspaceEntry { Name = "Main", Layout = main }); }
        return list.FirstOrDefault(w => string.Equals(w.Name, active, StringComparison.OrdinalIgnoreCase))?.Name ?? list[0].Name;
    }

    /// <summary>Nazwa wolna na liście (bez rozróżniania wielkości liter).</summary>
    public static bool NameFree(IEnumerable<WorkspaceEntry> list, string name, WorkspaceEntry? except = null) =>
        !string.IsNullOrWhiteSpace(name) && !list.Any(w => w != except && string.Equals(w.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
}
