using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VdReplay.Core.Mcp;

/// <summary>Ustawienia serwera MCP (zębatka AI). Domyślnie wyłączony; nasłuch wyłącznie na 127.0.0.1.</summary>
public sealed class McpSettings
{
    /// <summary>Domyślny port: spoza popularnych zakresów deweloperskich (3000/5000/8000/8080…), poniżej zakresu portów efemerycznych Windows (49152+).</summary>
    public const int DefaultPort = 47615;

    public bool On { get; set; }
    public int Port { get; set; } = DefaultPort;
    /// <summary>Losowy token w adresie (/mcp/&lt;token&gt;) albo w nagłówku Authorization: Bearer. Pusty = wygenerowany przy włączeniu.</summary>
    public string Token { get; set; } = "";
    /// <summary>„Pozwól AI zapisywać notatki i rysunki” (domyślnie wył.).</summary>
    public bool AllowWrite { get; set; }
    /// <summary>„Pozwól AI sterować replayem” (domyślnie wył.).</summary>
    public bool AllowControl { get; set; }
    /// <summary>„Pozwól AI tworzyć wskaźniki” (e6h; domyślnie wył.): pisanie, kompilacja i dodawanie własnych wskaźników.</summary>
    public bool AllowIndicators { get; set; }

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>Port w dozwolonym zakresie (1024–65535), inaczej domyślny.</summary>
    public int SafePort => Port is >= 1024 and <= 65535 ? Port : DefaultPort;

    public string EnsureToken()
    {
        if (string.IsNullOrWhiteSpace(Token) || Token.Length < 16) Token = NewToken();
        return Token;
    }

    public McpSettings MemberwiseCloneMcp() => (McpSettings)MemberwiseClone();

    public bool Allows(McpAccess a) => a switch { McpAccess.Write => AllowWrite, McpAccess.Control => AllowControl, McpAccess.Indicators => AllowIndicators, _ => true };
}

/// <summary>Uprawnienie narzędzia: odczyt (zawsze, gdy MCP wł.), zapis notatek/rysunków, sterowanie replayem.</summary>
public enum McpAccess { Read, Write, Control, Indicators }

/// <summary>Narzędzie MCP: nazwa, opis (po angielsku), JSON Schema wejścia, uprawnienie, wykonanie.</summary>
public sealed record McpTool(string Name, string Description, JsonObject Schema, McpAccess Access, Func<McpArgs, CancellationToken, Task<McpResult>> Run);

/// <summary>Błąd po stronie narzędzia (zły argument, brak sesji…) — wraca do AI jako wynik z isError, nie jako błąd protokołu.</summary>
public sealed class McpToolException(string message) : Exception(message);

/// <summary>Argumenty wywołania narzędzia z prostą walidacją.</summary>
public sealed class McpArgs(JsonObject? o)
{
    private readonly JsonObject _o = o ?? [];
    public JsonObject Raw => _o;
    public bool Has(string name) => _o.TryGetPropertyValue(name, out var v) && v is not null;

    public string? Str(string name)
    {
        if (!_o.TryGetPropertyValue(name, out var v) || v is null) return null;
        return v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.Number => v.ToJsonString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => throw new McpToolException($"'{name}' must be a string."),
        };
    }

    public string Req(string name) => Str(name) is { Length: > 0 } s ? s : throw new McpToolException($"'{name}' is required.");

    public double? Num(string name)
    {
        if (!_o.TryGetPropertyValue(name, out var v) || v is null) return null;
        if (v.GetValueKind() == JsonValueKind.Number) return double.Parse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
        if (v.GetValueKind() == JsonValueKind.String && double.TryParse(v.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        throw new McpToolException($"'{name}' must be a number.");
    }

    public int Int(string name, int def, int min, int max) => Num(name) is { } d ? (int)Math.Clamp(Math.Round(d), min, max) : def;

    public bool Bool(string name, bool def = false)
    {
        if (!_o.TryGetPropertyValue(name, out var v) || v is null) return def;
        return v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => v.GetValue<string>().Equals("true", StringComparison.OrdinalIgnoreCase),
            _ => throw new McpToolException($"'{name}' must be true or false."),
        };
    }
}

/// <summary>Wynik narzędzia: lista treści (tekst / obraz) + isError.</summary>
public sealed class McpResult
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        WriteIndented = false,
    };

    public List<JsonObject> Content { get; } = [];
    public bool IsError { get; init; }

    public static McpResult Text(string text) { var r = new McpResult(); r.Content.Add(new JsonObject { ["type"] = "text", ["text"] = text }); return r; }
    public static McpResult Error(string text) { var r = new McpResult { IsError = true }; r.Content.Add(new JsonObject { ["type"] = "text", ["text"] = text }); return r; }
    public static McpResult Data(object value) => Text(JsonSerializer.Serialize(value, value.GetType(), Json));
    public static McpResult Image(byte[] data, string mime, string? caption = null)
    {
        var r = new McpResult();
        if (caption is not null) r.Content.Add(new JsonObject { ["type"] = "text", ["text"] = caption });
        r.Content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(data), ["mimeType"] = mime });
        return r;
    }

    public JsonObject ToJson()
    {
        var arr = new JsonArray();
        foreach (var c in Content) arr.Add(c.DeepClone());
        return new JsonObject { ["content"] = arr, ["isError"] = IsError };
    }
}

/// <summary>
/// JSON-RPC 2.0 serwera MCP niezależnie od transportu: initialize, ping, tools/list, tools/call (+ puste resources/prompts).
/// Narzędzie wyłączone przełącznikiem w zębatka jest na liście (z dopiskiem), ale jego wywołanie zwraca isError z wyjaśnieniem.
/// </summary>
public sealed class McpProtocol(IReadOnlyList<McpTool> tools, Func<McpAccess, bool> allowed, string instructions, string version = "1.0")
{
    /// <summary>Nazwa przełącznika w zębatka AI dla uprawnienia.</summary>
    public static string SwitchName(McpAccess a) => a switch
    {
        McpAccess.Write => "Allow AI to write notes, drawings and data",
        McpAccess.Control => "Allow AI to control the replay",
        McpAccess.Indicators => "Allow AI to create indicators",
        _ => "",
    };

    public const string ServerName = "vd-replay";
    /// <summary>Obsługiwane wersje protokołu (najnowsza pierwsza); klient z inną dostaje najnowszą.</summary>
    public static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    public IReadOnlyList<McpTool> Tools => tools;
    /// <summary>Klient przedstawił się w initialize (nazwa z clientInfo).</summary>
    public event Action<string>? ClientInitialized;
    /// <summary>Wykonane narzędzie (nazwa) — do statusu.</summary>
    public event Action<string>? ToolCalled;

    public const int ParseError = -32700, InvalidRequest = -32600, MethodNotFound = -32601, InvalidParams = -32602, InternalError = -32603;

    /// <summary>Obsługa jednej wiadomości albo paczki (tablicy). null = nic do odesłania (same powiadomienia / odpowiedzi).</summary>
    public async Task<JsonNode?> HandleAsync(JsonNode? msg, CancellationToken ct)
    {
        if (msg is JsonArray batch)
        {
            if (batch.Count == 0) return Err(null, InvalidRequest, "Empty batch");
            var res = new JsonArray();
            foreach (var m in batch) if (await HandleOneAsync(m, ct) is { } r) res.Add(r);
            return res.Count == 0 ? null : res;
        }
        return await HandleOneAsync(msg, ct);
    }

    private async Task<JsonNode?> HandleOneAsync(JsonNode? msg, CancellationToken ct)
    {
        if (msg is not JsonObject o) return Err(null, InvalidRequest, "Invalid request");
        var id = o["id"]?.DeepClone();
        var method = o["method"] is JsonValue mv && mv.TryGetValue<string>(out var ms) ? ms : null;
        if (method is null) return o.ContainsKey("result") || o.ContainsKey("error") ? null : Err(id, InvalidRequest, "Missing method");
        var isNotification = !o.ContainsKey("id");
        try
        {
            var result = await DispatchAsync(method, o["params"] as JsonObject, ct);
            if (isNotification) return null;
            return result is null ? Err(id, MethodNotFound, "Method not found: " + method) : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        }
        catch (McpProtocolException ex) { return isNotification ? null : Err(id, ex.Code, ex.Message); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return isNotification ? null : Err(id, InternalError, ex.Message); }
    }

    private async Task<JsonNode?> DispatchAsync(string method, JsonObject? p, CancellationToken ct)
    {
        switch (method)
        {
            case "initialize":
                var asked = p?["protocolVersion"]?.GetValue<string>();
                var ver = asked is not null && Versions.Contains(asked) ? asked : Versions[0];
                var name = p?["clientInfo"]?["name"]?.GetValue<string>() ?? "client";
                ClientInitialized?.Invoke(name);
                return new JsonObject
                {
                    ["protocolVersion"] = ver,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = ServerName, ["title"] = "VD Replay", ["version"] = version },
                    ["instructions"] = instructions,
                };
            case "ping": return new JsonObject();
            case "tools/list":
                var arr = new JsonArray();
                foreach (var t in tools)
                {
                    var desc = t.Description + (allowed(t.Access) ? "" : $" [Currently OFF: the user must enable '{SwitchName(t.Access)}' in VD Replay Settings → AI.]");
                    arr.Add(new JsonObject { ["name"] = t.Name, ["description"] = desc, ["inputSchema"] = t.Schema.DeepClone() });
                }
                return new JsonObject { ["tools"] = arr };
            case "tools/call":
                var tn = p?["name"]?.GetValue<string>() ?? throw new McpProtocolException(InvalidParams, "Missing tool name");
                var tool = tools.FirstOrDefault(t => t.Name == tn) ?? throw new McpProtocolException(InvalidParams, "Unknown tool: " + tn);
                if (!allowed(tool.Access))
                    return McpResult.Error(tool.Access switch
                    {
                        McpAccess.Write => "Writing is switched off. ",
                        McpAccess.Control => "Replay control is switched off. ",
                        _ => "Creating indicators is switched off. ",
                    } + $"Ask the user to enable '{SwitchName(tool.Access)}' in VD Replay Settings → AI.").ToJson();
                McpResult r;
                try { r = await tool.Run(new McpArgs(p?["arguments"] as JsonObject), ct); }
                catch (McpToolException ex) { r = McpResult.Error(ex.Message); }
                ToolCalled?.Invoke(tn);
                return r.ToJson();
            case "resources/list": return new JsonObject { ["resources"] = new JsonArray() };
            case "resources/templates/list": return new JsonObject { ["resourceTemplates"] = new JsonArray() };
            case "prompts/list": return new JsonObject { ["prompts"] = new JsonArray() };
            default:
                return method.StartsWith("notifications/", StringComparison.Ordinal) ? new JsonObject() : null;
        }
    }

    private static JsonObject Err(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}

public sealed class McpProtocolException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}
