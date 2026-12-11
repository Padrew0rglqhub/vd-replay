namespace VdReplay.Core.OrderFlow;

/// <summary>Strona, na którą rośnie profil instancji Step profile od pionowej linii początku okresu (Left + Right = dwa profile „plecami do siebie”).</summary>
public enum StepSide { Right, Left }

/// <summary>Czysta geometria Step profile (testowalna bez WPF): od której krawędzi i w którą stronę rysować histogram oraz czy w ogóle jest widoczny.</summary>
public static class StepSideGeometry
{
    /// <summary>Szerokość okresu [px], poniżej której profil się nie rysuje.</summary>
    public const double MinPeriodW = 16;

    /// <summary>Krawędź startu histogramu (zawsze pionowa linia początku okresu <paramref name="xl"/>), kierunek (1 = w prawo, -1 = w lewo) i długość najdłuższego słupka.</summary>
    public static (double BaseX, int Dir, double MaxW) Place(StepSide side, double xl, double xr, int widthPercent) =>
        (xl, side == StepSide.Left ? -1 : 1, (xr - xl) * widthPercent / 100.0);

    /// <summary>Czy profil trafia w pole wykresu o szerokości <paramref name="plotW"/>: prawy rośnie z <c>xl</c> w prawo, lewy z <c>xl</c> w lewo (poza polem, gdy linia startu jest przy lewej krawędzi).</summary>
    public static bool Visible(StepSide side, double xl, double xr, int widthPercent, double plotW)
    {
        if (xr - xl < MinPeriodW) return false;
        var (b, dir, w) = Place(side, xl, xr, widthPercent);
        return dir > 0 ? xr > 0 && xl < plotW : b > 0 && b - w < plotW;
    }

    public static string Letter(StepSide side) => side == StepSide.Left ? "L" : "R";
}
