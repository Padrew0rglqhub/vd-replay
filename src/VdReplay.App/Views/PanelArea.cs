using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Replay;

namespace VdReplay.App.Views;

/// <summary>
/// Obszar roboczy głównego okna: okna paneli (<see cref="PanelFrame"/>) w prostokątach z modelu <see cref="ChartWorkspace.Windows"/> (ułamki obszaru),
/// w kolejności Z. Okna przesuwa się za nagłówek i zmienia rozmiar krawędziami (przyciąganie ok. 8 px), klik wyciąga okno na wierzch.
/// Odpięte okna rysuje <see cref="PanelWindowManager"/>. DataContext = <see cref="ChartWorkspace"/>.
/// </summary>
public sealed class PanelAreaView : Canvas
{
    /// <summary>Magnes krawędzi okien [px] — ustawienia → Windows &amp; workspaces (AppSettings.SnapPx).</summary>
    internal static double SnapPx { get; set; } = VdReplay.Core.Settings.AppSettings.DefaultSnapPx;
    internal const double MinW = 220, MinH = 140;
    private ChartWorkspace? _ws;
    private readonly List<PanelFrame> _frames = [];

    public PanelAreaView()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        DataContextChanged += (_, _) => Attach();
        SizeChanged += (_, _) => { if (_ws is not null) _ws.AreaSize = new Size(ActualWidth, ActualHeight); Place(); };
    }

    internal ChartWorkspace? Workspace => _ws;
    internal IReadOnlyList<PanelFrame> Frames => _frames;
    private SnapLayouts? _snaps;
    /// <summary>„Snap Layouts” (pasek układów przy górnej krawędzi, połówki/ćwiartki przy krawędziach) dla przeciąganych okien.</summary>
    internal SnapLayouts Snaps => _snaps ??= new SnapLayouts(this);

    /// <summary>Karty wykresów widoczne w obszarze (zakładki w tle się nie liczą).</summary>
    internal IEnumerable<ChartCardView> Cards => _frames.SelectMany(f => f.ShownCards());

    /// <summary>Karta aktywnego wykresu, jeśli stoi w obszarze, inaczej pierwsza.</summary>
    public ChartCardView ActiveCard
    {
        get
        {
            var cards = Cards.ToList();
            return cards.FirstOrDefault(c => c.DataContext is ChartViewModel { IsActive: true }) ?? cards.First();
        }
    }

    private static readonly List<WeakReference<PanelAreaView>> Areas = [];

    /// <summary>Obszar pokazujący dany workspace (ostatnio podpięty) — dla pędzla Bind z listwy i menu menu.</summary>
    internal static PanelAreaView? Of(ChartWorkspace ws)
    {
        Areas.RemoveAll(w => !w.TryGetTarget(out _));
        for (var i = Areas.Count - 1; i >= 0; i--) if (Areas[i].TryGetTarget(out var a) && a._ws == ws) return a;
        return null;
    }

    // ───────────────────────── pędzel Bind ─────────────────────────
    private BrushLayer? _brush;
    internal BrushLayer? BrushLayerView => _brush;

    internal void StartBrush(int? preselect = null)
    {
        if (_ws is null) return;
        if (_brush is not null) EndBrush(_brush);
        var pre = preselect is { } id ? _frames.Where(f => f.Node.PanelIds().Contains(id)) : [];
        _brush = new BrushLayer(this, pre.ToList()) { Width = ActualWidth, Height = ActualHeight };
        SetZIndex(_brush, int.MaxValue);
        Children.Add(_brush);
        BindBrush.Current = this;
        _brush.Focus();
        Toast.Show("Paint over the panels to bind — Esc or right click cancels");
    }

    internal void EndBrush(BrushLayer b)
    {
        Children.Remove(b);
        if (_brush == b) _brush = null;
        if (BindBrush.Current == this) BindBrush.Current = null;
    }

    private void Attach()
    {
        if (_ws is not null) _ws.LayoutChanged -= Rebuild;
        _ws = DataContext as ChartWorkspace;
        if (_ws is null) return;
        Areas.Add(new WeakReference<PanelAreaView>(this));
        _ws.LayoutChanged += Rebuild;
        Rebuild();
    }

    /// <summary>Zdejmuje element z poprzedniego rodzica (karta wędruje między oknami, zakładkami i Bindem).</summary>
    internal static void Unparent(FrameworkElement el)
    {
        switch (el.Parent)
        {
            case Panel p: p.Children.Remove(el); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
    }

    internal void Rebuild()
    {
        if (_ws is null) return;
        foreach (var f in _frames) f.Release();
        if (_brush is not null) _brush.Cancel();
        Children.Clear(); _frames.Clear();
        foreach (var n in _ws.Windows.Where(w => !w.Detached).OrderBy(w => w.Z))
        {
            var f = new PanelFrame(_ws, n, this);
            _frames.Add(f);
            Children.Add(f);
        }
        Place();
    }

    /// <summary>Ustawia okna według prostokątów modelu (po zmianie rozmiaru obszaru albo przebudowie).</summary>
    internal void Place()
    {
        var w = ActualWidth > 0 ? ActualWidth : Width; var h = ActualHeight > 0 ? ActualHeight : Height;
        if (double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0) return;
        var z = 0;
        foreach (var f in _frames.OrderBy(f => f.Node.Maximized ? int.MaxValue : f.Node.Z))
        {
            var r = f.Node.Maximized ? new PRect(0, 0, w, h) : f.Node.Rect.Scale(w, h);
            SetPx(f, r);
            SetZIndex(f, ++z);
        }
    }

    internal static void SetPx(FrameworkElement f, PRect r)
    {
        SetLeft(f, Math.Round(r.X)); SetTop(f, Math.Round(r.Y));
        f.Width = Math.Max(0, Math.Round(r.Right) - Math.Round(r.X)); f.Height = Math.Max(0, Math.Round(r.Bottom) - Math.Round(r.Y));
    }

    internal PRect PxOf(PanelFrame f) => new(GetLeft(f), GetTop(f), f.Width, f.Height);

    /// <summary>Prostokąty pozostałych okien (piksele) — cele przyciągania.</summary>
    internal IEnumerable<PRect> Others(PanelFrame self) => _frames.Where(f => f != self && !f.Node.Maximized).Select(PxOf);

    internal void ToFront(PanelFrame f)
    {
        if (_ws is null) return;
        _ws.BringToFront(f.Node);
        if (!f.Node.Maximized && _frames.Any(x => x.Node.Maximized)) return;
        var max = Children.OfType<PanelFrame>().Select(GetZIndex).DefaultIfEmpty(0).Max();   // tylko okna — nakładki (Snap Layouts, pędzel Bind) zostają nad nimi
        if (GetZIndex(f) < max) SetZIndex(f, max + 1);
    }

    /// <summary>Okno (albo dziecko Binda), którego nagłówek jest pod punktem — cel upuszczenia (Group). Pomija przeciągane okno.</summary>
    internal PanelFrame? HeaderTargetAt(Point p, PanelFrame dragged)
    {
        foreach (var f in _frames.Where(f => f != dragged).OrderByDescending(GetZIndex))
        {
            var r = PxOf(f);
            if (!r.Contains(p.X, p.Y)) continue;
            var local = TranslatePoint(p, f);
            if (f.InputHitTest(local) is not DependencyObject hit) return null;
            var owner = PanelFrame.FrameOf(hit) ?? f;
            return PanelFrame.IsHandle(hit, owner) && !owner.Node.IsBind ? owner : null;
        }
        return null;
    }
}

/// <summary>
/// Okno panelu w obszarze roboczym (albo w odpiętym oknie Windows): pojedynczy panel, Group (pasek zakładek) albo Bind (cienki nagłówek + dzieci
/// w marginesach %, rozdzielacze w szczelinach). Okno najwyższego poziomu w obszarze ma uchwyty zmiany rozmiaru na krawędziach i rogach.
/// </summary>
public sealed class PanelFrame : Border
{
    internal const string HandleTag = "PanelDrag";
    internal const string TabTag = "PanelTab";
    private const double Inset = 4;   // połowa szczeliny między oknami
    private const double BindInset = 3;

    private readonly ChartWorkspace _ws;
    private readonly PanelAreaView? _area;
    private readonly Grid _root = new();
    private readonly List<FrameworkElement> _content = [];
    private Canvas? _bindBody;
    private readonly List<(PanelNode Child, PanelFrame Frame)> _bindKids = [];

    internal PanelNode Node { get; }
    internal bool IsChild { get; }
    internal bool InWindow { get; }

    internal PanelFrame(ChartWorkspace ws, PanelNode node, PanelAreaView? area, bool child = false, bool inWindow = false)
    {
        _ws = ws; Node = node; _area = area; IsChild = child; InWindow = inWindow;
        // Bind = jedno okno: wspólna ramka wokół nagłówka i dzieci
        Child = node.IsBind ? new Border { Background = Res("BackBrush"), BorderBrush = Res("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(2, 0, 2, 2), Child = _root } : _root;
        Padding = child ? new Thickness(BindInset) : inWindow ? new Thickness(0) : new Thickness(Inset);
        Background = Brushes.Transparent;
        Build();
        if (!child)
        {
            AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler(OnPreviewDown), true);
            PreviewMouseLeftButtonDown += OnPreviewLeftDown;
            if (!inWindow && area is not null) AddGrips();
        }
    }

    /// <summary>Najbliższa ramka zawierająca element.</summary>
    internal static PanelFrame? FrameOf(DependencyObject? d)
    {
        while (d is not null and not PanelFrame) d = ParentOf(d);
        return d as PanelFrame;
    }

    private static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    /// <summary>Czy element (pod myszą) leży na nagłówku okna <paramref name="frame"/> (tytuł, puste tło paska), a nie na przycisku czy polu.</summary>
    internal static bool IsHandle(DependencyObject? d, PanelFrame frame)
    {
        while (d is not null && d != frame)
        {
            if (d is ButtonBase or TextBoxBase or Thumb or ScrollBar or ComboBox) return false;
            if (d is FrameworkElement { Tag: HandleTag }) return true;
            if (d is FrameworkElement { Tag: TabTag }) return false;
            d = ParentOf(d);
        }
        return false;
    }

    private static FrameworkElement? TabOf(DependencyObject? d, PanelFrame frame)
    {
        while (d is not null && d != frame)
        {
            if (d is ButtonBase) return null;
            if (d is FrameworkElement { Tag: TabTag } fe) return fe;
            d = ParentOf(d);
        }
        return null;
    }

    internal IEnumerable<ChartCardView> ShownCards()
    {
        foreach (var e in _content) if (e is ChartCardView c) yield return c;
        foreach (var (_, f) in _bindKids) foreach (var c in f.ShownCards()) yield return c;
    }

    /// <summary>Przed przebudową: karty wracają do puli (zdejmowane z tej ramki).</summary>
    internal void Release()
    {
        foreach (var e in _content) if (e.Parent is DependencyObject p && FrameOf(p) == this) PanelAreaView.Unparent(e);   // karta mogła już przejść do innej ramki
        foreach (var (_, f) in _bindKids) f.Release();
    }

    // ───────────────────────── zawartość ─────────────────────────
    private FrameworkElement ContentFor(int id)
    {
        FrameworkElement el = _ws.PanelOf(id) switch
        {
            ChartViewModel c => c.Card,
            PanelViewModel p => p.View,
            _ => new TextBlock { Text = "?" },
        };
        PanelAreaView.Unparent(el);
        _content.Add(el);
        return el;
    }

    private void Build()
    {
        if (Node.IsPanel) { _root.Children.Add(ContentFor(Node.Id)); return; }
        if (Node.IsGroup) { BuildGroup(); return; }
        BuildBind();
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    private void BuildGroup()
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
        for (var i = 0; i < Node.Children!.Count; i++)
        {
            var id = Node.Children[i].Id;
            var sel = i == Node.Tab;
            var tab = new Border
            {
                Tag = TabTag, DataContext = id, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 4, 2, 0), CornerRadius = new CornerRadius(8, 8, 0, 0),
                Background = sel ? Res("PanelBrush") : Brushes.Transparent, BorderBrush = sel ? Res("LineBrush") : Brushes.Transparent, BorderThickness = new Thickness(1, 1, 1, 0),
                Child = new TextBlock { Text = _ws.TitleOf(id), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Res(sel ? "TextBrush" : "MutedBrush") },
                ToolTip = "Drag the tab out of the window to take it out of the group",
            };
            strip.Children.Add(tab);
        }
        var bar = new Border { Tag = HandleTag, Background = Brushes.Transparent, Child = strip };
        _root.Children.Add(bar);
        var host = new Border { Child = ContentFor(Node.Children[Node.Tab].Id) };
        Grid.SetRow(host, 1);
        _root.Children.Add(host);
    }

    private void BuildBind()
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var head = new Grid { Tag = HandleTag, Background = Res("BackBrush") };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var menu = PanelHeader.Button("IconMenu", "Bind menu", b => PanelMenu.Show(_ws, Node.PanelIds().First(), b));
        head.Children.Add(menu);
        var title = new TextBlock { Text = "Bind · " + string.Join(" + ", Node.PanelIds().Select(_ws.TitleOf)), FontSize = 11.5, Foreground = Res("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(title, 1); head.Children.Add(title);
        var btns = PanelHeader.FrameButtons(_ws, Node.PanelIds().First(), wholeWindow: true);
        Grid.SetColumn(btns, 2); head.Children.Add(btns);
        _root.Children.Add(head);

        _bindBody = new Canvas { Background = Brushes.Transparent, ClipToBounds = true };
        Grid.SetRow(_bindBody, 1);
        foreach (var c in Node.Children!)
        {
            var f = new PanelFrame(_ws, c, null, child: true);
            _bindKids.Add((c, f));
            _bindBody.Children.Add(f);
        }
        _bindBody.SizeChanged += (_, _) => LayoutBind();
        _bindBody.MouseMove += OnBindMouseMove;
        _bindBody.MouseLeftButtonDown += OnBindDown;
        _root.Children.Add(_bindBody);
    }

    private void LayoutBind()
    {
        if (_bindBody is null) return;
        var w = _bindBody.ActualWidth; var h = _bindBody.ActualHeight;
        foreach (var (c, f) in _bindKids)
            PanelAreaView.SetPx(f, PanelLayout.ChildRect(new PRect(0, 0, w, h), c));
    }

    /// <summary>Zrzuty: wymusza ułożenie dzieci Binda przy znanym rozmiarze.</summary>
    internal void ForceBindLayout() { LayoutBind(); foreach (var (_, f) in _bindKids) f.ForceBindLayout(); }

    // ───────────────────────── rozdzielacze w Bindzie ─────────────────────────
    private (bool Vertical, double Pos)? EdgeAt(Point p)
    {
        if (_bindBody is null) return null;
        var w = _bindBody.ActualWidth; var h = _bindBody.ActualHeight;
        if (w <= 0 || h <= 0) return null;
        var tolX = (BindInset * 2 + 2) / w * 100; var tolY = (BindInset * 2 + 2) / h * 100;
        var px = p.X / w * 100; var py = p.Y / h * 100;
        (bool, double)? best = null; var bd = double.MaxValue;
        foreach (var (c, _) in _bindKids)
        {
            foreach (var e in new[] { c.ML, 100 - c.MR })
                if (e > 0.5 && e < 99.5 && Math.Abs(e - px) <= tolX && py >= c.MT - 1 && py <= 100 - c.MB + 1 && Math.Abs(e - px) / tolX < bd) { bd = Math.Abs(e - px) / tolX; best = (true, e); }
            foreach (var e in new[] { c.MT, 100 - c.MB })
                if (e > 0.5 && e < 99.5 && Math.Abs(e - py) <= tolY && px >= c.ML - 1 && px <= 100 - c.MR + 1 && Math.Abs(e - py) / tolY < bd) { bd = Math.Abs(e - py) / tolY; best = (false, e); }
        }
        return best;
    }

    private (bool Vertical, double Pos)? _split;

    private void OnBindMouseMove(object sender, MouseEventArgs e)
    {
        if (_bindBody is null) return;
        var p = e.GetPosition(_bindBody);
        if (_split is { } s && e.LeftButton == MouseButtonState.Pressed)
        {
            var to = s.Vertical ? p.X / _bindBody.ActualWidth * 100 : p.Y / _bindBody.ActualHeight * 100;
            var at = PanelLayout.MoveBindEdge(Node, s.Vertical, s.Pos, to);
            _split = (s.Vertical, at);
            LayoutBind();
            return;
        }
        if (e.OriginalSource != _bindBody) return;
        _bindBody.Cursor = EdgeAt(p) is { } edge ? (edge.Vertical ? Cursors.SizeWE : Cursors.SizeNS) : null;
    }

    private void OnBindDown(object sender, MouseButtonEventArgs e)
    {
        if (_bindBody is null || e.OriginalSource != _bindBody || EdgeAt(e.GetPosition(_bindBody)) is not { } edge) return;
        _split = edge;
        _bindBody.CaptureMouse();
        _bindBody.MouseLeftButtonUp += EndSplit;
        _bindBody.LostMouseCapture += EndSplitLost;
        e.Handled = true;
    }

    private void EndSplitLost(object sender, MouseEventArgs e) => FinishSplit();
    private void EndSplit(object sender, MouseButtonEventArgs e) { FinishSplit(); _bindBody?.ReleaseMouseCapture(); }

    private void FinishSplit()
    {
        if (_bindBody is null || _split is null) return;
        _split = null;
        _bindBody.MouseLeftButtonUp -= EndSplit; _bindBody.LostMouseCapture -= EndSplitLost;
        _ws.BindResized();
    }

    // ───────────────────────── mysz: aktywacja, przesuw, zakładki ─────────────────────────
    private void OnPreviewDown(object sender, MouseButtonEventArgs e)
    {
        if (_area is not null) _area.ToFront(this);
        // panel bez wykresu pod myszą = aktywny panel (wykres ustawia się sam — karta)
        DependencyObject? d = e.OriginalSource as DependencyObject;
        while (d is not null && d != this)
        {
            if (d is FrameworkElement { DataContext: PanelViewModel p }) { _ws.SetActivePanel(p.Id); return; }
            if (d is FrameworkElement { DataContext: ChartViewModel }) return;
            d = ParentOf(d);
        }
    }

    private enum DragMode { None, Move, Resize, Tab }
    private DragMode _mode;
    private Point _p0;
    private PRect _r0, _cur;
    private SnapEdges _edges;
    private bool _moved;
    private PanelFrame? _target;
    private PRect? _snapZone;
    private int _tabId;
    private FrameworkElement? _tabEl;
    /// <summary>Wspólne krawędzie łapane przy zmianie rozmiaru: okna, których krawędź jedzie razem z naszą.</summary>
    private readonly List<(SnapEdges Edge, List<(PanelFrame F, PRect R0)> Same, List<(PanelFrame F, PRect R0)> Opp)> _links = [];

    private void OnPreviewLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (BindBrush.Active) return;   // malowanie pędzlem Bind ma pierwszeństwo
        var src = e.OriginalSource as DependencyObject;
        if (TabOf(src, this) is { DataContext: int tabId } tab && FrameOf(tab) is { } tabFrame && tabFrame.Node.IsGroup)
        {
            _mode = DragMode.Tab; _tabId = tabId; _tabEl = tab;
            Begin(e);
            return;
        }
        if (!IsHandle(src, this)) return;
        if (InWindow) { if (Window.GetWindow(this) is { } w && e.ClickCount == 1) { try { w.DragMove(); } catch (InvalidOperationException) { } } e.Handled = true; return; }
        if (_area is null || Node.Maximized) return;
        _mode = DragMode.Move;
        Begin(e);
    }

    private void Begin(MouseButtonEventArgs e)
    {
        if (_area is null && _mode != DragMode.Tab) { _mode = DragMode.None; return; }
        _p0 = e.GetPosition((IInputElement?)_area ?? this);
        _r0 = _cur = _area is null ? default : _area.PxOf(this);
        _moved = false; _target = null; _snapZone = null;
        CaptureMouse();
        MouseMove += OnDragMove;
        MouseLeftButtonUp += OnDragUp;
        LostMouseCapture += OnDragLost;
        e.Handled = true;
    }

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (_mode == DragMode.None) return;
        var p = e.GetPosition((IInputElement?)_area ?? this);
        var dx = p.X - _p0.X; var dy = p.Y - _p0.Y;
        if (!_moved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
        _moved = true;
        if (_area is null) return;
        var aw = _area.ActualWidth; var ah = _area.ActualHeight;
        switch (_mode)
        {
            case DragMode.Move:
            {
                var r = _r0.Offset(dx, dy);
                r = new PRect(Math.Clamp(r.X, 0, Math.Max(0, aw - r.W)), Math.Clamp(r.Y, 0, Math.Max(0, ah - r.H)), r.W, r.H);
                r = PanelLayout.Snap(r, _area.Others(this), aw, ah, PanelAreaView.SnapPx);
                _cur = r;
                Canvas.SetLeft(this, Math.Round(r.X)); Canvas.SetTop(this, Math.Round(r.Y));
                _snapZone = _area.Snaps.Track(p);   // pasek układów u góry / krawędzie — ma pierwszeństwo przed upuszczeniem na nagłówek (Group)
                Opacity = _snapZone is not null || _area.Snaps.IsOpen ? 0.55 : 1;   // jak w Windows: przeciągane okno przepuszcza podgląd pola
                var t = Node.IsBind || _snapZone is not null ? null : _area.HeaderTargetAt(p, this);
                if (t != _target) { _target?.SetDropHint(false); _target = t; _target?.SetDropHint(true); }
                break;
            }
            case DragMode.Resize:
            {
                double l = _r0.X, tp = _r0.Y, rr = _r0.Right, b = _r0.Bottom;
                if (_edges.HasFlag(SnapEdges.Left)) l = Math.Clamp(l + dx, 0, rr - PanelAreaView.MinW);
                if (_edges.HasFlag(SnapEdges.Right)) rr = Math.Clamp(rr + dx, l + PanelAreaView.MinW, aw);
                if (_edges.HasFlag(SnapEdges.Top)) tp = Math.Clamp(tp + dy, 0, b - PanelAreaView.MinH);
                if (_edges.HasFlag(SnapEdges.Bottom)) b = Math.Clamp(b + dy, tp + PanelAreaView.MinH, ah);
                var linked = _links.SelectMany(k => k.Same.Concat(k.Opp)).Select(x => x.F).ToHashSet();
                var others = _area.Frames.Where(f => f != this && !f.Node.Maximized && !linked.Contains(f)).Select(_area.PxOf);
                var r = PanelLayout.Snap(PRect.Ltrb(l, tp, rr, b), others, aw, ah, PanelAreaView.SnapPx, _edges);
                if (r.W < PanelAreaView.MinW || r.H < PanelAreaView.MinH) r = PRect.Ltrb(l, tp, rr, b);
                var moved = new Dictionary<PanelFrame, PRect>();
                foreach (var (edge, same, opp) in _links)
                {
                    var vertical = edge is SnapEdges.Left or SnapEdges.Right;
                    var min = vertical ? PanelAreaView.MinW : PanelAreaView.MinH;
                    var far = edge is SnapEdges.Right or SnapEdges.Bottom;   // łapana krawędź = prawa/dolna naszego okna
                    var pos = PanelLayout.EdgeOf(r, edge);
                    // nikt po żadnej stronie nie może zejść poniżej minimum
                    foreach (var (_, r0) in same) pos = far ? Math.Max(pos, PanelLayout.EdgeOf(r0, vertical ? SnapEdges.Left : SnapEdges.Top) + min)
                                                         : Math.Min(pos, PanelLayout.EdgeOf(r0, vertical ? SnapEdges.Right : SnapEdges.Bottom) - min);
                    foreach (var (_, r0) in opp) pos = far ? Math.Min(pos, PanelLayout.EdgeOf(r0, vertical ? SnapEdges.Right : SnapEdges.Bottom) - min)
                                                        : Math.Max(pos, PanelLayout.EdgeOf(r0, vertical ? SnapEdges.Left : SnapEdges.Top) + min);
                    r = PanelLayout.WithEdge(r, edge, pos);
                    var oppEdge = edge switch { SnapEdges.Left => SnapEdges.Right, SnapEdges.Right => SnapEdges.Left, SnapEdges.Top => SnapEdges.Bottom, _ => SnapEdges.Top };
                    foreach (var (f, r0) in same) moved[f] = PanelLayout.WithEdge(moved.GetValueOrDefault(f, r0), edge, pos);
                    foreach (var (f, r0) in opp) moved[f] = PanelLayout.WithEdge(moved.GetValueOrDefault(f, r0), oppEdge, pos);
                }
                // zmiana rozmiaru nigdy nie przykrywa innych okien (przykrycie tylko przesunięciem za pasek):
                // łapana krawędź staje na pierwszym oknie, które ma przed sobą
                // user 11.12: okna jak w Windows — zmiana rozmiaru może przykryć inne okna (blokada na sąsiedzie z 09.12 wyłączona);
                // zostaje przyciąganie (Snap) i wspólne krawędzie sklejonych okien
                var blockers = new List<PRect>();
                foreach (var edge in new[] { SnapEdges.Left, SnapEdges.Right, SnapEdges.Top, SnapEdges.Bottom })
                {
                    if (!_edges.HasFlag(edge)) continue;
                    var vertical = edge is SnapEdges.Left or SnapEdges.Right;
                    var far = edge is SnapEdges.Right or SnapEdges.Bottom;
                    var start = PanelLayout.EdgeOf(_r0, edge);
                    var growing = new List<PRect> { r };
                    foreach (var k in _links.Where(k => k.Edge == edge)) growing.AddRange(k.Same.Select(x => moved.GetValueOrDefault(x.F, x.R0)));
                    var pos = PanelLayout.EdgeOf(r, edge);
                    foreach (var o in blockers)
                    {
                        if (!growing.Any(g => vertical ? o.Y < g.Bottom - 1 && g.Y < o.Bottom - 1 : o.X < g.Right - 1 && g.X < o.Right - 1)) continue;
                        if (far) { var near = vertical ? o.X : o.Y; if (near >= start - 1) pos = Math.Min(pos, near); }
                        else { var near = vertical ? o.Right : o.Bottom; if (near <= start + 1) pos = Math.Max(pos, near); }
                    }
                    if (pos == PanelLayout.EdgeOf(r, edge)) continue;
                    r = PanelLayout.WithEdge(r, edge, pos);
                    foreach (var k in _links.Where(k => k.Edge == edge))
                    {
                        var oppEdge = edge switch { SnapEdges.Left => SnapEdges.Right, SnapEdges.Right => SnapEdges.Left, SnapEdges.Top => SnapEdges.Bottom, _ => SnapEdges.Top };
                        foreach (var (f, r0) in k.Same) moved[f] = PanelLayout.WithEdge(moved.GetValueOrDefault(f, r0), edge, pos);
                        foreach (var (f, r0) in k.Opp) moved[f] = PanelLayout.WithEdge(moved.GetValueOrDefault(f, r0), oppEdge, pos);
                    }
                }
                foreach (var (f, fr) in moved) PanelAreaView.SetPx(f, fr);
                _cur = r;
                PanelAreaView.SetPx(this, r);
                break;
            }
            case DragMode.Tab:
                Cursor = new PRect(0, 0, aw, ah).Contains(p.X, p.Y) && !_area.PxOf(this).Contains(p.X, p.Y) ? Cursors.Hand : null;
                break;
        }
    }

    private void OnDragUp(object sender, MouseButtonEventArgs e)
    {
        var mode = _mode;
        var p = e.GetPosition((IInputElement?)_area ?? this);
        var linked = _links.SelectMany(k => k.Same.Concat(k.Opp)).Select(x => x.F).Distinct().ToList();
        EndDrag();
        ReleaseMouseCapture();
        if (_area is null && mode != DragMode.Tab) return;
        var aw = _area?.ActualWidth ?? 1; var ah = _area?.ActualHeight ?? 1;
        switch (mode)
        {
            case DragMode.Move when _moved:
                if (_snapZone is { } zone) { _ws.CommitRect(Node, zone); _snapZone = null; _area!.Place(); break; }   // Snap Layouts: okno zajmuje wybrane pole (Place = przerysowanie na nowym miejscu)
                if (_target is { } t) { t.SetDropHint(false); if (_ws.Group(t.Node, Node) is not null) return; }
                _ws.CommitRect(Node, _cur.Scale(1 / aw, 1 / ah));
                break;
            case DragMode.Resize when _moved:
                foreach (var f in linked)
                    _ws.CommitRect(f.Node, _area!.PxOf(f).Scale(1 / aw, 1 / ah));
                _ws.CommitRect(Node, _cur.Scale(1 / aw, 1 / ah));
                break;
            case DragMode.Tab:
                if (_tabEl is not null && FrameOf(_tabEl) is { } gf)
                {
                    var outside = _area is not null && _moved && new PRect(0, 0, aw, ah).Contains(p.X, p.Y) && !_area.PxOf(this).Contains(p.X, p.Y);
                    if (outside)
                    {
                        var size = _area!.PxOf(this);
                        var w = Math.Max(PanelAreaView.MinW, size.W * 0.6); var h = Math.Max(PanelAreaView.MinH, size.H * 0.6);
                        var r = new PRect(Math.Clamp(p.X - 60, 0, Math.Max(0, aw - w)), Math.Clamp(p.Y - 14, 0, Math.Max(0, ah - h)), w, h);
                        _ws.Ungroup(_tabId, r.Scale(1 / aw, 1 / ah));
                    }
                    else if (!_moved) _ws.SelectTab(gf.Node, gf.Node.Children!.FindIndex(c => c.Id == _tabId));
                }
                Cursor = null;
                break;
        }
    }

    private void OnDragLost(object sender, MouseEventArgs e)
    {
        if (_mode == DragMode.None) return;
        _target?.SetDropHint(false);
        if (_mode is DragMode.Move or DragMode.Resize && _moved && _area is not null) _area.Place();   // przerwane — z powrotem na miejsce z modelu
        EndDrag();
    }

    /// <summary>Na starcie zmiany rozmiaru: dla każdej łapanej krawędzi okna sklejone z nią po obu stronach.</summary>
    private void CollectLinks()
    {
        _links.Clear();
        if (_area is null || _mode != DragMode.Resize) return;
        var frames = _area.Frames.Where(f => f != this && !f.Node.Maximized).ToList();
        var rects = frames.Select(_area.PxOf).ToList();
        foreach (var edge in new[] { SnapEdges.Left, SnapEdges.Right, SnapEdges.Top, SnapEdges.Bottom })
        {
            if (!_edges.HasFlag(edge)) continue;
            var (same, opp) = PanelLayout.LinkedEdge(_r0, rects, edge, PanelAreaView.SnapPx);
            if (opp.Count == 0) continue;
            _links.Add((edge, same.Select(i => (frames[i], rects[i])).ToList(), opp.Select(i => (frames[i], rects[i])).ToList()));
        }
    }

    private void EndDrag()
    {
        _area?.Snaps.Hide();
        Opacity = 1;
        _links.Clear();
        _mode = DragMode.None;
        MouseMove -= OnDragMove; MouseLeftButtonUp -= OnDragUp; LostMouseCapture -= OnDragLost;
    }

    private Brush? _hintSaved;
    private bool _hint;

    /// <summary>Podświetlenie okna: cel upuszczenia (Group) albo okno dotknięte pędzlem Bind.</summary>
    internal void SetDropHint(bool on)
    {
        if (_hint == on) return;
        _hint = on;
        if (on) { _hintSaved = BorderBrush; BorderBrush = Res("AccentBrush"); BorderThickness = new Thickness(2); CornerRadius = new CornerRadius(14); }
        else { BorderBrush = _hintSaved; BorderThickness = new Thickness(0); }
    }

    // ───────────────────────── uchwyty zmiany rozmiaru ─────────────────────────
    private void AddGrips()
    {
        const double g = 8;
        void Grip(SnapEdges edges, HorizontalAlignment ha, VerticalAlignment va, double w, double h, Cursor cur)
        {
            var b = new Border { Background = Brushes.Transparent, Width = w, Height = h, HorizontalAlignment = ha, VerticalAlignment = va, Cursor = cur, Margin = new Thickness(-Inset) };
            b.MouseLeftButtonDown += (_, e) =>
            {
                if (_area is null || Node.Maximized || BindBrush.Active) return;
                _mode = DragMode.Resize; _edges = edges;
                Begin(e);
                CollectLinks();
            };
            Panel.SetZIndex(b, 100);
            _root.Children.Add(b);
            if (_root.RowDefinitions.Count > 0) Grid.SetRowSpan(b, _root.RowDefinitions.Count);
        }
        Grip(SnapEdges.Left, HorizontalAlignment.Left, VerticalAlignment.Stretch, g, double.NaN, Cursors.SizeWE);
        Grip(SnapEdges.Right, HorizontalAlignment.Right, VerticalAlignment.Stretch, g, double.NaN, Cursors.SizeWE);
        Grip(SnapEdges.Top, HorizontalAlignment.Stretch, VerticalAlignment.Top, double.NaN, g, Cursors.SizeNS);
        Grip(SnapEdges.Bottom, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, g, Cursors.SizeNS);
        Grip(SnapEdges.Left | SnapEdges.Top, HorizontalAlignment.Left, VerticalAlignment.Top, 14, 14, Cursors.SizeNWSE);
        Grip(SnapEdges.Right | SnapEdges.Bottom, HorizontalAlignment.Right, VerticalAlignment.Bottom, 14, 14, Cursors.SizeNWSE);
        Grip(SnapEdges.Right | SnapEdges.Top, HorizontalAlignment.Right, VerticalAlignment.Top, 14, 14, Cursors.SizeNESW);
        Grip(SnapEdges.Left | SnapEdges.Bottom, HorizontalAlignment.Left, VerticalAlignment.Bottom, 14, 14, Cursors.SizeNESW);
    }
}
