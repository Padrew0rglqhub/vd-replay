using System.Text.Json;
using System.Text.Json.Nodes;

namespace VdReplay.Core.Ai;

/// <summary>Budowa zapytań i czytanie strumieni (SSE) w formacie OpenAI i Anthropic — bez sieci, testowalne.</summary>
public static class AiWire
{
    public const string AnthropicVersion = "2023-06-01";

    /// <summary>Adres czatu z adresu bazowego: „…/v1” → „…/v1/chat/completions” (pełny adres zostaje).</summary>
    public static string ChatUrl(string baseUrl)
    {
        var b = (baseUrl ?? "").Trim().TrimEnd('/');
        return b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ? b : b + "/chat/completions";
    }

    /// <summary>Adres listy modeli z adresu bazowego (albo z adresu czatu).</summary>
    public static string ModelsUrl(string baseUrl)
    {
        var b = (baseUrl ?? "").Trim().TrimEnd('/');
        if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) b = b[..^"/chat/completions".Length];
        if (b.EndsWith("/messages", StringComparison.OrdinalIgnoreCase)) b = b[..^"/messages".Length];
        return b + "/models";
    }

    public static string DataUrl(AiImage i) => $"data:{i.MediaType};base64,{Convert.ToBase64String(i.Data)}";

    /// <summary>Treść zapytania /chat/completions (stream). Obrazy jako image_url z data:URL; bez obrazów content = zwykły tekst.</summary>
    public static JsonObject OpenAiBody(AiRequest r, string? model, bool stream = true)
    {
        var msgs = new JsonArray();
        if (!string.IsNullOrWhiteSpace(r.System)) msgs.Add(new JsonObject { ["role"] = "system", ["content"] = r.System });
        foreach (var m in r.Messages)
        {
            JsonNode content;
            if (m.Images.Count == 0) content = JsonValue.Create(m.Text)!;
            else
            {
                var parts = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = m.Text } };
                foreach (var i in m.Images) parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = DataUrl(i) } });
                content = parts;
            }
            msgs.Add(new JsonObject { ["role"] = m.Role == AiRole.User ? "user" : "assistant", ["content"] = content });
        }
        var o = new JsonObject();
        if (!string.IsNullOrWhiteSpace(model)) o["model"] = model;
        o["messages"] = msgs;
        o["stream"] = stream;
        o["max_tokens"] = r.MaxTokens;
        return o;
    }

    /// <summary>Treść zapytania Anthropic /v1/messages (stream). Obrazy jako bloki image/base64 przed tekstem.</summary>
    public static JsonObject AnthropicBody(AiRequest r, string model, bool stream = true)
    {
        var msgs = new JsonArray();
        foreach (var m in r.Messages)
        {
            var parts = new JsonArray();
            foreach (var i in m.Images)
                parts.Add(new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = i.MediaType, ["data"] = Convert.ToBase64String(i.Data) } });
            parts.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text.Length == 0 ? "…" : m.Text });
            msgs.Add(new JsonObject { ["role"] = m.Role == AiRole.User ? "user" : "assistant", ["content"] = parts });
        }
        var o = new JsonObject { ["model"] = model, ["max_tokens"] = r.MaxTokens };
        if (!string.IsNullOrWhiteSpace(r.System)) o["system"] = r.System;
        o["messages"] = msgs;
        o["stream"] = stream;
        return o;
    }

    /// <summary>Kawałek tekstu z linii SSE OpenAI („data: {…}”); null = linia bez tekstu, done = koniec. Pole „reasoning” pomijamy.</summary>
    public static string? OpenAiDelta(string line, out bool done)
    {
        done = false;
        if (!line.StartsWith("data:", StringComparison.Ordinal)) return null;
        var payload = line[5..].Trim();
        if (payload == "[DONE]") { done = true; return null; }
        if (payload.Length == 0) return null;
        using var doc = JsonDocument.Parse(payload);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var err)) throw new AiException(AiErrorKind.Server, "AI server error: " + AiException.Short(ErrorText(err)));
        if (!root.TryGetProperty("choices", out var ch) || ch.ValueKind != JsonValueKind.Array || ch.GetArrayLength() == 0) return null;
        var c0 = ch[0];
        if (c0.TryGetProperty("delta", out var d) && d.TryGetProperty("content", out var t) && t.ValueKind == JsonValueKind.String) return t.GetString();
        if (c0.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var t2) && t2.ValueKind == JsonValueKind.String) return t2.GetString();
        return null;
    }

    /// <summary>Kawałek tekstu z linii SSE Anthropic (content_block_delta / text_delta); błąd w strumieniu = wyjątek.</summary>
    public static string? AnthropicDelta(string line, out bool done)
    {
        done = false;
        if (!line.StartsWith("data:", StringComparison.Ordinal)) return null;
        var payload = line[5..].Trim();
        if (payload.Length == 0) return null;
        using var doc = JsonDocument.Parse(payload);
        var root = doc.RootElement;
        var type = root.TryGetProperty("type", out var ty) ? ty.GetString() : null;
        switch (type)
        {
            case "message_stop": done = true; return null;
            case "error":
                var e = root.TryGetProperty("error", out var er) ? er : root;
                var et = e.TryGetProperty("type", out var ett) ? ett.GetString() : "";
                throw et == "overloaded_error" || et == "rate_limit_error"
                    ? new AiException(AiErrorKind.RateLimit, "The AI service is busy — try again in a moment.")
                    : new AiException(AiErrorKind.Server, "AI server error: " + AiException.Short(ErrorText(e)));
            case "content_block_delta":
                return root.TryGetProperty("delta", out var d) && d.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            default: return null;
        }
    }

    /// <summary>Cała odpowiedź, gdy serwer zignorował „stream” i oddał zwykły JSON.</summary>
    public static string WholeText(string json, bool anthropic)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (anthropic)
        {
            if (!root.TryGetProperty("content", out var c) || c.ValueKind != JsonValueKind.Array) return "";
            return string.Concat(c.EnumerateArray().Where(b => b.TryGetProperty("text", out _)).Select(b => b.GetProperty("text").GetString()));
        }
        return OpenAiDelta("data: " + json, out _) ?? "";
    }

    /// <summary>Nazwy modeli z odpowiedzi /models (OpenAI i Anthropic: data[].id).</summary>
    public static List<string> ModelIds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
        return data.EnumerateArray().Select(x => x.TryGetProperty("id", out var id) ? id.GetString() : null).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string ErrorText(JsonElement e) =>
        e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : e.ToString();

    /// <summary>Rozmowa spłaszczona do jednego tekstu (dla programów CLI, które biorą jeden prompt).</summary>
    public static string Flatten(AiRequest r)
    {
        var sb = new System.Text.StringBuilder();
        if (!string.IsNullOrWhiteSpace(r.System)) sb.Append("<instructions>\n").Append(r.System.Trim()).Append("\n</instructions>\n\n");
        if (r.Messages.Count > 1)
        {
            sb.Append("<conversation_so_far>\n");
            foreach (var m in r.Messages.Take(r.Messages.Count - 1))
                sb.Append(m.Role == AiRole.User ? "USER: " : "ASSISTANT: ").Append(m.Text.Trim()).Append("\n\n");
            sb.Append("</conversation_so_far>\n\n");
        }
        var last = r.Messages.Count > 0 ? r.Messages[^1].Text.Trim() : "";
        sb.Append("Reply as the ASSISTANT to this latest user message (plain text, no tools, no file changes):\n").Append(last).Append('\n');
        return sb.ToString();
    }
}
