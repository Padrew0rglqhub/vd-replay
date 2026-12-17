namespace VdReplay.Core.Settings;

/// <summary>Przewodnik po pierwszym uruchomieniu: pokazuje się samoczynnie tylko raz (flaga w settings.json).</summary>
public static class TourState
{
    public static bool ShouldAutoStart(AppSettings s) => !s.TourSeen;
    public static void MarkSeen(AppSettings s) => s.TourSeen = true;
}
