using System.IO;
using VdReplay.Core.Ai;

namespace VdReplay.App;

/// <summary>
/// AI w aplikacji (e6f): ustawienia z settings.json, katalog danych (&lt;data&gt;/ai — prompt journala i profil współpracy), dostawcy.
/// Jedna instancja na proces (<see cref="Current"/>); okno zębatka AI zmienia ustawienia i woła <see cref="Touch"/> (zapis + odświeżenie widoków).
/// </summary>
internal sealed class AiService
{
    private AiService(AiSettings settings, string dataDir) { Settings = settings; DataDir = dataDir; }

    public static AiService Current { get; private set; } = new(new AiSettings(), Path.Combine(Path.GetTempPath(), "vdr-ai-default"));
    public static AiService Init(AiSettings settings, string dataDir)
    {
        Current = new AiService(settings, dataDir);
        Current.EnsurePrompt();
        return Current;
    }

    public AiSettings Settings { get; }
    public string DataDir { get; }
    public string AiDir => Path.Combine(DataDir, "ai");

    /// <summary>Zmiana ustawień AI (zapis settings.json, odświeżenie asystenta i journala).</summary>
    public event Action? Changed;
    public void Touch() => Changed?.Invoke();

    /// <summary>Atrapa dostawcy (zrzuty): zastępuje darmowego i własnego.</summary>
    public Func<bool, IAiProvider?>? Override { get; set; }

    public IAiProvider Free() => Override?.Invoke(false) ?? AiProviders.Free(Settings);

    /// <summary>Własne AI usera; null = nie podpięte.</summary>
    public IAiProvider? Own(string? workDir = null) =>
        Override is { } o ? (Settings.HasOwn ? o(true) : null) : AiProviders.Own(Settings, workDir ?? DataDir);

    /// <summary>Okienko w obrębie głównego okna (koszty AI journal); ustawiane przez okno główne i zrzuty.</summary>
    public Action<DialogBase>? ShowDialog { get; set; }

    // ── AI journal: pliki w <data>/ai ──
    public string PromptPath => Path.Combine(AiDir, JournalPrompts.PromptFile);
    public string ProfilePath => Path.Combine(AiDir, JournalPrompts.ProfileFile);
    public string OnboardingPath => Path.Combine(AiDir, JournalPrompts.OnboardingFile);

    /// <summary>Tworzy &lt;data&gt;/ai/journal_prompt.md z domyślnego, gdy go brak.</summary>
    public void EnsurePrompt()
    {
        try { if (!File.Exists(PromptPath)) { Directory.CreateDirectory(AiDir); File.WriteAllText(PromptPath, JournalPrompts.DefaultJournalPrompt); } }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CrashLog.Write("AI prompt", ex); }
    }

    public string JournalPrompt()
    {
        try { var t = File.Exists(PromptPath) ? File.ReadAllText(PromptPath) : ""; return string.IsNullOrWhiteSpace(t) ? JournalPrompts.DefaultJournalPrompt : t; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return JournalPrompts.DefaultJournalPrompt; }
    }

    public void RestorePrompt()
    {
        try { Directory.CreateDirectory(AiDir); File.WriteAllText(PromptPath, JournalPrompts.DefaultJournalPrompt); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CrashLog.Write("AI prompt", ex); }
    }

    /// <summary>Profil współpracy z onboardingu (edytowalny w zębatka AI); pusty = onboarding jeszcze nie zrobiony.</summary>
    public string Profile
    {
        get { try { return File.Exists(ProfilePath) ? File.ReadAllText(ProfilePath) : ""; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; } }
        set
        {
            try
            {
                Directory.CreateDirectory(AiDir);
                if (string.IsNullOrWhiteSpace(value)) { if (File.Exists(ProfilePath)) File.Delete(ProfilePath); }
                else File.WriteAllText(ProfilePath, value.Trim() + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CrashLog.Write("AI profile", ex); }
            Touch();
        }
    }
    public bool HasProfile => Profile.Trim().Length > 0;

    /// <summary>„Zacznij od nowa”: kasuje profil współpracy i rozmowę onboardingu.</summary>
    public void ResetOnboarding()
    {
        AiChatStore.Delete(OnboardingPath);
        Profile = "";
    }

    /// <summary>Dostawca asystenta: własne AI, gdy user tak wybrał i jest podpięte, inaczej darmowe.</summary>
    public IAiProvider Assistant(string? workDir = null) => Settings.AssistantUsesOwn && Own(workDir) is { } own ? own : Free();
    public bool AssistantOnOwn => Settings.AssistantUsesOwn && Settings.HasOwn;
}
