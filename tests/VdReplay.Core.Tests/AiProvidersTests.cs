using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using VdReplay.Core.Ai;

namespace VdReplay.Core.Tests;

/// <summary>Warstwa dostawców AI (e6f A) na atrapach: budowa zapytań, strumień, anulowanie, błędy, CLI, szyfrowanie kluczy.</summary>
public class AiProvidersTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> f) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Req, string Body)> Seen { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return await f(request, ct);
        }
    }

    private static HttpResponseMessage Sse(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
    private static AiRequest Req(bool image = false) => new()
    {
        System = "SYS",
        Messages = [AiMessage.User("first"), AiMessage.Assistant("answer"), AiMessage.User("look", image ? [new AiImage { Data = [1, 2, 3] }] : null)],
        MaxTokens = 300,
    };

    [Fact]
    public void OpenAiBody_text_and_image()
    {
        var o = AiWire.OpenAiBody(Req(), "m1");
        Assert.Equal("m1", (string?)o["model"]);
        Assert.True((bool)o["stream"]!);
        var msgs = o["messages"]!.AsArray();
        Assert.Equal(4, msgs.Count);
        Assert.Equal("system", (string?)msgs[0]!["role"]);
        Assert.Equal("look", (string?)msgs[3]!["content"]);

        var withImg = AiWire.OpenAiBody(Req(image: true), "m1")["messages"]!.AsArray()[3]!["content"]!.AsArray();
        Assert.Equal("text", (string?)withImg[0]!["type"]);
        Assert.Equal("image_url", (string?)withImg[1]!["type"]);
        Assert.Equal("data:image/png;base64,AQID", (string?)withImg[1]!["image_url"]!["url"]);
    }

    [Fact]
    public void AnthropicBody_text_and_image()
    {
        var o = AiWire.AnthropicBody(Req(image: true), "claude-x");
        Assert.Equal("SYS", (string?)o["system"]);
        Assert.Equal(300, (int)o["max_tokens"]!);
        var msgs = o["messages"]!.AsArray();
        Assert.Equal(3, msgs.Count);   // system osobno
        var last = msgs[2]!["content"]!.AsArray();
        Assert.Equal("image", (string?)last[0]!["type"]);
        Assert.Equal("base64", (string?)last[0]!["source"]!["type"]);
        Assert.Equal("AQID", (string?)last[0]!["source"]!["data"]);
        Assert.Equal("look", (string?)last[1]!["text"]);
        Assert.Single(msgs[0]!["content"]!.AsArray());
    }

    [Fact]
    public void Urls_from_base()
    {
        Assert.Equal("https://api.openai.com/v1/chat/completions", AiWire.ChatUrl("https://api.openai.com/v1/"));
        Assert.Equal("https://x/v1/chat/completions", AiWire.ChatUrl("https://x/v1/chat/completions"));
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", AiWire.ChatUrl("https://generativelanguage.googleapis.com/v1beta/openai"));
        Assert.Equal("https://x/v1/models", AiWire.ModelsUrl("https://x/v1/chat/completions"));
    }

    [Fact]
    public async Task OpenAi_streams_content_skips_reasoning_and_sends_key()
    {
        var h = new FakeHandler((_, _) => Task.FromResult(Sse(
            "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\",\"reasoning\":\"thinking\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"Hel\"}}]}\n\n: keep-alive\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"lo\"}}]}\n\ndata: [DONE]\n\n")));
        var p = new OpenAiCompatProvider("https://srv/v1/chat/completions", "sk-1", "m", new HttpClient(h));
        var parts = new List<string>();
        await foreach (var s in p.StreamAsync(Req())) parts.Add(s);
        Assert.Equal(["Hel", "lo"], parts);
        Assert.Equal("Bearer sk-1", h.Seen[0].Req.Headers.Authorization!.ToString());
        Assert.Equal("m", (string?)JsonNode.Parse(h.Seen[0].Body)!["model"]);
    }

    [Fact]
    public async Task OpenAi_plain_json_answer_when_server_ignores_stream()
    {
        var h = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"whole\"}}]}", Encoding.UTF8, "application/json") }));
        Assert.Equal("whole", await new OpenAiCompatProvider("https://srv/chat/completions", null, null, new HttpClient(h)).CompleteAsync(Req()));
        Assert.Null(h.Seen[0].Req.Headers.Authorization);
    }

    [Fact]
    public async Task Anthropic_streams_text_delta_with_headers()
    {
        var h = new FakeHandler((_, _) => Task.FromResult(Sse(
            "event: message_start\ndata: {\"type\":\"message_start\"}\n\n" +
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"Hi \"}}\n\n" +
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"there\"}}\n\n" +
            "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n")));
        var p = new AnthropicProvider("ak", "claude-x", new HttpClient(h));
        Assert.Equal("Hi there", await p.CompleteAsync(Req()));
        var r = h.Seen[0].Req;
        Assert.Equal("https://api.anthropic.com/v1/messages", r.RequestUri!.ToString());
        Assert.Equal("ak", r.Headers.GetValues("x-api-key").Single());
        Assert.Equal(AiWire.AnthropicVersion, r.Headers.GetValues("anthropic-version").Single());
    }

    [Fact]
    public async Task Anthropic_error_event_in_stream()
    {
        var h = new FakeHandler((_, _) => Task.FromResult(Sse("data: {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}\n\n")));
        var ex = await Assert.ThrowsAsync<AiException>(() => new AnthropicProvider("k", "m", new HttpClient(h)).CompleteAsync(Req()));
        Assert.Equal(AiErrorKind.RateLimit, ex.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, AiErrorKind.Auth)]
    [InlineData(HttpStatusCode.TooManyRequests, AiErrorKind.RateLimit)]
    [InlineData(HttpStatusCode.NotFound, AiErrorKind.Config)]
    [InlineData(HttpStatusCode.BadGateway, AiErrorKind.Server)]
    public async Task Http_errors_have_readable_kind(HttpStatusCode code, AiErrorKind kind)
    {
        var h = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent("{\"error\":{\"message\":\"nope\"}}") }));
        var ex = await Assert.ThrowsAsync<AiException>(() => new OpenAiCompatProvider("https://s/chat/completions", "k", "m", new HttpClient(h)).CompleteAsync(Req()));
        Assert.Equal(kind, ex.Kind);
        Assert.Contains("nope", ex.Message);
    }

    [Fact]
    public async Task Network_failure_is_readable()
    {
        var h = new FakeHandler((_, _) => throw new HttpRequestException("dns"));
        var ex = await Assert.ThrowsAsync<AiException>(() => new OpenAiCompatProvider("https://s/chat/completions", null, null, new HttpClient(h)).CompleteAsync(Req()));
        Assert.Equal(AiErrorKind.Network, ex.Kind);
    }

    [Fact]
    public async Task Timeout_vs_user_cancel()
    {
        var h = new FakeHandler(async (_, ct) => { await Task.Delay(5000, ct); return Sse(""); });
        var slow = new OpenAiCompatProvider("https://s/chat/completions", null, null, new HttpClient(h)) { Timeout = TimeSpan.FromMilliseconds(100) };
        Assert.Equal(AiErrorKind.Timeout, (await Assert.ThrowsAsync<AiException>(() => slow.CompleteAsync(Req()))).Kind);

        using var cts = new CancellationTokenSource(100);
        var p = new OpenAiCompatProvider("https://s/chat/completions", null, null, new HttpClient(h));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p.CompleteAsync(Req(), cts.Token));
    }

    [Fact]
    public async Task Cancel_mid_stream_stops_reading()
    {
        var h = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SlowSse()) { Headers = { { "Content-Type", "text/event-stream" } } } }));
        var p = new OpenAiCompatProvider("https://s/chat/completions", null, null, new HttpClient(h));
        using var cts = new CancellationTokenSource();
        var got = new List<string>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var s in p.StreamAsync(Req(), cts.Token)) { got.Add(s); cts.Cancel(); }
        });
        Assert.Single(got);
    }

    /// <summary>Strumień: jedna linia od razu, potem czeka w nieskończoność (do anulowania).</summary>
    private sealed class SlowSse : Stream
    {
        private readonly byte[] _first = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"a\"}}]}\n\n");
        private bool _sent;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_sent) { _sent = true; _first.CopyTo(buffer); return _first.Length; }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Free_provider_strips_images_and_softens_errors()
    {
        FreeAiProvider.Gap = TimeSpan.Zero;
        var ok = new FakeHandler((_, _) => Task.FromResult(Sse("data: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\ndata: [DONE]\n\n")));
        var p = new FreeAiProvider(null, null, new HttpClient(ok));
        Assert.False(p.ReadsImages);
        Assert.Equal("ok", await p.CompleteAsync(Req(image: true)));
        Assert.Equal(FreeAiProvider.DefaultUrl, ok.Seen[0].Req.RequestUri!.ToString());
        Assert.DoesNotContain("image_url", ok.Seen[0].Body);
        Assert.Null(ok.Seen[0].Req.Headers.Authorization);

        var bad = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)));
        var ex = await Assert.ThrowsAsync<AiException>(() => new FreeAiProvider("https://other/openai", null, new HttpClient(bad)).CompleteAsync(Req()));
        Assert.Equal(AiErrorKind.Unavailable, ex.Kind);
        Assert.Equal(FreeAiProvider.Unavailable, ex.Message);
        Assert.Equal("https://other/openai", bad.Seen[0].Req.RequestUri!.ToString());
    }

    [Fact]
    public async Task Free_provider_keeps_gap_between_requests()
    {
        FreeAiProvider.Gap = TimeSpan.FromMilliseconds(300);
        try
        {
            var times = new List<DateTime>();
            var h = new FakeHandler((_, _) => { lock (times) times.Add(DateTime.UtcNow); return Task.FromResult(Sse("data: [DONE]\n\n")); });
            var p = new FreeAiProvider(null, null, new HttpClient(h));
            await Task.WhenAll(p.CompleteAsync(Req()), p.CompleteAsync(Req()));
            Assert.Equal(2, times.Count);
            Assert.True((times[1] - times[0]).TotalMilliseconds >= 250, "odstęp między zapytaniami");
        }
        finally { FreeAiProvider.Gap = TimeSpan.Zero; }
    }

    [Fact]
    public async Task Models_list()
    {
        var h = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[{\"id\":\"b\"},{\"id\":\"a\"}]}") }));
        Assert.Equal(["a", "b"], await new OpenAiCompatProvider("https://s/v1/chat/completions", "k", null, new HttpClient(h)).ListModelsAsync());
        Assert.Equal("https://s/v1/models", h.Seen[0].Req.RequestUri!.ToString());
    }

    // ── CLI ──

    private sealed class FakeRunner(params string[] output) : ICliRunner
    {
        public string? Exe; public List<string> Args = []; public string? Stdin; public string? Dir;
        public Exception? Throw;
        public async IAsyncEnumerable<string> RunAsync(string exe, IReadOnlyList<string> args, string? stdin, string workDir, [EnumeratorCancellation] CancellationToken ct)
        {
            Exe = exe; Args = [.. args]; Stdin = stdin; Dir = workDir;
            if (Throw is not null) throw Throw;
            foreach (var o in output) { ct.ThrowIfCancellationRequested(); await Task.Yield(); yield return o; }
        }
    }

    [Fact]
    public async Task Cli_claude_preset_uses_stdin_and_disables_tools()
    {
        var r = new FakeRunner("Hel", "lo");
        var p = new CliProvider(CliPresets.Get("claude")!, "sonnet", "C:/sess", r, _ => "C:/bin/claude.exe");
        Assert.Equal("Hello", await p.CompleteAsync(Req()));
        Assert.Equal("C:/bin/claude.exe", r.Exe);
        Assert.Equal("C:/sess", r.Dir);
        Assert.Contains("-p", r.Args);
        var ti = r.Args.IndexOf("--tools");
        Assert.Equal("", r.Args[ti + 1]);
        Assert.Equal("sonnet", r.Args[r.Args.IndexOf("--model") + 1]);
        Assert.Contains("SYS", r.Stdin);
        Assert.Contains("look", r.Stdin);
        Assert.False(p.ReadsImages);
    }

    [Fact]
    public async Task Cli_codex_passes_images_as_files_and_cleans_up()
    {
        var r = new FakeRunner("ok");
        var p = new CliProvider(CliPresets.Get("codex")!, null, "C:/sess", r, _ => "codex.exe");
        Assert.True(p.ReadsImages);
        await p.CompleteAsync(Req(image: true));
        Assert.Equal("exec", r.Args[0]);
        Assert.Equal("-", r.Args[^1]);
        Assert.DoesNotContain("-m", r.Args);
        var img = r.Args[r.Args.IndexOf("-i") + 1];
        Assert.False(File.Exists(img), "plik tymczasowy obrazu usunięty po odpowiedzi");
        Assert.NotNull(r.Stdin);
    }

    [Fact]
    public async Task Cli_missing_program_and_errors()
    {
        var p = new CliProvider(CliPresets.Get("gemini")!, null, ".", new FakeRunner(), _ => null);
        Assert.Equal(AiErrorKind.MissingProgram, (await Assert.ThrowsAsync<AiException>(() => p.CompleteAsync(Req()))).Kind);
        var bad = new FakeRunner { Throw = new AiException(AiErrorKind.Server, "boom") };
        Assert.Equal("boom", (await Assert.ThrowsAsync<AiException>(() => new CliProvider(CliPresets.Get("gemini")!, null, ".", bad, _ => "g.exe").CompleteAsync(Req()))).Message);
    }

    [Fact]
    public async Task Cli_custom_command_prompt_as_argument_or_stdin()
    {
        var r = new FakeRunner("x");
        await new CliProvider(CliPresets.Custom("mytool --ask \"{prompt}\" --quiet"), null, ".", r, e => e + ".exe").CompleteAsync(Req());
        Assert.Equal("mytool.exe", r.Exe);
        Assert.Equal("--ask", r.Args[0]);
        Assert.Contains("look", r.Args[1]);
        Assert.Null(r.Stdin);
        var r2 = new FakeRunner("x");
        await new CliProvider(CliPresets.Custom("ollama run llama3"), null, ".", r2, e => e).CompleteAsync(Req());
        Assert.Equal(["run", "llama3"], r2.Args);
        Assert.Contains("look", r2.Stdin);
        Assert.Throws<AiException>(() => CliPresets.Custom("  "));
    }

    [Fact]
    public void Split_command_quotes()
    {
        Assert.Equal(["a", "b c", "", "d"], CliPresets.SplitCommand("a \"b c\" \"\" d"));
    }

    [Fact]
    public async Task Cli_real_process_streams_and_reports_exit_code()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var run = new ProcessCliRunner();
        var sb = new StringBuilder();
        await foreach (var s in run.RunAsync(cmd, ["/c", "echo hello"], null, Path.GetTempPath(), default)) sb.Append(s);
        Assert.Contains("hello", sb.ToString());
        var ex = await Assert.ThrowsAsync<AiException>(async () => { await foreach (var _ in run.RunAsync(cmd, ["/c", "exit 3"], null, ".", default)) { } });
        Assert.Contains("code 3", ex.Message);
        var miss = await Assert.ThrowsAsync<AiException>(async () => { await foreach (var _ in run.RunAsync("Z:/nope/none.exe", [], null, ".", default)) { } });
        Assert.Equal(AiErrorKind.MissingProgram, miss.Kind);
    }

    [Fact]
    public void Detect_in_path()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-cli-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "fakecli.cmd"), "@echo off");
            Assert.Equal(Path.Combine(dir, "fakecli.cmd"), CliDetect.Find("fakecli", dir, ".EXE;.CMD"));
            Assert.Null(CliDetect.Find("otherone", dir, ".EXE;.CMD"));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ── klucze i ustawienia ──

    [Fact]
    public void Keys_are_encrypted_never_plain_in_json()
    {
        if (!OperatingSystem.IsWindows()) return;
        var s = new AiSettings { Key = "sk-secret-123", AnthropicKey = "ant-secret-9" };
        Assert.Equal("sk-secret-123", s.Key);
        Assert.Equal("ant-secret-9", s.AnthropicKey);
        var json = System.Text.Json.JsonSerializer.Serialize(new Settings.AppSettings { Ai = s });
        Assert.DoesNotContain("sk-secret", json);
        Assert.DoesNotContain("ant-secret", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<Settings.AppSettings>(json)!;
        Assert.Equal("sk-secret-123", back.Ai.Key);
        Assert.Null(KeyVault.Unprotect("bm90LWRwYXBp"));
        s.Key = null;
        Assert.Null(s.KeyProtected);
    }

    [Fact]
    public void Factory_own_provider_needs_config()
    {
        var s = new AiSettings();
        Assert.True(s.AssistantOn);
        Assert.False(s.HasOwn);
        Assert.Null(AiProviders.Own(s, "."));
        s.OwnKind = OwnKind.OpenAi; s.ApiPreset = "ollama"; s.BaseUrl = "http://localhost:11434/v1"; s.Model = "llama3.2";
        Assert.IsType<OpenAiCompatProvider>(AiProviders.Own(s, "."));
        s.ApiPreset = "openai";
        Assert.Null(AiProviders.Own(s, "."));   // OpenAI bez klucza
        s.OwnKind = OwnKind.Cli; s.CliPreset = "codex";
        Assert.IsType<CliProvider>(AiProviders.Own(s, "."));
        s.CliPreset = CliPresets.CustomId;
        Assert.Null(AiProviders.Own(s, "."));
        Assert.Equal(FreeAiProvider.DefaultUrl, ((FreeAiProvider)AiProviders.Free(s)).Name.Length > 0 ? s.FreeUrl : "");
        Assert.All(ApiPresets.All.Where(p => p.Id != ApiPresets.CustomId), p => Assert.StartsWith("http", p.BaseUrl));
        Assert.Equal(6, CliPresets.All.Count);
    }
}
