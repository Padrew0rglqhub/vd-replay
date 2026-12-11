using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using VdReplay.Core.Replay;

namespace VdReplay.App.Views;

/// <summary>
/// „Snap Layouts” jak w Windows 11, w obszarze roboczym: okno przeciągane do górnej krawędzi pokazuje pasek gotowych układów
/// (najechanie na pole = podgląd, puszczenie = okno zajmuje to pole). Do tego krawędzie: lewa/prawa = połowa, rogi = ćwiartka.
/// Wszystko w ułamkach obszaru; puszczenie poza polem = zwykłe przesunięcie.
/// </summary>
internal sealed class SnapLayouts
{
    /// <summary>Układy na pasku (pola w ułamkach obszaru).</summary>
    internal static readonly PRect[][] Layouts =
    [
        [new(0, 0, 0.5, 1), new(0.5, 0, 0.5, 1)],
        [new(0, 0, 2 / 3.0, 1), new(2 / 3.0, 0, 1 / 3.0, 1)],
        [new(0, 0, 0.75, 1), new(0.75, 0, 0.25, 1)],
        [new(0, 0, 1 / 3.0, 1), new(1 / 3.0, 0, 1 / 3.0, 1), new(2 / 3.0, 0, 1 / 3.0, 1)],
        [new(0, 0, 0.5, 1), new(0.5, 0, 0.5, 0.5), new(0.5, 0.5, 0.5, 0.5)],
        [new(0, 0, 0.5, 0.5), new(0.5, 0, 0.5, 0.5), new(0, 0.5, 0.5, 0.5), new(0.5, 0.5, 0.5, 0.5)],
        [new(0, 0, 1, 0.5), new(0, 0.5, 1, 0.5)],
    ];

    /// <summary>Pasek układów u góry włączony (ustawienia → Windows &amp; workspaces → Snap Layouts bar); krawędzie i rogi działają zawsze.</summary>
    internal static bool BarEnabled { get; set; } = true;

    private const double TileW = 76, TileH = 46, Gap = 3, Pad = 10, TopZone = 14, EdgeZone = 10, CornerZone = 40;

    private readonly Canvas _area;
    private readonly Border _flyout;
    private readonly Canvas _tiles;
    private readonly Border _preview;
    private readonly List<(Rectangle Shape, PRect Zone, Rect Px)> _zones = [];
    private bool _open;
    internal bool IsOpen => _open;

    internal SnapLayouts(Canvas area)
    {
        _area = area;
        _tiles = new Canvas();
        _flyout = new Border
        {
            Background = Res("PanelBrush"), BorderBrush = Res("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(Pad), Child = _tiles, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black },
        };
        _preview = new Border
        {
            Background = Alpha("AccentBrush", 0.16), BorderBrush = Res("AccentBrush"), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6),
            Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        Panel.SetZIndex(_preview, int.MaxValue - 2); Panel.SetZIndex(_flyout, int.MaxValue - 1);   // nad każdym oknem, pod pędzlem Bind (int.MaxValue)
        BuildTiles();
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private static Brush Alpha(string key, double a)
    {
        var c = Res(key) is SolidColorBrush s ? s.Color : Colors.Gray;
        var b = new SolidColorBrush(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B)); b.Freeze(); return b;
    }

    private void BuildTiles()
    {
        _tiles.Width = Layouts.Length * TileW + (Layouts.Length - 1) * 8;
        _tiles.Height = TileH;
        for (var i = 0; i < Layouts.Length; i++)
        {
            var x0 = i * (TileW + 8);
            foreach (var z in Layouts[i])
            {
                var r = new Rectangle
                {
                    Width = Math.Max(4, z.W * TileW - Gap), Height = Math.Max(4, z.H * TileH - Gap), RadiusX = 3, RadiusY = 3,
                    Fill = Res("InsetBrush"), Stroke = Res("LineStrongBrush"), StrokeThickness = 1,
                };
                Canvas.SetLeft(r, x0 + z.X * TileW + Gap / 2); Canvas.SetTop(r, z.Y * TileH + Gap / 2);
                _tiles.Children.Add(r);
                _zones.Add((r, z, default));
            }
        }
    }

    private void EnsureAttached()
    {
        if (!_area.Children.Contains(_preview)) _area.Children.Add(_preview);
        if (!_area.Children.Contains(_flyout)) _area.Children.Add(_flyout);
    }

    private Rect FlyoutRect()
    {
        var w = _tiles.Width + 2 * Pad + 2; var h = _tiles.Height + 2 * Pad + 2;
        return new Rect(Math.Max(0, (_area.ActualWidth - w) / 2), 6, w, h);
    }

    /// <summary>Ruch przeciąganego okna (punkt w obszarze). Zwraca pole (ułamki obszaru) pod kursorem albo null; rysuje pasek i podgląd.</summary>
    internal PRect? Track(Point p)
    {
        EnsureAttached();
        var aw = _area.ActualWidth; var ah = _area.ActualHeight;
        if (aw < 50 || ah < 50) { Hide(); return null; }
        var fr = FlyoutRect();
        if (BarEnabled && p.Y <= TopZone && p.X > CornerZone && p.X < aw - CornerZone) _open = true;
        else if (_open && !Inflate(fr, 24).Contains(p)) _open = false;

        PRect? zone = null;
        if (_open)
        {
            Canvas.SetLeft(_flyout, fr.X); Canvas.SetTop(_flyout, fr.Y);
            _flyout.Visibility = Visibility.Visible;
            var ox = fr.X + Pad + 1; var oy = fr.Y + Pad + 1;
            for (var i = 0; i < _zones.Count; i++)
            {
                var (shape, z, _) = _zones[i];
                var px = new Rect(ox + Canvas.GetLeft(shape), oy + Canvas.GetTop(shape), shape.Width, shape.Height);
                var hit = Inflate(px, 1.5).Contains(p);
                shape.Fill = hit ? Res("AccentBrush") : Res("InsetBrush");
                if (hit) zone = z;
            }
        }
        else
        {
            _flyout.Visibility = Visibility.Collapsed;
            // krawędzie: rogi = ćwiartki, lewa/prawa = połowy (jak przeciąganie okna do krawędzi ekranu w Windows)
            bool left = p.X <= EdgeZone, right = p.X >= aw - EdgeZone, top = p.Y <= CornerZone, bottom = p.Y >= ah - CornerZone;
            if (left && top) zone = new PRect(0, 0, 0.5, 0.5);
            else if (right && top) zone = new PRect(0.5, 0, 0.5, 0.5);
            else if (left && bottom) zone = new PRect(0, 0.5, 0.5, 0.5);
            else if (right && bottom) zone = new PRect(0.5, 0.5, 0.5, 0.5);
            else if (left) zone = new PRect(0, 0, 0.5, 1);
            else if (right) zone = new PRect(0.5, 0, 0.5, 1);
        }

        if (zone is { } zz)
        {
            Canvas.SetLeft(_preview, zz.X * aw + 4); Canvas.SetTop(_preview, zz.Y * ah + 4);
            _preview.Width = Math.Max(10, zz.W * aw - 8); _preview.Height = Math.Max(10, zz.H * ah - 8);
            _preview.Visibility = Visibility.Visible;
        }
        else _preview.Visibility = Visibility.Collapsed;
        return zone;
    }

    internal void Hide()
    {
        _open = false;
        _flyout.Visibility = Visibility.Collapsed;
        _preview.Visibility = Visibility.Collapsed;
        foreach (var (shape, _, _) in _zones) shape.Fill = Res("InsetBrush");
    }

    private static Rect Inflate(Rect r, double d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);
}
