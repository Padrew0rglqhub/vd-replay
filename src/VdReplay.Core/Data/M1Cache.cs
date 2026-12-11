using System.Runtime.InteropServices;
using System.Text.Json;

namespace VdReplay.Core.Data;

/// <summary>Stan cache'u M1 symbolu: które pliki dni (z rozmiarem) są już wbudowane.</summary>
public sealed class CacheState
{
    public int Version { get; set; } = 1;
    public string Symbol { get; set; } = "";
    /// <summary>nazwa dnia (yyyy-MM-dd) → rozmiar pliku ticków przy budowie (zmiana rozmiaru = przebudowa dnia).</summary>
    public Dictionary<string, long> Days { get; set; } = new();
    /// <summary>Czas pierwszej minuty zbudowanej z ticków (epoch s); wcześniejsze minuty pochodzą z legacy M1.</summary>
    public long FirstTickTime { get; set; } = long.MaxValue;
    public bool LegacyDone { get; set; }
}

/// <summary>
/// Format pliku &lt;SYM&gt;_M1.bin: nagłówek 32 B (magic 'VDM1', wersja, rozmiar rekordu, liczba rekordów int64, reszta zera),
/// potem rekordy <see cref="M1Bar"/> (60 B) posortowane po czasie. Plik stanu: &lt;SYM&gt;_M1.state.json.
/// </summary>
public static class M1Cache
{
    private const int Magic = 0x314D4456; // "VDM1"
    private const int Version = 1;
    private const int HeaderSize = 32;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static string BinPath(string dir, string sym) => Path.Combine(dir, sym + "_M1.bin");
    public static string StatePath(string dir, string sym) => Path.Combine(dir, sym + "_M1.state.json");

    public static void Write(string path, ReadOnlySpan<M1Bar> bars)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            Span<byte> h = stackalloc byte[HeaderSize];
            h.Clear();
            BitConverter.TryWriteBytes(h[0..4], Magic);
            BitConverter.TryWriteBytes(h[4..8], Version);
            BitConverter.TryWriteBytes(h[8..12], M1Bar.Size);
            BitConverter.TryWriteBytes(h[12..20], (long)bars.Length);
            fs.Write(h);
            fs.Write(MemoryMarshal.AsBytes(bars));
        }
        File.Move(tmp, path, overwrite: true);
    }

    public readonly record struct Info(long Count, long FirstTime, long LastTime);

    /// <summary>Nagłówek + pierwszy i ostatni rekord, bez wczytywania całości. Brak/uszkodzony plik → null.</summary>
    public static Info? ReadInfo(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> h = stackalloc byte[HeaderSize];
            fs.ReadExactly(h);
            if (BitConverter.ToInt32(h[0..4]) != Magic || BitConverter.ToInt32(h[4..8]) != Version
                || BitConverter.ToInt32(h[8..12]) != M1Bar.Size) return null;
            var n = BitConverter.ToInt64(h[12..20]);
            if (n < 0 || fs.Length != HeaderSize + n * M1Bar.Size) return null;
            if (n == 0) return new Info(0, 0, 0);
            Span<byte> r = stackalloc byte[8];
            fs.Seek(HeaderSize, SeekOrigin.Begin); fs.ReadExactly(r);
            var first = BitConverter.ToInt64(r);
            fs.Seek(HeaderSize + (n - 1) * M1Bar.Size, SeekOrigin.Begin); fs.ReadExactly(r);
            return new Info(n, first, BitConverter.ToInt64(r));
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Dopisuje rekordy na końcu pliku bez wczytywania go do pamięci (nowe dni zawsze są późniejsze od istniejących).
    /// Kolejność: najpierw rekordy, potem licznik w nagłówku — przerwanie w środku zostawia plik nieprawidłowy (=odbudowa), nie błędny.
    /// </summary>
    public static void Append(string path, ReadOnlySpan<M1Bar> bars)
    {
        if (bars.Length == 0) return;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Span<byte> c = stackalloc byte[8];
        fs.Seek(12, SeekOrigin.Begin); fs.ReadExactly(c);
        var n = BitConverter.ToInt64(c);
        fs.Seek(HeaderSize + n * M1Bar.Size, SeekOrigin.Begin);
        fs.Write(MemoryMarshal.AsBytes(bars));
        fs.Flush();
        BitConverter.TryWriteBytes(c, n + bars.Length);
        fs.Seek(12, SeekOrigin.Begin); fs.Write(c);
    }

    /// <summary>Obcina plik do rekordów o czasie &lt; <paramref name="time"/> (binarnie, bez wczytywania całości). Zwraca liczbę zostawionych rekordów.</summary>
    public static long TruncateFrom(string path, long time)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Span<byte> c = stackalloc byte[8];
        fs.Seek(12, SeekOrigin.Begin); fs.ReadExactly(c);
        var n = BitConverter.ToInt64(c);
        long lo = 0, hi = n;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            fs.Seek(HeaderSize + mid * M1Bar.Size, SeekOrigin.Begin); fs.ReadExactly(c);
            if (BitConverter.ToInt64(c) < time) lo = mid + 1; else hi = mid;
        }
        fs.SetLength(HeaderSize + lo * M1Bar.Size);
        BitConverter.TryWriteBytes(c, lo);
        fs.Seek(12, SeekOrigin.Begin); fs.Write(c);
        return lo;
    }

    /// <summary>Czyta rekordy o czasie w [from, to) bez wczytywania całego pliku (wyszukiwanie binarne). Brak/uszkodzony plik → null.</summary>
    public static M1Bar[]? ReadRange(string path, long from, long to)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> h = stackalloc byte[HeaderSize];
            fs.ReadExactly(h);
            if (BitConverter.ToInt32(h[0..4]) != Magic || BitConverter.ToInt32(h[4..8]) != Version
                || BitConverter.ToInt32(h[8..12]) != M1Bar.Size) return null;
            var n = BitConverter.ToInt64(h[12..20]);
            if (n < 0 || fs.Length != HeaderSize + n * M1Bar.Size) return null;
            var r = new byte[8];
            long Lower(long t)
            {
                long lo = 0, hi = n;
                while (lo < hi)
                {
                    var mid = (lo + hi) >>> 1;
                    fs.Seek(HeaderSize + mid * M1Bar.Size, SeekOrigin.Begin); fs.ReadExactly(r);
                    if (BitConverter.ToInt64(r, 0) < t) lo = mid + 1; else hi = mid;
                }
                return lo;
            }
            var a = Lower(from); var b = Lower(to);
            var bars = new M1Bar[Math.Max(0, b - a)];
            fs.Seek(HeaderSize + a * M1Bar.Size, SeekOrigin.Begin);
            fs.ReadExactly(MemoryMarshal.AsBytes(bars.AsSpan()));
            return bars;
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Czyta cały plik jednym odczytem. Brak/uszkodzony plik → null.</summary>
    public static M1Bar[]? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            Span<byte> h = stackalloc byte[HeaderSize];
            fs.ReadExactly(h);
            if (BitConverter.ToInt32(h[0..4]) != Magic || BitConverter.ToInt32(h[4..8]) != Version
                || BitConverter.ToInt32(h[8..12]) != M1Bar.Size) return null;
            var n = BitConverter.ToInt64(h[12..20]);
            if (n < 0 || fs.Length != HeaderSize + n * M1Bar.Size) return null;
            var bars = new M1Bar[n];
            fs.ReadExactly(MemoryMarshal.AsBytes(bars.AsSpan()));
            return bars;
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or UnauthorizedAccessException or OutOfMemoryException)
        {
            return null;
        }
    }

    public static CacheState? ReadState(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var s = JsonSerializer.Deserialize<CacheState>(File.ReadAllText(path));
            return s is { Version: 1 } ? s : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public static void WriteState(string path, CacheState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, Json));
        File.Move(tmp, path, overwrite: true);
    }
}
