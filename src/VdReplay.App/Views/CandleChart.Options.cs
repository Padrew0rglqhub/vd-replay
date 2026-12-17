using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Ustawienia wykresu wspólne dla separatorów czasu i poziomów ceny (CandleChart.Separators.cs, CandleChart.Levels.cs). Ustawienia są globalne (<see cref="ChartOptions"/>); rysunek siedzi w pamięci podręcznej wykresu,
/// więc zmiana ustawień, kursora replaya albo widoku przebudowuje go przez <see cref="InvalidateBase"/> / klucz, a ruch myszy — nie.
/// </summary>
public sealed partial class CandleChart
{
    private ChartOptions? _opt;

    /// <summary>Globalne ustawienia separatorów i poziomów (ten sam obiekt dla wszystkich wykresów); zmiana = przerysowanie rysunku wykresu.</summary>
    public void SetOptions(ChartOptions? o) { _opt = o; InvalidateBase(); }

    // ───────────────────────── pędzle i pióra z ustawień ─────────────────────────
    private readonly Dictionary<string, Brush> _optBrush = [];
    private readonly Dictionary<(string, LineKind, int), Pen> _optPen = [];

    /// <summary>Kolor wybrany przez użytkownika (HEX) albo domyślny z palety; pędzle są zamrożone i w pamięci (tekst z pamięci tekstów rozpoznaje je po referencji).</summary>
    private Brush OptBrush(string? hex, string defaultKey)
    {
        var key = hex is not null && ProfileColor.TryParse(hex, out _, out _, out _) ? hex : "@" + defaultKey;
        if (_optBrush.TryGetValue(key, out var b)) return b;
        if (key[0] != '@' && ProfileColor.TryParse(key, out var r, out var g, out var bl)) b = new SolidColorBrush(Color.FromRgb(r, g, bl));
        else b = Res(defaultKey).Clone();
        b.Freeze();
        return _optBrush[key] = b;
    }

    // ───────────────────────── wskaźniki: widoczność na interwale i własne kolory ─────────────────────────
    /// <summary>Wskaźnik nie rysuje się: ukryty okiem albo interwał wykresu poza jego zakładką „Visibility”.</summary>
    private bool IndOff(string id) => _ind is null || _ind.IsHidden(id) || IndOffByInterval(id);
    private bool IndOffByInterval(string id) => _ind is not null && (!_ind.ShowsOn(id, _iv) || Tk && TickUnsupported(id));
    /// <summary>Wskaźniki liczone po przedziałach czasu z księgi zleceń (heatmapa) — na wykresie V/T wyłączone (etap B). Delta i CVD idą z order flow świec.</summary>
    private static bool TickUnsupported(string id) => id is IndicatorRegistry.Heatmap;

    private readonly Dictionary<(string, double), Brush> _indBrush = [];
    private readonly Dictionary<(string, double, double), Pen> _indPen = [];

    /// <summary>Kolor slotu wskaźnika (z jego ustawień albo z motywu), z kryciem.</summary>
    private Brush IndBrush(string slot, string defaultKey, double opacity = 1)
    {
        var hex = _ind?.ColorOf(slot);
        var key = (hex ?? "@" + defaultKey, opacity);
        if (_indBrush.TryGetValue(key, out var b)) return b;
        b = OptBrush(hex, defaultKey);
        if (opacity < 1) b = Dim(b, opacity);
        if (b.CanFreeze && !b.IsFrozen) b.Freeze();
        return _indBrush[key] = b;
    }

    private Pen IndPen(string slot, string defaultKey, double width = 1, double opacity = 1)
    {
        var hex = _ind?.ColorOf(slot);
        var key = (hex ?? "@" + defaultKey, width, opacity);
        if (_indPen.TryGetValue(key, out var p)) return p;
        p = new Pen(IndBrush(slot, defaultKey, opacity), width); p.Freeze();
        return _indPen[key] = p;
    }

    private Pen OptPen(Brush b, LineKind kind, int width)
    {
        var key = ((b as SolidColorBrush)?.Color.ToString() ?? "", kind, width);
        if (_optPen.TryGetValue(key, out var p)) return p;
        p = new Pen(b, width);
        var dash = DashOf(kind);
        if (dash is not null) p.DashStyle = new DashStyle(dash, 0);
        p.Freeze();
        return _optPen[key] = p;
    }

    private static double Floor05(double v) => Math.Floor(v) + 0.5;

    private static double[]? DashOf(LineKind kind) => kind switch { LineKind.Dash => [4.0, 3.0], LineKind.Dot => [1.0, 3.0], LineKind.DashDot => [4.0, 3.0, 1.0, 3.0], _ => null };

    private readonly Dictionary<(Color, LineKind, int), Brush> _dashBrush = [];

    /// <summary>
    /// Pędzel pionowej linii przerywanej: mała bitmapa jednego okresu wzoru (szerokość = grubość linii), kafelkowana w pionie bez wygładzania.
    /// Linia = jeden prostokąt wypełniony tym pędzlem — zamiast pióra z DashStyle, które WPF przy renderowaniu poszerza kreska po kresce
    /// (kilkadziesiąt pełnej wysokości separatorów oddalonego wykresu = tysiące kresek w każdej klatce).
    /// </summary>
    private Brush DashBrushV(Brush b, LineKind kind, int width)
    {
        var c = (b as SolidColorBrush)?.Color ?? Colors.Gray;
        if (DashOf(kind) is not { } dash) return b;
        if (_dashBrush.TryGetValue((c, kind, width), out var br)) return br;
        var period = (int)Math.Round(dash.Sum() * width);
        var px = new byte[width * period * 4];
        var y = 0;
        for (var k = 0; k < dash.Length; k++)
        {
            var len = (int)Math.Round(dash[k] * width);
            if (k % 2 == 0)
                for (var yy = y; yy < Math.Min(period, y + len); yy++)
                    for (var xx = 0; xx < width; xx++)
                    {
                        var o = (yy * width + xx) * 4; var a = c.A / 255.0;   // Pbgra32: kolor przemnożony przez krycie
                        px[o] = (byte)Math.Round(c.B * a); px[o + 1] = (byte)Math.Round(c.G * a); px[o + 2] = (byte)Math.Round(c.R * a); px[o + 3] = c.A;
                    }
            y += len;
        }
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(width, period, 96, 96, PixelFormats.Pbgra32, null, px, width * 4);
        bmp.Freeze();
        var ib = new ImageBrush(bmp) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, width, period), Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(ib, BitmapScalingMode.NearestNeighbor);
        ib.Freeze();
        return _dashBrush[(c, kind, width)] = ib;
    }

    /// <summary>Pionowa linia przerywana o środku <paramref name="x"/> (x = n + 0,5 dla linii 1 px) jako jeden prostokąt z pędzlem <see cref="DashBrushV"/>.</summary>
    private void DashedV(DrawingContext dc, Brush b, LineKind kind, int width, double x, double y0, double y1)
    {
        var l = Math.Round(x - width / 2.0);
        dc.DrawRectangle(DashBrushV(b, kind, width), null, new Rect(l, y0, width, Math.Max(0, y1 - y0)));
    }
}
