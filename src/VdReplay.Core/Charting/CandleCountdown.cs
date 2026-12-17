namespace VdReplay.Core.Charting;

/// <summary>Odliczanie do końca bieżącej świecy w czasie replayu (nie zegara systemowego): koniec z <see cref="CandleLocator"/>, napis na osi ceny.</summary>
public static class CandleCountdown
{
    /// <summary>Sekundy do zamknięcia świecy zawierającej <paramref name="nowSec"/> (s epoch); null = brak (poza sesją RTH, przerwa).</summary>
    public static long? Remaining(CandleLocator loc, long nowSec) => loc.TryEnd(nowSec, out var end) ? end - nowSec : null;

    /// <summary>Odliczanie na wykresie V/T: ile kontraktów/transakcji brakuje do zamknięcia bieżącej świecy, np. „312 left”.</summary>
    public static string FormatLeft(long remaining) => $"{Math.Max(0, remaining).ToString("N0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', ' ')} left";

    /// <summary>„mm:ss” dla interwałów poniżej godziny, „hh:mm:ss” dla h i D (godziny bez limitu: 2D = „47:59:59”).</summary>
    public static string Format(long seconds, ChartInterval iv)
    {
        var s = Math.Max(0, seconds);
        var h = s / 3600; var m = s / 60 % 60; var sec = s % 60;
        return iv.IsDays || iv.Minutes >= 60 ? $"{h:00}:{m:00}:{sec:00}" : $"{s / 60:00}:{sec:00}";
    }
}
