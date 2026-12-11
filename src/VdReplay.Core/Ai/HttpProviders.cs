using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace VdReplay.Core.Ai;

/// <summary>Wspólna część dostawców HTTP: wysłanie, limit czasu, mapowanie błędów na czytelne komunikaty, czytanie SSE.</summary>
public abstract class HttpAiProvider : IAiProvider
{
    private static readonly Lazy<HttpClient> Shared = new(() => new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan });
    protected HttpAiProvider(HttpClient? http) => Http = http ?? Shared.Value;
    protected HttpClient Http { get; }

    public abstract string Name { get; }
    public virtual bool ReadsImages => true;
    /// <summary>Limit czasu całej odpowiedzi.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    protected abstract HttpRequestMessage Build(AiRequest r);
    protected abstract string? Delta(string line, out bool done);
    protected abstract bool Anthropic { get; }

    public async IAsyncEnumerable<string> StreamAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(Build(request), HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false); }
        catch (Exception ex) { throw Map(ex, ct); }
        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                var body = "";
                try { body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false); } catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { }
                throw AiException.FromStatus((int)resp.StatusCode, body);
            }
            Stream stream;
            try { stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false); }
            catch (Exception ex) { throw Map(ex, ct); }
            var isJson = resp.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (isJson)
            {
                string all;
                try { all = await reader.ReadToEndAsync(cts.Token).ConfigureAwait(false); } catch (Exception ex) { throw Map(ex, ct); }
                yield return AiWire.WholeText(all, Anthropic);
                yield break;
            }
            while (true)
            {
                string? line;
                try { line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false); }
                catch (Exception ex) { throw Map(ex, ct); }
                if (line is null) yield break;
                string? piece;
                bool done;
                try { piece = Delta(line, out done); }
                catch (System.Text.Json.JsonException) { continue; }   // niepełna / obca linia — pomijamy
                if (!string.IsNullOrEmpty(piece)) yield return piece;
                if (done) yield break;
            }
        }
    }

    /// <summary>Błąd sieci / limit czasu na komunikat; anulowanie przez użytkownika przechodzi dalej jako OperationCanceledException.</summary>
    internal static Exception Map(Exception ex, CancellationToken user)
    {
        if (ex is AiException) return ex;
        if (ex is OperationCanceledException && user.IsCancellationRequested) return ex;
        if (ex is OperationCanceledException or TimeoutException) return new AiException(AiErrorKind.Timeout, "The AI did not answer in time.", ex);
        if (ex is HttpRequestException h)
            return h.StatusCode is { } sc ? AiException.FromStatus((int)sc, h.Message)
                : new AiException(AiErrorKind.Network, "No connection to the AI server (check the internet or the address).", ex);
        if (ex is IOException) return new AiException(AiErrorKind.Network, "The connection to the AI server broke.", ex);
        return new AiException(AiErrorKind.Server, "AI error: " + ex.Message, ex);
    }

    protected static StringContent JsonContent(JsonObject o) => new(o.ToJsonString(), Encoding.UTF8, "application/json");

    /// <summary>Lista modeli (GET …/models); błąd = wyjątek <see cref="AiException"/>.</summary>
    protected async Task<List<string>> GetModelsAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw AiException.FromStatus((int)resp.StatusCode, body);
            return AiWire.ModelIds(body);
        }
        catch (System.Text.Json.JsonException) { throw new AiException(AiErrorKind.Config, "The server does not offer a model list."); }
        catch (Exception ex) when (ex is not AiException) { throw Map(ex, ct); }
    }
}

/// <summary>Dowolny serwer w formacie OpenAI (/chat/completions): OpenAI, Gemini, Groq, OpenRouter, DeepSeek, Mistral, xAI, Ollama, LM Studio…</summary>
public sealed class OpenAiCompatProvider(string chatUrl, string? apiKey, string? model, HttpClient? http = null, string name = "OpenAI-compatible") : HttpAiProvider(http)
{
    public override string Name => name;
    public string Url => chatUrl;
    public string? Model => model;
    protected override bool Anthropic => false;

    protected override HttpRequestMessage Build(AiRequest r)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, chatUrl) { Content = JsonContent(AiWire.OpenAiBody(r, model)) };
        if (!string.IsNullOrWhiteSpace(apiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return req;
    }

    protected override string? Delta(string line, out bool done) => AiWire.OpenAiDelta(line, out done);

    public Task<List<string>> ListModelsAsync(CancellationToken ct = default)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, AiWire.ModelsUrl(chatUrl));
        if (!string.IsNullOrWhiteSpace(apiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return GetModelsAsync(req, ct);
    }
}

/// <summary>Natywne API Anthropic (/v1/messages, nagłówki x-api-key i anthropic-version).</summary>
public sealed class AnthropicProvider(string apiKey, string model, HttpClient? http = null, string baseUrl = AnthropicProvider.DefaultBase) : HttpAiProvider(http)
{
    public const string DefaultBase = "https://api.anthropic.com/v1";
    public override string Name => "Anthropic";
    protected override bool Anthropic => true;

    private HttpRequestMessage With(HttpRequestMessage req)
    {
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", AiWire.AnthropicVersion);
        return req;
    }

    protected override HttpRequestMessage Build(AiRequest r) =>
        With(new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/messages") { Content = JsonContent(AiWire.AnthropicBody(r, model)) });

    protected override string? Delta(string line, out bool done) => AiWire.AnthropicDelta(line, out done);

    public Task<List<string>> ListModelsAsync(CancellationToken ct = default) => GetModelsAsync(With(new HttpRequestMessage(HttpMethod.Get, baseUrl.TrimEnd('/') + "/models")), ct);
}

/// <summary>
/// Darmowy asystent (Pollinations, format OpenAI, bez klucza). Limit anonimowy jest niepewny, więc zapytania idą jedno po drugim z odstępem
/// <see cref="Gap"/>, a każdy błąd zamienia się w łagodne „asystent chwilowo niedostępny”.
/// </summary>
public sealed class FreeAiProvider : IAiProvider
{
    public const string DefaultUrl = "https://text.pollinations.ai/openai";
    public const string DefaultModel = "openai";
    public const string Unavailable = "The free assistant is temporarily unavailable. Try again in a minute.";
    private static readonly SemaphoreSlim Queue = new(1, 1);
    private static DateTime _last = DateTime.MinValue;
    private readonly OpenAiCompatProvider _inner;

    public FreeAiProvider(string? url = null, string? model = null, HttpClient? http = null)
    {
        _inner = new OpenAiCompatProvider(string.IsNullOrWhiteSpace(url) ? DefaultUrl : url.Trim(), null, string.IsNullOrWhiteSpace(model) ? DefaultModel : model, http, "Free assistant")
        { Timeout = TimeSpan.FromSeconds(90) };
    }

    public string Name => "Free assistant (Pollinations)";
    public bool ReadsImages => false;
    /// <summary>Minimalny odstęp między zapytaniami (wszystkie instancje razem).</summary>
    public static TimeSpan Gap { get; set; } = TimeSpan.FromSeconds(5);

    public async IAsyncEnumerable<string> StreamAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Queue.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var wait = _last + Gap - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
            // obrazy nigdy nie idą do darmowego dostawcy
            var textOnly = new AiRequest { System = request.System, MaxTokens = request.MaxTokens, Messages = request.Messages.Select(m => new AiMessage { Role = m.Role, Text = m.Text }).ToList() };
            await using var e = _inner.StreamAsync(textOnly, ct).GetAsyncEnumerator(ct);
            while (true)
            {
                bool more;
                try { more = await e.MoveNextAsync().ConfigureAwait(false); }
                catch (AiException ex) { throw new AiException(AiErrorKind.Unavailable, Unavailable, ex); }
                if (!more) break;
                yield return e.Current;
            }
        }
        finally { _last = DateTime.UtcNow; Queue.Release(); }
    }
}
