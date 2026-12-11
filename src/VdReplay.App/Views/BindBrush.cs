using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using VdReplay.Core.Replay;

namespace VdReplay.App.Views;

/// <summary>
/// Tryb malowania pędzlem Bind: kursor = pędzel, przeciąganie po oknach obszaru podświetla każde dotknięte okno, po puszczeniu myszy zaznaczone
/// okna (min. 2) sklejają się w jedno okno Bind. Esc albo prawy klik anuluje; mniej niż 2 okna = nic się nie dzieje, krótki dymek.
/// </summary>
internal static class BindBrush
{
    public static bool Active => Current is not null;
    internal static PanelAreaView? Current { get; set; }

    /// <summary>Włącza pędzel w obszarze danego workspace'u; <paramref name="preselect"/> = panel, z którego menu menu wybrano „Create bind”.</summary>
    public static void Start(ChartWorkspace ws, int? preselect = null)
    {
        if (PanelAreaView.Of(ws) is not { } area) return;
        area.StartBrush(preselect);
    }

    public const string TooFew = "Paint over at least 2 panels to bind them";
}

/// <summary>Okno z własnym paskiem rysunków (odpięte okno panelu).</summary>
internal interface IDrawBarHost
{
    DrawingToolbar? DrawBar { get; }
}


/// <summary>Warstwa pędzla Bind nad obszarem roboczym (łapie mysz i klawisze na czas malowania).</summary>
internal sealed class BrushLayer : Border
{
    private readonly PanelAreaView _area;
    private readonly Polyline _trail = new() { StrokeThickness = 4, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Opacity = 0.75, IsHitTestVisible = false };
    private readonly HashSet<PanelFrame> _picked = [];
    private bool _painting;

    public BrushLayer(PanelAreaView area, IEnumerable<PanelFrame> preselected)
    {
        _area = area;
        Background = Brushes.Transparent;
        Cursor = Cursors.Pen;
        Focusable = true;
        _trail.Stroke = (Brush)Application.Current.FindResource("AccentBrush");
        Child = new Canvas { Children = { _trail } };
        foreach (var f in preselected) Pick(f);
        MouseLeftButtonDown += (_, e) => { _painting = true; CaptureMouse(); Paint(e.GetPosition(_area)); e.Handled = true; };
        MouseMove += (_, e) => { if (_painting) Paint(e.GetPosition(_area)); };
        MouseLeftButtonUp += (_, e) => { if (!_painting) return; e.Handled = true; Finish(); };
        MouseRightButtonDown += (_, e) => { e.Handled = true; Cancel(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Cancel(); } };
        LostMouseCapture += (_, _) => { if (_painting) Cancel(); };
    }

    internal IReadOnlyCollection<PanelFrame> Picked => _picked;

    private void Pick(PanelFrame f) { if (_picked.Add(f)) f.SetDropHint(true); }

    /// <summary>Punkt ścieżki pędzla (piksele obszaru): każde okno pod nim zostaje zaznaczone.</summary>
    internal void Paint(Point p)
    {
        _trail.Points.Add(p);
        foreach (var f in _area.Frames.Where(f => _area.PxOf(f).Contains(p.X, p.Y)).OrderByDescending(Panel.GetZIndex).Take(1)) Pick(f);
    }

    internal void Finish()
    {
        _painting = false;
        var nodes = _picked.Select(f => f.Node).ToList();
        End();
        if (nodes.Count < 2 || _area.Workspace is not { } ws) { Toast.Show(BindBrush.TooFew); return; }
        ws.CreateBind(nodes);
    }

    internal void Cancel() { _painting = false; End(); }

    private void End()
    {
        foreach (var f in _picked) f.SetDropHint(false);
        _picked.Clear();
        if (IsMouseCaptured) ReleaseMouseCapture();
        _area.EndBrush(this);
    }
}
