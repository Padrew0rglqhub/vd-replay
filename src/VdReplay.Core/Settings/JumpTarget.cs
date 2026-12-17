using VdReplay.Core.Charting;

namespace VdReplay.Core.Settings;

/// <summary>Własny cel menu „Jump”: nazwa + godzina (minuty od północy) + strefa (id IANA). Skok = najbliższe wystąpienie tej godziny po czasie replaya (pn–pt w tej strefie).</summary>
public sealed class JumpTarget
{
    public const int MaxTargets = 24;

    public string Name { get; set; } = "Target";
    public int StartMin { get; set; }
    public string Zone { get; set; } = "Etc/UTC";

    public JumpTarget() { }
    public JumpTarget(string name, int startMin, string zone) { Name = name; StartMin = startMin; Zone = zone; }

    /// <summary>Gotowe przykłady na start (edytowalne, usuwalne). Brak listy w settings.json = te; pusta lista zostaje pusta.</summary>
    public static List<JumpTarget> Defaults() =>
        [new("London open", 8 * 60, "Europe/London"), new("New York open", 9 * 60 + 30, "America/New_York"), new("Silver Bullet AM", 10 * 60, "America/New_York")];

    public void Normalize()
    {
        Name = (Name ?? "").Trim();
        if (Name.Length == 0) Name = "Target";
        if (Name.Length > 30) Name = Name[..30];
        StartMin = Math.Clamp(StartMin, 0, 24 * 60 - 1);
        if (MarketTime.TryZone(Zone) is null) Zone = "Etc/UTC";
    }

    /// <summary>Najbliższe wystąpienie ściśle po <paramref name="nowUs"/> (mikrosekundy epoch UTC); <see cref="long.MinValue"/>, gdy strefy nie ma w systemie.</summary>
    public long NextUs(long nowUs)
    {
        if (MarketTime.TryZone(Zone) is not { } tz) return long.MinValue;
        var nowSec = nowUs >= 0 ? nowUs / 1_000_000L : -((-nowUs + 999_999L) / 1_000_000L);   // floor
        var t = ZonedTimeOfDay.NextUtc(nowSec, StartMin, tz, ZonedTimeOfDay.Weekdays);
        return t == long.MinValue ? t : t * 1_000_000L;
    }
}
