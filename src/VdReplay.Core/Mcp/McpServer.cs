using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VdReplay.Core.Mcp;

/// <summary>
/// Serwer MCP w transporcie Streamable HTTP (jeden punkt końcowy, POST z JSON-RPC → odpowiedź application/json; GET → 405, bo serwer nie wysyła
/// własnych powiadomień). Minimalny HTTP/1.1 na <see cref="TcpListener"/> (bez http.sys i bez uprawnień administratora), nasłuch tylko na 127.0.0.1.
/// Dostęp: <c>/mcp/&lt;token&gt;</c> albo <c>/mcp</c> z nagłówkiem <c>Authorization: Bearer &lt;token&gt;</c>. Nagłówki Origin / Host spoza localhost
/// są odrzucane (ochrona przed DNS rebinding ze stron WWW).
/// </summary>
public sealed class McpServer : IDisposable
{
    public const int MaxBody = 1 << 20;
    private readonly McpProtocol _proto;
    private readonly string _token;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _session = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    private int _connections;

    /// <summary>Tworzy serwer; <paramref name="port"/> = 0 → wolny port wybrany przez system (testy).</summary>
    public McpServer(McpProtocol proto, int port, string token)
    {
        _proto = proto;
        _token = token;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _proto.ClientInitialized += n => { ClientName = n; Touch(); };
    }

    public int Port { get; private set; }
    public bool Running { get; private set; }
    public string? ClientName { get; private set; }
    public DateTime? LastRequestUtc { get; private set; }
    public int OpenConnections => Volatile.Read(ref _connections);
    /// <summary>Zmiana stanu (start, klient, żądanie) — z wątku puli.</summary>
    public event Action? StateChanged;
    private void Touch() => StateChanged?.Invoke();

    public static string Url(int port, string token) => $"http://127.0.0.1:{port}/mcp/{token}";
    public string Url() => Url(Port, _token);

    /// <summary>Start nasłuchu; wyjątek <see cref="SocketException"/>, gdy port zajęty.</summary>
    public void Start()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Running = true;
        _ = AcceptLoop();
        Touch();
    }

    public void Dispose()
    {
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        try { _listener.Stop(); } catch (SocketException) { }
        Running = false;
        Touch();
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            _ = Task.Run(() => Serve(c));
        }
    }

    private async Task Serve(TcpClient c)
    {
        Interlocked.Increment(ref _connections);
        try
        {
            using (c)
            {
                c.NoDelay = true;
                var s = c.GetStream();
                var reader = new HttpReader(s);
                while (!_cts.IsCancellationRequested)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    idle.CancelAfter(TimeSpan.FromMinutes(2));
                    var req = await reader.ReadAsync(idle.Token);
                    if (req is null) return;
                    var keep = await Handle(req, s);
                    if (!keep || req.Header("connection")?.Equals("close", StringComparison.OrdinalIgnoreCase) == true) return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidDataException) { }
        finally { Interlocked.Decrement(ref _connections); }
    }

    private async Task<bool> Handle(HttpRequest req, Stream s)
    {
        if (!LocalHeader(req.Header("origin"), allowNull: true) || !LocalHeader(req.Header("host"), allowNull: false))
            return await Reply(s, 403, "Forbidden", Error("Forbidden origin"));
        var path = req.Path.Split('?')[0].TrimEnd('/');
        var auth = req.Header("authorization");
        var okPath = path == "/mcp/" + _token || (path == "/mcp" && auth is not null && Same(auth, "Bearer " + _token));
        if (!okPath)
            return await Reply(s, path.StartsWith("/mcp", StringComparison.Ordinal) ? 401 : 404, path.StartsWith("/mcp", StringComparison.Ordinal) ? "Unauthorized" : "Not Found",
                Error("Wrong or missing token. Copy the current configuration from VD Replay Settings → AI → MCP server."));
        LastRequestUtc = DateTime.UtcNow;
        Touch();
        switch (req.Method)
        {
            case "POST":
                JsonNode? msg;
                try { msg = JsonNode.Parse(req.Body); }
                catch (JsonException) { return await Reply(s, 400, "Bad Request", Rpc(McpProtocol.ParseError, "Parse error")); }
                var res = await _proto.HandleAsync(msg, _cts.Token);
                if (res is null) return await Reply(s, 202, "Accepted", null);
                return await Reply(s, 200, "OK", res.ToJsonString(), session: msg is JsonObject o && o["method"]?.GetValue<string>() == "initialize");
            case "DELETE": return await Reply(s, 200, "OK", null);
            case "GET": return await Reply(s, 405, "Method Not Allowed", null, allow: true);
            case "OPTIONS": return await Reply(s, 204, "No Content", null, allow: true);
            default: return await Reply(s, 405, "Method Not Allowed", null, allow: true);
        }
    }

    private static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>Origin/Host wskazuje na tę maszynę (127.0.0.1, localhost, [::1]).</summary>
    public static bool LocalHeader(string? v, bool allowNull)
    {
        if (v is null) return allowNull;
        if (v == "null") return false;
        var h = v;
        var i = h.IndexOf("://", StringComparison.Ordinal);
        if (i >= 0) h = h[(i + 3)..];
        h = h.Split('/')[0];
        if (h.StartsWith('['))
        {
            var e = h.IndexOf(']');
            h = e > 0 ? h[1..e] : h;
        }
        else if (h.LastIndexOf(':') is var c and > 0) h = h[..c];
        return h is "127.0.0.1" or "localhost" or "::1";
    }

    private static string Error(string msg) => new JsonObject { ["error"] = msg }.ToJsonString();
    private static string Rpc(int code, string msg) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = null, ["error"] = new JsonObject { ["code"] = code, ["message"] = msg } }.ToJsonString();

    private async Task<bool> Reply(Stream s, int code, string reason, string? body, bool session = false, bool allow = false)
    {
        var bytes = body is null ? [] : Encoding.UTF8.GetBytes(body);
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(reason).Append("\r\n");
        if (body is not null) sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        sb.Append("Content-Length: ").Append(bytes.Length).Append("\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        if (session) sb.Append("Mcp-Session-Id: ").Append(_session).Append("\r\n");
        if (allow) sb.Append("Allow: POST, DELETE\r\n");
        var keep = code < 400 || code == 401 || code == 404 || code == 405;
        if (!keep) sb.Append("Connection: close\r\n");
        sb.Append("\r\n");
        await s.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), _cts.Token);
        if (bytes.Length > 0) await s.WriteAsync(bytes, _cts.Token);
        await s.FlushAsync(_cts.Token);
        return keep;
    }
}

/// <summary>Żądanie HTTP: metoda, ścieżka, nagłówki (małe litery), treść UTF-8.</summary>
internal sealed class HttpRequest(string method, string path, Dictionary<string, string> headers, string body)
{
    public string Method { get; } = method;
    public string Path { get; } = path;
    public string Body { get; } = body;
    public string? Header(string name) => headers.TryGetValue(name, out var v) ? v : null;
}

/// <summary>Czytnik HTTP/1.1 z bufora strumienia: nagłówki do pustej linii, treść z Content-Length albo chunked (limit 1 MB).</summary>
internal sealed class HttpReader(Stream s)
{
    private readonly byte[] _buf = new byte[16384];
    private int _start, _end;

    private async Task<bool> Fill(CancellationToken ct)
    {
        if (_start > 0 && _start == _end) { _start = _end = 0; }
        if (_end == _buf.Length)
        {
            if (_start == 0) throw new InvalidDataException("Header too large");
            Buffer.BlockCopy(_buf, _start, _buf, 0, _end - _start); _end -= _start; _start = 0;
        }
        var n = await s.ReadAsync(_buf.AsMemory(_end), ct);
        if (n == 0) return false;
        _end += n;
        return true;
    }

    private async Task<string?> Line(CancellationToken ct)
    {
        var sb = new StringBuilder();
        while (true)
        {
            for (var i = _start; i < _end; i++)
            {
                if (_buf[i] != (byte)'\n') continue;
                sb.Append(Encoding.ASCII.GetString(_buf, _start, i - _start));
                _start = i + 1;
                if (sb.Length > 8192) throw new InvalidDataException("Line too long");
                return sb.ToString().TrimEnd('\r');
            }
            sb.Append(Encoding.ASCII.GetString(_buf, _start, _end - _start));
            _start = _end;
            if (sb.Length > 8192) throw new InvalidDataException("Line too long");
            if (!await Fill(ct)) return sb.Length == 0 ? null : sb.ToString();
        }
    }

    private async Task Bytes(MemoryStream into, int count, CancellationToken ct)
    {
        while (count > 0)
        {
            if (_start == _end && !await Fill(ct)) throw new IOException("Connection closed");
            var n = Math.Min(count, _end - _start);
            into.Write(_buf, _start, n); _start += n; count -= n;
        }
    }

    public async Task<HttpRequest?> ReadAsync(CancellationToken ct)
    {
        string? first;
        do { first = await Line(ct); if (first is null) return null; } while (first.Length == 0);
        var parts = first.Split(' ');
        if (parts.Length < 3) throw new InvalidDataException("Bad request line");
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var count = 0; ; count++)
        {
            var l = await Line(ct) ?? throw new IOException("Connection closed");
            if (l.Length == 0) break;
            if (count > 100) throw new InvalidDataException("Too many headers");
            var c = l.IndexOf(':');
            if (c > 0) headers[l[..c].Trim().ToLowerInvariant()] = l[(c + 1)..].Trim();
        }
        using var body = new MemoryStream();
        if (headers.TryGetValue("transfer-encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            while (true)
            {
                var sz = (await Line(ct) ?? throw new IOException("Connection closed")).Split(';')[0].Trim();
                var n = int.Parse(sz, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
                if (n == 0) { while ((await Line(ct))?.Length > 0) { } break; }
                if (body.Length + n > McpServer.MaxBody) throw new InvalidDataException("Body too large");
                await Bytes(body, n, ct);
                await Line(ct);
            }
        }
        else if (headers.TryGetValue("content-length", out var cl) && int.TryParse(cl, out var len) && len > 0)
        {
            if (len > McpServer.MaxBody) throw new InvalidDataException("Body too large");
            await Bytes(body, len, ct);
        }
        return new HttpRequest(parts[0].ToUpperInvariant(), parts[1], headers, Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length));
    }
}
