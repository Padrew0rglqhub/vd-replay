using VdReplay.Core.Charting;

namespace VdReplay.App.Views;

/// <summary>
/// Wspólny celownik (zębatka „Sync crosshair”): wykres pod myszą ogłasza czas świecy pod kursorem i cenę, pozostałe załadowane wykresy
/// (główne okno, odpięte okna, Bind — wszystkie na jednym wątku UI) rysują pionową linię na świecy zawierającej ten czas,
/// a wykresy tego samego symbolu także poziomą linię ceny. Odbiorca przerysowuje tylko własną warstwę nakładki — świece zostają w pamięci.
/// </summary>
internal static class CrosshairHub
{
    public static CrosshairSync Mode { get; set; } = CrosshairSync.TimePrice;
    private static readonly List<CandleChart> Charts = [];

    /// <summary>Pomiar: ile razy odbiorcy przerysowali warstwę celownika.</summary>
    internal static int RemoteRedraws;

    public static void Register(CandleChart c) { if (!Charts.Contains(c)) Charts.Add(c); }
    public static void Unregister(CandleChart c) { Charts.Remove(c); c.RemoteCrosshair(null, null); }

    public static void Publish(CandleChart src, string symbol, long? sec, double? price)
    {
        if (Mode == CrosshairSync.Off) sec = null;
        foreach (var c in Charts)
            if (c != src) c.RemoteCrosshair(sec, sec is not null && Mode == CrosshairSync.TimePrice && c.Symbol == symbol ? price : null);
    }

    /// <summary>Przełączenie trybu: czyści linie na wszystkich wykresach (nowe przyjdą z następnym ruchem myszy).</summary>
    public static void SetMode(CrosshairSync m)
    {
        Mode = m;
        foreach (var c in Charts) c.ResetCrosshair();
    }
}
