namespace VdReplay.Core.Charting;

/// <summary>
/// Jawny klucz unieważnienia rysunku wykresu (świece + narzędzia VA). Dopóki klucz się nie zmieni, wykres odtwarza zapamiętany rysunek
/// zamiast liczyć go od nowa. W kluczu jest: widok (przesunięcie, zoom, skala pionowa, rozmiar), dane (liczba świec, ostatnia świeca, kursor replaya),
/// wersja ustawień/motywu (rośnie przy każdej zmianie narzędzi, wskaźników, kolorów) i indeks znacznika Big trades pod kursorem.
/// Położenie kursora myszy NIE należy do klucza: krzyż, etykiety, legenda i dymek rysuje osobna lekka warstwa.
/// </summary>
public readonly record struct ChartRenderKey(
    double Right, double BarW, bool Auto, double Lo, double Hi,
    double Width, double Height,
    int Count, long LastTime, double LastOpen, double LastHigh, double LastLow, double LastClose, long LastVolume,
    long CursorUs, int Version, int Hover)
{
    /// <summary>true = rysunek trzeba zbudować od nowa (klucz inny niż ostatnio narysowany).</summary>
    public static bool Invalidated(ChartRenderKey? drawn, ChartRenderKey now) => drawn is not { } d || d != now;
}
