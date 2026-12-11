namespace VdReplay.Core.Depth;

/// <summary>Level2 coloring mode: jeden kolor z jasnością wg rozmiaru, kolor kupna/sprzedaży, paleta 5 kolorów.</summary>
public enum Level2Coloring { Monochrome, Bichrome, Heatmap }

/// <summary>Skala rozmiaru (Maximal level2 size / Maximal trade size): Auto = z widocznych danych, Custom = wartości usera.</summary>
public enum SurfaceSizeMode { Auto, Custom }

public enum TradeMarkerShape { Circle, Rectangle, Triangle }

/// <summary>Marker size type: zależny od wielkości transakcji albo stały.</summary>
public enum TradeMarkerSizing { DependsOnSize, Fixed }

/// <summary>Coloring scheme markerów: domyślny symbolu (u nas = flaga agresora z ticków), flaga agresora, kierunek ticka.</summary>
public enum TradeColoring { SymbolDefault, Aggressor, TickDirection }

/// <summary>Volume → Draw mode.</summary>
public enum SurfaceVolumeMode { Combined, Overlay, Mirror, Delta }

/// <summary>
/// Ustawienia panelu DOM Surface. Kolory nie są tu trzymane — idą z motywu
/// (grupa „DOM Surface” w Appearance; kupno/sprzedaż = Buy/Sell motywu). Zapis w workspace razem z panelem (<see cref="Replay.PanelSpec.Surface"/>).
/// </summary>
public sealed class DomSurfaceSettings
{
    // ── Level2 ──
    public bool ShowDomLevels { get; set; } = true;
    public bool ExtendPriceLevels { get; set; }
    public bool ShowBidAskLine { get; set; } = true;
    /// <summary>Poziomy księgi na stronę w Order Book (heatmapa rysuje wszystkie poziomy z danych), 1–10 000.</summary>
    public int DomLevelsCount { get; set; } = 10;
    /// <summary>DOM levels contrast, % (1–100).</summary>
    public int DomLevelsContrast { get; set; } = 100;
    public SurfaceSizeMode Level2SizeMode { get; set; } = SurfaceSizeMode.Auto;
    public double CustomLevel2MinSize { get; set; }
    public double CustomLevel2MaxSize { get; set; }
    /// <summary>Upper cut-off, % (80–100, tylko Auto).</summary>
    public int Level2UpperCutOff { get; set; } = 100;
    /// <summary>Lower cut-off, % (0–80, tylko Auto).</summary>
    public int Level2LowerCutOff { get; set; }
    public Level2Coloring Coloring { get; set; } = Level2Coloring.Heatmap;
    /// <summary>Use custom tick size: wiersz = <see cref="CustomTicks"/> ticków symbolu.</summary>
    public bool UseCustomTick { get; set; }
    public int CustomTicks { get; set; } = 1;

    // ── Trades ──
    public bool ShowTrades { get; set; } = true;
    public bool ShowLastLine { get; set; }
    public TradeMarkerShape MarkerShape { get; set; } = TradeMarkerShape.Circle;
    public TradeMarkerSizing MarkerSizing { get; set; } = TradeMarkerSizing.DependsOnSize;
    /// <summary>Marker size (px), tryb Fixed: 5–100.</summary>
    public int MarkerFixedSize { get; set; } = 10;
    /// <summary>Markers maximal size (px), tryb Depends: 10–100.</summary>
    public int MarkerMaxSize { get; set; } = 50;
    public double MinimalTradeSize { get; set; }
    public SurfaceSizeMode TradesSizeMode { get; set; } = SurfaceSizeMode.Auto;
    public double CustomTradeSize { get; set; }
    /// <summary>Markers opacity, % (1–100).</summary>
    public int MarkerOpacity { get; set; } = 60;
    public TradeColoring TradeColoring { get; set; } = TradeColoring.SymbolDefault;

    // ── Volume ──
    public bool ShowVolume { get; set; } = true;
    public SurfaceVolumeMode VolumeMode { get; set; } = SurfaceVolumeMode.Combined;
    public int VolumeHeightPercent { get; set; } = 20;
    public int MinAggregatedVolumeWidth { get; set; } = 5;

    // ── Order Book ──
    public bool ShowOrderBook { get; set; } = true;
    public bool BookSizeCumulative { get; set; } = true;
    public bool BookSize { get; set; }
    public bool BookCumulative { get; set; }
    public bool BookImbalance { get; set; } = true;
    public bool ShowTotalBidAsk { get; set; } = true;

    // ── Widok ──
    public bool AutoCenter { get; set; } = true;
    /// <summary>Skala X: mikrosekundy rynku na piksel (zoom kółkiem z Ctrl, +/−).</summary>
    public double UsPerPx { get; set; } = DomSurfaceMath.DefaultUsPerPx;
    /// <summary>Skala Y: piksele na tick.</summary>
    public double PxPerTick { get; set; } = DomSurfaceMath.DefaultPxPerTick;

    public DomSurfaceSettings Clone() => (DomSurfaceSettings)MemberwiseClone();

    public void Normalize()
    {
        if (!Enum.IsDefined(Coloring)) Coloring = Level2Coloring.Heatmap;
        if (!Enum.IsDefined(Level2SizeMode)) Level2SizeMode = SurfaceSizeMode.Auto;
        if (!Enum.IsDefined(TradesSizeMode)) TradesSizeMode = SurfaceSizeMode.Auto;
        if (!Enum.IsDefined(MarkerShape)) MarkerShape = TradeMarkerShape.Circle;
        if (!Enum.IsDefined(MarkerSizing)) MarkerSizing = TradeMarkerSizing.DependsOnSize;
        if (!Enum.IsDefined(TradeColoring)) TradeColoring = TradeColoring.SymbolDefault;
        if (!Enum.IsDefined(VolumeMode)) VolumeMode = SurfaceVolumeMode.Combined;
        DomLevelsCount = Math.Clamp(DomLevelsCount, 1, 10_000);
        DomLevelsContrast = Math.Clamp(DomLevelsContrast, 1, 100);
        CustomLevel2MinSize = Fin(CustomLevel2MinSize, 0, 1e12);
        CustomLevel2MaxSize = Fin(CustomLevel2MaxSize, 0, 1e12);
        Level2UpperCutOff = Math.Clamp(Level2UpperCutOff, 80, 100);
        Level2LowerCutOff = Math.Clamp(Level2LowerCutOff, 0, 80);
        CustomTicks = Math.Clamp(CustomTicks, 1, 1000);
        MarkerFixedSize = Math.Clamp(MarkerFixedSize, 5, 100);
        MarkerMaxSize = Math.Clamp(MarkerMaxSize, 10, 100);
        MinimalTradeSize = Fin(MinimalTradeSize, 0, 1e12);
        CustomTradeSize = Fin(CustomTradeSize, 0, 1e12);
        MarkerOpacity = Math.Clamp(MarkerOpacity, 1, 100);
        VolumeHeightPercent = Math.Clamp(VolumeHeightPercent, 0, 100);
        MinAggregatedVolumeWidth = Math.Clamp(MinAggregatedVolumeWidth, 1, 20);
        UsPerPx = Fin(UsPerPx, DomSurfaceMath.MinUsPerPx, DomSurfaceMath.MaxUsPerPx, DomSurfaceMath.DefaultUsPerPx);
        PxPerTick = Fin(PxPerTick, DomSurfaceMath.MinPxPerTick, DomSurfaceMath.MaxPxPerTick, DomSurfaceMath.DefaultPxPerTick);
    }

    private static double Fin(double v, double lo, double hi, double fallback = 0) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;
}
