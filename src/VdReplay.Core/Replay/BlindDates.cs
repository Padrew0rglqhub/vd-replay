using System.Globalization;

namespace VdReplay.Core.Replay;

/// <summary>
/// Blind mode (e7g, okno Nowa sesja): przy otwartej sesji z ukrytymi datami wszystkie etykiety dat w apce (oś czasu, krzyż, separatory,
/// nagłówek replaya, News, historia trade'ów, TPO) pokazują tylko dzień tygodnia i godzinę. Godzina zostaje — bez niej nie da się grać sesji.
/// Włącza się przy otwarciu sesji z <see cref="SessionInfo.DatesHidden"/>, gaśnie przy zamknięciu albo odsłonięciu (koniec sesji).
/// </summary>
public static class BlindDates
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static volatile bool _on;

    /// <summary>Daty ukryte (otwarta sesja w blind mode).</summary>
    public static bool On => _on;

    /// <summary>Zmiana stanu (odświeżenie etykiet).</summary>
    public static event Action? Changed;

    public static void Set(bool on)
    {
        if (_on == on) return;
        _on = on;
        Changed?.Invoke();
    }

    /// <summary>
    /// Formatuje datę wg <paramref name="format"/>; w blind mode zostaje tylko dzień tygodnia (+ godzina, jeśli format ją ma).
    /// Np. „dd.MM.yyyy HH:mm” → „Tue 09:30”, „dd.MM” → „Tue”, „ddd dd.MM.yyyy HH:mm:ss” → „Tue 09:30:15”.
    /// </summary>
    public static string Format(DateTime t, string format) => _on ? Blind(t, format) : t.ToString(format, Inv);

    /// <summary>Wersja blind formatu (bez sprawdzania flagi) — do testów i do miejsc z własnym warunkiem (dashboard per sesja).</summary>
    public static string Blind(DateTime t, string format)
    {
        if (!format.Contains("HH", StringComparison.Ordinal)) return t.ToString("ddd", Inv);
        return t.ToString(format.Contains("ss", StringComparison.Ordinal) ? "ddd HH:mm:ss" : "ddd HH:mm", Inv);
    }

    /// <summary>Etykieta bez dnia tygodnia i bez daty (separatory roku / miesiąca / tygodnia) — w blind mode pusta.</summary>
    public static string DateOnlyLabel(string label) => _on ? "" : label;
}
