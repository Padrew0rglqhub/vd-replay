using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace VdReplay.Core.Ai;

/// <summary>
/// Gotowy program CLI: argumenty trybu nieinteraktywnego z oficjalnej dokumentacji. Żetony w <see cref="Args"/>:
/// <c>{prompt}</c> (cała rozmowa jako argument), <c>{model_args}</c>, <c>{image_args}</c>. Bez <c>{prompt}</c> rozmowa idzie przez stdin.
/// <see cref="Verified"/> = flagi potwierdzone w dokumentacji (inaczej UI pokazuje „unverified”).
/// </summary>
public sealed record CliPreset(string Id, string Name, string Exe, string[] Args, string[] ModelArgs, string[] ImageArgs, bool ReadsImages, bool Verified, string Note)
{
    public bool PromptAsArg => Args.Contains("{prompt}");
}

public static class CliPresets
{
    public const string CustomId = "custom";

    /// <summary>Flagi sprawdzone w dokumentacji 09.12.2026 (code.claude.com/docs cli-reference, learn.chatgpt.com codex exec, gemini-cli docs/cli,
    /// qwen-code headless, opencode.ai/docs/cli, docs.github.com copilot cli).</summary>
    public static readonly IReadOnlyList<CliPreset> All =
    [
        new("claude", "Claude Code", "claude",
            ["-p", "--output-format", "text", "--tools", "", "--no-session-persistence", "--max-turns", "1", "{model_args}"], ["--model", "{model}"], [],
            false, true, "Print mode, all tools off (--tools \"\"), no saved session. Does not read screenshots here."),
        new("codex", "OpenAI Codex CLI", "codex",
            ["exec", "--sandbox", "read-only", "--skip-git-repo-check", "--ephemeral", "--color", "never", "{model_args}", "{image_args}", "-"], ["-m", "{model}"], ["-i", "{image}"],
            true, true, "codex exec, read-only sandbox, prompt from stdin, screenshots via --image."),
        new("gemini", "Gemini CLI", "gemini",
            ["--approval-mode", "plan", "--output-format", "text", "{model_args}", "-p", "Answer the conversation above."], ["-m", "{model}"], [],
            false, true, "Headless (-p appended to stdin), plan approval mode. Does not read screenshots here."),
        new("qwen", "Qwen Code", "qwen",
            ["--approval-mode", "plan", "--output-format", "text", "{model_args}", "-p", "Answer the conversation above."], ["-m", "{model}"], [],
            false, true, "Headless (-p appended to stdin), plan approval mode. Does not read screenshots here."),
        new("opencode", "OpenCode", "opencode",
            ["run", "{model_args}", "{prompt}"], ["-m", "{model}"], [],
            false, false, "opencode run \"…\"; no documented way to switch tools off or pass a model flag — unverified."),
        new("copilot", "GitHub Copilot CLI", "copilot",
            ["-p", "{prompt}", "-s", "{model_args}"], ["--model", "{model}"], [],
            false, false, "copilot -p \"…\"; silent and tool-restriction flags not confirmed for -p — unverified."),
    ];

    public static CliPreset? Get(string? id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>„Własna komenda”: szablon „program arg arg {prompt}”; bez {prompt} rozmowa idzie przez stdin.</summary>
    public static CliPreset Custom(string template)
    {
        var parts = SplitCommand(template);
        if (parts.Count == 0) throw new AiException(AiErrorKind.Config, "The custom command is empty.");
        return new(CustomId, "Custom command", parts[0], [.. parts.Skip(1)], [], [], false, false, "Your own command.");
    }

    /// <summary>Dzieli linię komendy na części (cudzysłowy grupują, "" = pusty argument).</summary>
    public static List<string> SplitCommand(string? s)
    {
        var res = new List<string>();
        if (string.IsNullOrWhiteSpace(s)) return res;
        var cur = new StringBuilder();
        bool inQ = false, any = false;
        foreach (var ch in s)
        {
            if (ch == '"') { inQ = !inQ; any = true; continue; }
            if (char.IsWhiteSpace(ch) && !inQ) { if (any || cur.Length > 0) res.Add(cur.ToString()); cur.Clear(); any = false; continue; }
            cur.Append(ch);
        }
        if (any || cur.Length > 0) res.Add(cur.ToString());
        return res;
    }

    /// <summary>Argumenty z żetonami zastąpionymi (prompt, model, obrazy).</summary>
    public static List<string> Expand(CliPreset p, string prompt, string? model, IReadOnlyList<string> imagePaths)
    {
        var res = new List<string>();
        foreach (var a in p.Args)
        {
            if (a == "{model_args}") { if (!string.IsNullOrWhiteSpace(model)) res.AddRange(p.ModelArgs.Select(x => x.Replace("{model}", model.Trim()))); }
            else if (a == "{image_args}") { if (p.ReadsImages) foreach (var i in imagePaths) res.AddRange(p.ImageArgs.Select(x => x.Replace("{image}", i))); }
            else res.Add(a.Replace("{prompt}", prompt));
        }
        return res;
    }
}

/// <summary>Wyszukiwanie programu w PATH (z rozszerzeniami PATHEXT).</summary>
public static class CliDetect
{
    public static string? Find(string exe, string? pathVar = null, string? pathExt = null)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;
        if (Path.IsPathRooted(exe)) return File.Exists(exe) ? exe : null;
        var exts = (pathExt ?? Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(e => !e.Equals(".PS1", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var dir in (pathVar ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string d;
            try { d = dir.Trim().Trim('"'); if (d.Length == 0) continue; } catch (ArgumentException) { continue; }
            if (Path.HasExtension(exe) && File.Exists(Path.Combine(d, exe))) return Path.Combine(d, exe);
            foreach (var e in exts)
            {
                var full = Path.Combine(d, exe + e.ToLowerInvariant());
                if (File.Exists(full)) return full;
            }
        }
        return null;
    }
}

/// <summary>Uruchamianie procesu ze strumieniem stdout (atrapa w testach).</summary>
public interface ICliRunner
{
    IAsyncEnumerable<string> RunAsync(string exe, IReadOnlyList<string> args, string? stdin, string workDir, CancellationToken ct);
}

/// <summary>Prawdziwy proces: bez okna konsoli, UTF-8, anulowanie zabija drzewo procesu, kod ≠ 0 = błąd z końcówką stderr.</summary>
public sealed class ProcessCliRunner : ICliRunner
{
    public async IAsyncEnumerable<string> RunAsync(string exe, IReadOnlyList<string> args, string? stdin, string workDir, [EnumeratorCancellation] CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Directory.Exists(workDir) ? workDir : Path.GetTempPath(),
        };
        var batch = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        // cmd.exe nie przenosi nowych linii w argumentach — w skryptach .cmd prompt jako argument idzie w jednej linii
        foreach (var a in args) psi.ArgumentList.Add(batch ? a.Replace("\r", " ").Replace("\n", " ") : a);
        using var p = new Process { StartInfo = psi };
        try { p.Start(); }
        catch (Win32Exception ex) { throw new AiException(AiErrorKind.MissingProgram, $"Could not start “{Path.GetFileName(exe)}” — is it installed and in PATH?", ex); }
        var err = new StringBuilder();
        var errTask = Task.Run(async () => { var t = await p.StandardError.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false); lock (err) err.Append(t); }, CancellationToken.None);
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { } });
        try
        {
            if (stdin is not null) await p.StandardInput.WriteAsync(stdin.AsMemory(), ct).ConfigureAwait(false);
            p.StandardInput.Close();
        }
        catch (IOException) { }   // program nie czyta stdin — błąd wyjdzie z kodem wyjścia
        var buf = new char[512];
        while (true)
        {
            int n;
            try { n = await p.StandardOutput.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (IOException ex) { throw new AiException(AiErrorKind.Server, "The program output broke.", ex); }
            if (n == 0) break;
            yield return new string(buf, 0, n);
        }
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        await errTask.ConfigureAwait(false);
        if (p.ExitCode != 0)
        {
            string e; lock (err) e = err.ToString();
            throw new AiException(AiErrorKind.Server, $"“{Path.GetFileName(exe)}” ended with code {p.ExitCode}. {AiException.Short(Last(e, 400))}".Trim());
        }
    }

    private static string Last(string s, int n) => s.Length <= n ? s : s[^n..];
}

/// <summary>Dostawca przez program CLI usera: rozmowa spłaszczona do jednego promptu, katalog roboczy = katalog sesji.</summary>
public sealed class CliProvider(CliPreset preset, string? model, string workDir, ICliRunner? runner = null, Func<string, string?>? find = null) : IAiProvider
{
    private readonly ICliRunner _runner = runner ?? new ProcessCliRunner();
    public string Name => preset.Name;
    public bool ReadsImages => preset.ReadsImages;
    public CliPreset Preset => preset;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(240);

    public async IAsyncEnumerable<string> StreamAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var exe = (find ?? (x => CliDetect.Find(x)))(preset.Exe)
                  ?? throw new AiException(AiErrorKind.MissingProgram, $"“{preset.Exe}” was not found in PATH. Install it or pick another provider.");
        var prompt = AiWire.Flatten(request);
        var temp = new List<string>();
        var images = new List<string>();
        if (preset.ReadsImages)
            foreach (var img in request.Messages.SelectMany(m => m.Images))
            {
                if (img.Path is { } ip && File.Exists(ip)) { images.Add(ip); continue; }
                var t = Path.Combine(Path.GetTempPath(), "vdr-ai-" + Guid.NewGuid().ToString("N")[..8] + (img.MediaType.Contains("jpeg", StringComparison.OrdinalIgnoreCase) ? ".jpg" : ".png"));
                await File.WriteAllBytesAsync(t, img.Data, ct).ConfigureAwait(false);
                temp.Add(t); images.Add(t);
            }
        var args = CliPresets.Expand(preset, prompt, model, images);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        try
        {
            await using var e = _runner.RunAsync(exe, args, preset.PromptAsArg ? null : prompt, workDir, cts.Token).GetAsyncEnumerator(cts.Token);
            while (true)
            {
                bool more;
                try { more = await e.MoveNextAsync().ConfigureAwait(false); }
                catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new AiException(AiErrorKind.Timeout, "The program did not answer in time.", ex); }
                if (!more) break;
                yield return e.Current;
            }
        }
        finally
        {
            foreach (var t in temp) { try { File.Delete(t); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }
}
