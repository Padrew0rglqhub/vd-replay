namespace VdReplay.Core.OrderFlow;

/// <summary>Zębatka w okienku narzędzia paska VA: do której grupy okna „Volume Analysis settings” prowadzi (czysta logika, bez WPF).</summary>
public static class VaSettingsNav
{
    /// <summary>Narzędzia z instancjami #1–#5 (grupa okna = „nazwa #n”).</summary>
    public static readonly string[] Instanced = ["Step profile", "VWAP", "Big trades"];

    /// <summary>Podstrona okna z listą presetów Big trades (dziecko grupy „Big trades” w nawigacji).</summary>
    public const string PresetsGroup = "Big trades Presets";

    /// <summary>Grupa okna ustawień dla narzędzia (nazwa grupy z <c>VaToolSettingsView</c>, „Cluster” dla footprintu); <paramref name="openInstance"/> = indeks (od 0) instancji rozwiniętej w okienku, poza zakresem = #1.</summary>
    public static string Group(string group, int openInstance) =>
        Instanced.Contains(group) ? group + " #" + (openInstance is >= 0 and < 5 ? openInstance + 1 : 1) : group;

    /// <summary>Rodzic grupy w nawigacji okna („Big trades #2” → „Big trades”); null dla grup bez rodzica.</summary>
    public static string? Parent(string group)
    {
        if (group == PresetsGroup) return "Big trades";
        var i = group.LastIndexOf(" #", StringComparison.Ordinal);
        return i > 0 && Instanced.Contains(group[..i]) ? group[..i] : null;
    }
}
