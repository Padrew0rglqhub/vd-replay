namespace VdReplay.Core.Mcp;

/// <summary>Gotowy fragment konfiguracji klienta MCP (tylko do schowka — apka niczego nie zapisuje w konfiguracji AI usera).</summary>
public sealed record McpClientConfig(string Id, string Name, string Where, string Snippet, bool Verified, string Note);

/// <summary>
/// Fragmenty konfiguracji dla popularnych klientów. Formaty sprawdzone w oficjalnej dokumentacji 09.12.2026 (Verified = true):
/// Claude Code (code.claude.com/docs/en/mcp), Codex (learn.chatgpt.com/docs/extend/mcp), Gemini CLI (github google-gemini/gemini-cli docs/tools/mcp-server.md),
/// Qwen Code (qwenlm.github.io/qwen-code-docs). Niepotwierdzone: Cursor (strona dokumentacji niedostępna) i Claude Desktop (plik konfiguracyjny nie przyjmuje
/// adresu HTTP; własne konektory łączą się z chmury Anthropic, więc nie widzą 127.0.0.1 — zostaje most mcp-remote).
/// </summary>
public static class McpConfigs
{
    public const string ServerKey = "vd-replay";

    public static IReadOnlyList<McpClientConfig> All(string url) =>
    [
        new("claude", "Claude Code", "Run once in a terminal",
            $"claude mcp add --transport http --scope user {ServerKey} {url}", true,
            "--scope user makes it available in every folder; leave it out to add it only for the current project."),
        new("codex", "Codex CLI", "~/.codex/config.toml",
            $"[mcp_servers.vd_replay]\nurl = \"{url}\"", true,
            "Streamable HTTP via 'url'. Very old Codex versions also needed experimental_use_rmcp_client = true (not confirmed for current ones)."),
        new("gemini", "Gemini CLI", "~/.gemini/settings.json (inside \"mcpServers\")",
            Json("httpUrl", url), true, "Gemini uses 'httpUrl' for Streamable HTTP ('url' means the older SSE transport)."),
        new("qwen", "Qwen Code", "~/.qwen/settings.json (inside \"mcpServers\")",
            Json("httpUrl", url), true, "Same format as Gemini CLI."),
        new("cursor", "Cursor", "~/.cursor/mcp.json",
            Json("url", url), false, "Format not confirmed in the official docs."),
        new("desktop", "Claude Desktop", "%APPDATA%\\Claude\\claude_desktop_config.json",
            $"{{\n  \"mcpServers\": {{\n    \"{ServerKey}\": {{\n      \"command\": \"npx\",\n      \"args\": [\"-y\", \"mcp-remote\", \"{url}\"]\n    }}\n  }}\n}}", false,
            "Claude Desktop's config file only starts local programs, and custom connectors connect from Anthropic's cloud (they cannot reach 127.0.0.1). This bridge needs Node.js; not confirmed."),
    ];

    private static string Json(string key, string url) =>
        $"{{\n  \"mcpServers\": {{\n    \"{ServerKey}\": {{\n      \"{key}\": \"{url}\"\n    }}\n  }}\n}}";
}
