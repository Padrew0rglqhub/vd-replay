using System.Text.Json;
using VdReplay.Core.Charting;

namespace VdReplay.Core.OrderFlow;

/// <summary>Do jakiej części dnia transakcji przypisany jest preset Big trades: Eth = poza godzinami RTH instrumentu (Azja, Londyn), Rth = godziny RTH instrumentu; Any = do obu. To pora dnia transakcji, nie przełącznik trybu wykresu.</summary>
public enum PresetSession { Any, Eth, Rth }

/// <summary>
/// Nazwany preset Big trades: komplet ustawień (wszystkie instancje #1-#5 i tabela) + przypisanie do instrumentu (UiName, null = dowolny)
/// i do części dnia (ETH/RTH). Przypisanie decyduje, który preset wykres wczytuje sam (patrz <see cref="PowerPresetBook.Pick"/>).
/// </summary>
public sealed class PowerPreset
{
    public string Name { get; set; } = "";
    /// <summary>Preset domyślny: zawsze jest, jest pierwszy, nie da się go usunąć ani przypisać — wczytuje się, gdy nic innego nie pasuje.</summary>
    public bool IsDefault { get; set; }
    /// <summary>UiName instrumentu (np. „MNQ”); null = dowolny.</summary>
    public string? Instrument { get; set; }
    public PresetSession Session { get; set; }
    public PowerTradeSettings[] Power { get; set; } = NewPower();
    public bool PowerTable { get; set; }

    private static PowerTradeSettings[] NewPower() => Enumerable.Range(0, 5).Select(_ => new PowerTradeSettings()).ToArray();

    /// <summary>Preset z przypisaniem (instrument albo sesja) bierze udział w automatycznym wyborze; bez przypisania jest tylko do wyboru ręcznego.</summary>
    public bool IsAssigned => !IsDefault && (Instrument is not null || Session != PresetSession.Any);

    public void Normalize()
    {
        Name = (Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(Instrument)) Instrument = null;
        else Instrument = VdReplay.Core.Charting.Instrument.Canonical(Instrument.Trim());
        if (!Enum.IsDefined(Session)) Session = PresetSession.Any;
        if (IsDefault) { Instrument = null; Session = PresetSession.Any; }
        var pw = Power ?? [];
        Power = Enumerable.Range(0, 5).Select(i => i < pw.Length && pw[i] is not null ? pw[i] : new PowerTradeSettings()).ToArray();
        foreach (var x in Power) x.Normalize();
    }

    /// <summary>Czy preset pasuje do instrumentu i części dnia (<paramref name="rthPart"/>: true = RTH, false = ETH): wynik 3 = oba, 2 = instrument, 1 = część dnia, 0 = nie pasuje (albo bez przypisania).</summary>
    public int Score(string uiName, bool rthPart)
    {
        if (!IsAssigned) return 0;
        var instOk = Instrument is null || string.Equals(Instrument, uiName, StringComparison.OrdinalIgnoreCase);
        var sessOk = Session == PresetSession.Any || (Session == PresetSession.Rth) == rthPart;
        if (!instOk || !sessOk) return 0;
        return (Instrument is not null ? 2 : 0) + (Session != PresetSession.Any ? 1 : 0);
    }

    /// <summary>Wczytuje preset do ustawień wykresu — części ETH (<see cref="VaSettings.Power"/>) albo RTH (<see cref="VaSettings.PowerRth"/>, tworzone przy pierwszym użyciu). Obiekty instancji zostają te same (okna ustawień trzymają do nich odwołania), History zostaje wspólne, globalne. Znacznik tabeli bierze się tylko, gdy <paramref name="withTable"/>.</summary>
    public void ApplyTo(VaSettings va, bool rthPart = false, bool withTable = true)
    {
        var target = rthPart ? va.EnsurePowerRth() : va.Power;
        for (var i = 0; i < target.Length && i < Power.Length; i++) target[i].CopyFrom(Power[i]);
        if (withTable) va.PowerTable = PowerTable;
    }

    /// <summary>Zapisuje do presetu ustawienia danej części wykresu; zwraca true, gdy coś się zmieniło (History jest globalne i się nie liczy). Tabela jest jednym znacznikiem wykresu: zapisuje się do obu aktywnych presetów.</summary>
    public bool CaptureFrom(VaSettings va, bool rthPart = false)
    {
        var src = va.PowerFor(rthPart);
        if (Same(Power, src) && PowerTable == va.PowerTable) return false;
        for (var i = 0; i < src.Length && i < Power.Length; i++) Power[i].CopyFrom(src[i]);
        PowerTable = va.PowerTable;
        return true;
    }

    public static bool Same(PowerTradeSettings[] a, PowerTradeSettings[] b) => Key(a) == Key(b);

    private static string Key(PowerTradeSettings[] a) => JsonSerializer.Serialize(a.Select(x => { var c = new PowerTradeSettings(); c.CopyFrom(x); return c; }).ToArray());

    public static PowerPreset From(string name, VaSettings va, bool isDefault = false, bool rthPart = false)
    {
        var p = new PowerPreset { Name = name, IsDefault = isDefault };
        var src = va.PowerFor(rthPart);
        for (var i = 0; i < 5 && i < src.Length; i++) p.Power[i].CopyFrom(src[i]);
        p.PowerTable = va.PowerTable;
        return p;
    }
}

/// <summary>Wszystkie presety Big trades apki (plik w folderze danych): wybór presetu dla wykresu, nazwy, dodawanie i usuwanie, migracja ze starych zapisów.</summary>
public sealed class PowerPresetBook
{
    public const string DefaultName = "Default";

    public List<PowerPreset> Presets { get; set; } = [];

    public PowerPreset Default => Presets[0];

    /// <summary>Po wczytaniu: preset domyślny jest dokładnie jeden i pierwszy, nazwy niepuste i niepowtarzalne.</summary>
    public void Normalize()
    {
        var list = (Presets ?? []).Where(x => x is not null).ToList();
        var def = list.FirstOrDefault(x => x.IsDefault) ?? new PowerPreset { Name = DefaultName, IsDefault = true };
        foreach (var x in list) x.IsDefault = ReferenceEquals(x, def);
        list.Remove(def);
        list.Insert(0, def);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in list)
        {
            x.Normalize();
            if (x.Name.Length == 0) x.Name = x.IsDefault ? DefaultName : "Preset";
            x.Name = Unique(x.Name, used);
            used.Add(x.Name);
        }
        Presets = list;
    }

    private static string Unique(string name, HashSet<string> used)
    {
        if (!used.Contains(name)) return name;
        for (var n = 2; ; n++) if (!used.Contains(name + " " + n)) return name + " " + n;
    }

    private string Unique(string name, PowerPreset? except = null) =>
        Unique(name.Trim().Length == 0 ? "Preset" : name.Trim(), Presets.Where(x => x != except).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Najlepiej pasujący preset dla części dnia (ETH albo RTH): instrument + ta część, potem instrument + Any, potem dowolny instrument + ta część; gdy nic nie pasuje — domyślny.
    /// Przy remisie wygrywa wcześniejszy na liście. Wykres woła to dwa razy: dla części ETH i dla części RTH.
    /// </summary>
    public PowerPreset Pick(string uiName, bool rthPart)
    {
        PowerPreset best = Default; var bestScore = 0;
        foreach (var p in Presets)
        {
            var s = p.Score(uiName, rthPart);
            if (s > bestScore) { best = p; bestScore = s; }
        }
        return best;
    }

    /// <summary>Nowy preset jako kopia ustawień <paramref name="from"/> (nazwa dostaje numer, gdy już jest zajęta).</summary>
    public PowerPreset Add(string name, VaSettings from, bool rthPart = false)
    {
        var p = PowerPreset.From(Unique(name), from, rthPart: rthPart);
        Presets.Add(p);
        return p;
    }

    public void Rename(PowerPreset p, string name) { if (name.Trim().Length > 0) p.Name = Unique(name, p); }

    /// <summary>Usuwa preset (domyślnego nie da się usunąć); zwraca true, gdy usunięto.</summary>
    public bool Remove(PowerPreset p) => !p.IsDefault && Presets.Remove(p);

    /// <summary>
    /// Pierwsze uruchomienie (brak pliku): bieżąca konfiguracja pierwszego wykresu staje się presetem domyślnym. Każdy kolejny wykres,
    /// którego ustawienia się różnią, dostaje własny preset „instrument sesja” (z tym przypisaniem, jeśli jest wolne) — nic nie ginie.
    /// </summary>
    public static PowerPresetBook Migrate(IEnumerable<(string Instrument, SessionMode Mode, VaSettings Va)> charts)
    {
        var book = new PowerPresetBook();
        foreach (var (inst, mode, va) in charts)
        {
            if (book.Presets.Count == 0) { book.Presets.Add(PowerPreset.From(DefaultName, va, isDefault: true)); continue; }
            if (book.Presets.Any(x => PowerPreset.Same(x.Power, va.Power) && x.PowerTable == va.PowerTable)) continue;
            var sess = mode == SessionMode.Rth ? PresetSession.Rth : PresetSession.Eth;
            var p = book.Add(inst + " " + sess.ToString().ToUpperInvariant(), va);
            if (!book.Presets.Any(x => x != p && x.Instrument == inst && x.Session == sess)) { p.Instrument = inst; p.Session = sess; }
        }
        if (book.Presets.Count == 0) book.Presets.Add(new PowerPreset { Name = DefaultName, IsDefault = true });
        book.Normalize();
        return book;
    }
}
