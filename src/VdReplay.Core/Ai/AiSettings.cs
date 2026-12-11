using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;

namespace VdReplay.Core.Ai;

/// <summary>Rodzaj własnego AI usera.</summary>
public static class OwnKind
{
    public const string None = "none", OpenAi = "openai", Anthropic = "anthropic", Cli = "cli";
}

/// <summary>Gotowy serwer w formacie OpenAI — wypełnia tylko adres (i podpowiada model).</summary>
public sealed record ApiPreset(string Id, string Name, string BaseUrl, string Model, bool NeedsKey);

public static class ApiPresets
{
    public const string CustomId = "custom";
    public static readonly IReadOnlyList<ApiPreset> All =
    [
        new("openai", "OpenAI", "https://api.openai.com/v1", "gpt-4o-mini", true),
        new("gemini", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash", true),
        new("groq", "Groq", "https://api.groq.com/openai/v1", "llama-3.3-70b-versatile", true),
        new("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", "openai/gpt-4o-mini", true),
        new("deepseek", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat", true),
        new("mistral", "Mistral", "https://api.mistral.ai/v1", "mistral-small-latest", true),
        new("xai", "xAI", "https://api.x.ai/v1", "grok-3-mini", true),
        new("ollama", "Ollama (local)", "http://localhost:11434/v1", "llama3.2", false),
        new("lmstudio", "LM Studio (local)", "http://localhost:1234/v1", "", false),
        new(CustomId, "Custom", "", "", false),
    ];
    public static ApiPreset? Get(string? id) => All.FirstOrDefault(p => p.Id == id);
}

/// <summary>Ustawienia AI w settings.json. Klucze wyłącznie zaszyfrowane (DPAPI, per użytkownik Windows) — nigdy jawnym tekstem.</summary>
public sealed class AiSettings
{
    /// <summary>Darmowy asystent (domyślnie włączony).</summary>
    public bool AssistantOn { get; set; } = true;
    /// <summary>Asystent używa własnego AI usera zamiast darmowego (gdy podpięte).</summary>
    public bool AssistantUsesOwn { get; set; }
    public string FreeUrl { get; set; } = FreeAiProvider.DefaultUrl;
    public string FreeModel { get; set; } = FreeAiProvider.DefaultModel;

    public string OwnKind { get; set; } = Ai.OwnKind.None;
    public string ApiPreset { get; set; } = "openai";
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string Model { get; set; } = "";
    public string AnthropicModel { get; set; } = "claude-sonnet-5-5";
    /// <summary>Klucz serwera OpenAI-compatible, zaszyfrowany DPAPI (base64).</summary>
    public string? KeyProtected { get; set; }
    /// <summary>Klucz Anthropic, zaszyfrowany DPAPI (base64).</summary>
    public string? AnthropicKeyProtected { get; set; }
    public string CliPreset { get; set; } = "claude";
    public string CliModel { get; set; } = "";
    public string CustomCommand { get; set; } = "";

    /// <summary>Okienko kosztów AI journal potwierdzone.</summary>
    public bool JournalCostAccepted { get; set; }
    /// <summary>AI czyta zrzuty trade'u (domyślnie wył.).</summary>
    public bool JournalReadsShots { get; set; }

    /// <summary>Serwer MCP (e6g): domyślnie wyłączony.</summary>
    public Mcp.McpSettings Mcp { get; set; } = new();

    [JsonIgnore] public bool HasOwn => OwnKind is Ai.OwnKind.OpenAi or Ai.OwnKind.Anthropic or Ai.OwnKind.Cli;

    [JsonIgnore] public string? Key { get => KeyVault.Unprotect(KeyProtected); set => KeyProtected = KeyVault.Protect(value); }
    [JsonIgnore] public string? AnthropicKey { get => KeyVault.Unprotect(AnthropicKeyProtected); set => AnthropicKeyProtected = KeyVault.Protect(value); }

    public AiSettings Clone() { var c = (AiSettings)MemberwiseClone(); c.Mcp = (Mcp.McpSettings)Mcp.MemberwiseCloneMcp(); return c; }
}

/// <summary>Fabryka dostawców z ustawień.</summary>
public static class AiProviders
{
    public static IAiProvider Free(AiSettings s, HttpClient? http = null) => new FreeAiProvider(s.FreeUrl, s.FreeModel, http);

    /// <summary>Własne AI usera; null = nie podpięte (albo brak klucza tam, gdzie jest wymagany).</summary>
    public static IAiProvider? Own(AiSettings s, string workDir, HttpClient? http = null, ICliRunner? runner = null)
    {
        switch (s.OwnKind)
        {
            case OwnKind.OpenAi:
                if (string.IsNullOrWhiteSpace(s.BaseUrl)) return null;
                var p = ApiPresets.Get(s.ApiPreset);
                var key = s.Key;
                if (p is { NeedsKey: true } && string.IsNullOrWhiteSpace(key)) return null;
                return new OpenAiCompatProvider(AiWire.ChatUrl(s.BaseUrl), key, s.Model, http, p?.Name ?? "OpenAI-compatible");
            case OwnKind.Anthropic:
                var ak = s.AnthropicKey;
                return string.IsNullOrWhiteSpace(ak) || string.IsNullOrWhiteSpace(s.AnthropicModel) ? null : new AnthropicProvider(ak, s.AnthropicModel, http);
            case OwnKind.Cli:
                var preset = s.CliPreset == CliPresets.CustomId
                    ? (string.IsNullOrWhiteSpace(s.CustomCommand) ? null : CliPresets.Custom(s.CustomCommand))
                    : CliPresets.Get(s.CliPreset);
                return preset is null ? null : new CliProvider(preset, s.CliModel, workDir, runner);
            default: return null;
        }
    }

    /// <summary>Krótki opis podpiętego AI (do etykiet).</summary>
    public static string Describe(AiSettings s) => s.OwnKind switch
    {
        OwnKind.OpenAi => $"{ApiPresets.Get(s.ApiPreset)?.Name ?? "OpenAI-compatible"}{(string.IsNullOrWhiteSpace(s.Model) ? "" : " · " + s.Model)}",
        OwnKind.Anthropic => "Anthropic · " + s.AnthropicModel,
        OwnKind.Cli => s.CliPreset == CliPresets.CustomId ? "Custom command" : CliPresets.Get(s.CliPreset)?.Name ?? "CLI",
        _ => "not connected",
    };
}

/// <summary>Szyfrowanie kluczy DPAPI (CryptProtectData, zakres bieżącego użytkownika Windows). Poza Windows klucz nie jest zapisywany.</summary>
public static class KeyVault
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("VdReplay.Ai.v1");

    public static string? Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain) || !OperatingSystem.IsWindows()) return null;
        var data = Crypt(Encoding.UTF8.GetBytes(plain), protect: true);
        return data is null ? null : Convert.ToBase64String(data);
    }

    public static string? Unprotect(string? b64)
    {
        if (string.IsNullOrEmpty(b64) || !OperatingSystem.IsWindows()) return null;
        try
        {
            var data = Crypt(Convert.FromBase64String(b64), protect: false);
            return data is null ? null : Encoding.UTF8.GetString(data);
        }
        catch (FormatException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }

    private const int UiForbidden = 0x1;

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob dataIn, string? description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref Blob dataIn, IntPtr description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    private static byte[]? Crypt(byte[] input, bool protect)
    {
        var hIn = GCHandle.Alloc(input, GCHandleType.Pinned);
        var hEnt = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var bin = new Blob { Size = input.Length, Data = hIn.AddrOfPinnedObject() };
            var bent = new Blob { Size = Entropy.Length, Data = hEnt.AddrOfPinnedObject() };
            Blob outBlob;
            var ok = protect
                ? CryptProtectData(ref bin, "VdReplay AI key", ref bent, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outBlob)
                : CryptUnprotectData(ref bin, IntPtr.Zero, ref bent, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outBlob);
            if (!ok) return null;
            try
            {
                var res = new byte[outBlob.Size];
                Marshal.Copy(outBlob.Data, res, 0, outBlob.Size);
                return res;
            }
            finally { LocalFree(outBlob.Data); }
        }
        finally { hIn.Free(); hEnt.Free(); }
    }
}
