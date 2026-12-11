using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VdReplay.App.Views;

/// <summary>
/// Warstwa malowana w pikselach (jedna bitmapa zamiast tysięcy figur) dla oddalonego wykresu: świece, wolumen, słupki podokien.
/// Współrzędne w jednostkach wykresu (DIP), bezwzględne; <see cref="Begin"/> ustala prostokąt warstwy. Kolory = premultiplied BGRA (<see cref="Pbgra"/>).
/// Pomiar 11.12: wątek renderujący WPF potrzebował ~33 ms na klatkę na figury świec przy ≥ 2 000 świec; bitmapę tylko kopiuje.
/// </summary>
internal sealed class PixelCanvas
{
    private WriteableBitmap? _bmp;
    private int[] _pix = [];
    private int _w, _h;
    private double _sx = 1, _sy = 1, _ox, _oy;

    public static int Pbgra(Color c, double opacity = 1)
    {
        var a = c.A / 255.0 * Math.Clamp(opacity, 0, 1);
        return unchecked((int)(((uint)Math.Round(a * 255) << 24) | ((uint)Math.Round(c.R * a) << 16) | ((uint)Math.Round(c.G * a) << 8) | (uint)Math.Round(c.B * a)));
    }

    public static int Pbgra(Brush b, double opacity = 1) => Pbgra(b is SolidColorBrush s ? s.Color : Colors.Gray, opacity * (b?.Opacity ?? 1));

    /// <summary>Nowa klatka warstwy w prostokącie (x, y, w, h) wykresu; false = pusty obszar.</summary>
    public bool Begin(Visual owner, double x, double y, double w, double h)
    {
        var dpi = VisualTreeHelper.GetDpi(owner);
        _sx = dpi.DpiScaleX; _sy = dpi.DpiScaleY; _ox = x; _oy = y;
        int W = (int)Math.Ceiling(w * _sx), H = (int)Math.Ceiling(h * _sy);
        if (W <= 0 || H <= 0) return false;
        if (_bmp is null || _w != W || _h != H)
        {
            _bmp = new WriteableBitmap(W, H, 96 * _sx, 96 * _sy, PixelFormats.Pbgra32, null);
            _pix = new int[W * H]; _w = W; _h = H;
        }
        else Array.Clear(_pix);
        return true;
    }

    /// <summary>Prostokąt (DIP) wypełniony kolorem; poza warstwą przycięty. Szerokość/wysokość &lt; 1 piksela = 1 piksel.</summary>
    public void Fill(double x, double y, double w, double h, int color)
    {
        x -= _ox; y -= _oy;
        int x0 = (int)Math.Round(x * _sx), x1 = (int)Math.Round((x + w) * _sx), y0 = (int)Math.Round(y * _sy), y1 = (int)Math.Round((y + h) * _sy);
        if (x1 <= x0) x1 = x0 + 1;
        if (y1 <= y0) y1 = y0 + 1;
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(_w, x1); y1 = Math.Min(_h, y1);
        if (x0 >= x1 || y0 >= y1) return;
        var pix = _pix; var n = x1 - x0; var stride = _w;
        if (n <= 8)
        {
            // wąskie (knoty, kolumny oddalonego wykresu): zwykła pętla — Array.Fill na 1–8 pikseli kosztuje więcej niż samo wypełnienie
            for (var yy = y0; yy < y1; yy++) { var i = yy * stride + x0; for (var e = i + n; i < e; i++) pix[i] = color; }
        }
        else for (var yy = y0; yy < y1; yy++) Array.Fill(pix, color, yy * stride + x0, n);
    }

    public void Draw(DrawingContext dc)
    {
        if (_bmp is null) return;
        _bmp.WritePixels(new Int32Rect(0, 0, _w, _h), _pix, _w * 4, 0);
        dc.DrawImage(_bmp, new Rect(_ox, _oy, _w / _sx, _h / _sy));
    }
}
