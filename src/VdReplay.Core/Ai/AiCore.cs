namespace VdReplay.Core.Ai;

public enum AiRole { User, Assistant }

/// <summary>Obraz dołączony do wiadomości (PNG/JPEG); <see cref="Path"/> potrzebna dostawcom CLI, które czytają pliki.</summary>
public sealed class AiImage
{
    public string MediaType { get; init; } = "image/png";
    public byte[] Data { get; init; } = [];
    public string? Path { get; init; }
}

public sealed class AiMessage
{
    public AiRole Role { get; init; }
    public string Text { get; init; } = "";
    public IReadOnlyList<AiImage> Images { get; init; } = [];

    public static AiMessage User(string text, IReadOnlyList<AiImage>? images = null) => new() { Role = AiRole.User, Text = text, Images = images ?? [] };
    public static AiMessage Assistant(string text) => new() { Role = AiRole.Assistant, Text = text };
}

/// <summary>Rozmowa do wysłania: prompt systemowy + wiadomości (ostatnia = użytkownika).</summary>
public sealed class AiRequest
{
    public string System { get; init; } = "";
    public IReadOnlyList<AiMessage> Messages { get; init; } = [];
    public int MaxTokens { get; init; } = 1500;
    public bool HasImages => Messages.Any(m => m.Images.Count > 0);
}

public enum AiErrorKind { Network, Auth, RateLimit, MissingProgram, Timeout, Server, Config, Unavailable }

/// <summary>Błąd dostawcy z czytelnym komunikatem dla użytkownika.</summary>
public sealed class AiException(AiErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public AiErrorKind Kind { get; } = kind;

    public static AiException FromStatus(int status, string body)
    {
        var detail = Short(body);
        return status switch
        {
            401 or 403 => new(AiErrorKind.Auth, "The server rejected the key (wrong or expired API key)." + Tail(detail)),
            429 => new(AiErrorKind.RateLimit, "Rate limit reached — wait a moment and try again." + Tail(detail)),
            404 => new(AiErrorKind.Config, "Address or model not found (check the URL and the model name)." + Tail(detail)),
            >= 500 => new(AiErrorKind.Server, $"The AI server failed (HTTP {status}). Try again later." + Tail(detail)),
            _ => new(AiErrorKind.Server, $"The AI server returned HTTP {status}." + Tail(detail)),
        };
    }

    private static string Tail(string d) => d.Length == 0 ? "" : " " + d;
    internal static string Short(string s)
    {
        s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return s.Length > 220 ? s[..220] + "…" : s;
    }
}

/// <summary>Dostawca AI: „wyślij rozmowę → strumień tekstu”. Anulowanie przez token, limit czasu po stronie dostawcy.</summary>
public interface IAiProvider
{
    string Name { get; }
    /// <summary>Czy dostawca przyjmuje obrazy (zrzuty).</summary>
    bool ReadsImages { get; }
    IAsyncEnumerable<string> StreamAsync(AiRequest request, CancellationToken ct = default);
}

public static class AiProviderExtensions
{
    /// <summary>Cała odpowiedź naraz (testy, onboarding).</summary>
    public static async Task<string> CompleteAsync(this IAiProvider p, AiRequest r, CancellationToken ct = default)
    {
        var sb = new System.Text.StringBuilder();
        await foreach (var s in p.StreamAsync(r, ct).ConfigureAwait(false)) sb.Append(s);
        return sb.ToString();
    }
}
