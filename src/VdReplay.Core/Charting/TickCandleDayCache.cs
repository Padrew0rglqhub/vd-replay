using System.Runtime.InteropServices;

using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Charting;

/// <summary>
/// Pamięć podręczna gotowych dni świec V/T: klucz (instrument, dzień handlowy, tryb RTH/ETH, interwał). W pamięci z limitem liczby świec (LRU),
/// opcjonalnie także na dysku (jeden mały plik na dzień, z wersją formatu i odciskiem plików ticków — zmiana archiwum unieważnia wpis).
/// Wątkowo bezpieczna; budowa dnia odbywa się poza zamkiem.
/// </summary>
public sealed class TickCandleDayCache(string? diskDir = null, int maxCandles = 400_000, long maxLevels = 3_000_000)
{
    /// <summary>Wersja formatu pliku i reguł budowy świec — podbić przy każdej zmianie <see cref="TickCandleBuilder"/>, która zmienia wynik.</summary>
    public const int FormatVersion = 2;
    private const uint Magic = 0x31435456;   // "VTC1" (wersję formatu niesie osobne pole)

    private readonly object _lock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, TickCandleDay Day)>> _map = [];
    private readonly LinkedList<(string Key, TickCandleDay Day)> _lru = new();
    private long _held, _heldLevels;

    public int MemoryHits, DiskHits, Misses;
    public int Entries { get { lock (_lock) return _map.Count; } }
    public long HeldCandles { get { lock (_lock) return _held; } }
    public long HeldLevels { get { lock (_lock) return _heldLevels; } }

    /// <summary>Limit miejsca na dysku: po przekroczeniu najstarsze (wg ostatniego zapisu) pliki są kasowane aż do ~80% limitu. Sprawdzane raz na uruchomienie.</summary>
    public long MaxDiskBytes { get; set; } = 400L * 1024 * 1024;
    private int _trimmed;

    /// <summary>Przycina folder na dysku do limitu <see cref="MaxDiskBytes"/> (najstarsze pliki najpierw). Zwraca liczbę skasowanych plików.</summary>
    public int TrimDisk()
    {
        if (diskDir is null || !Directory.Exists(diskDir)) return 0;
        try
        {
            var files = new DirectoryInfo(diskDir).EnumerateFiles("*.vtc", SearchOption.AllDirectories).OrderBy(f => f.LastWriteTimeUtc).ToList();
            var total = files.Sum(f => f.Length);
            if (total <= MaxDiskBytes) return 0;
            var n = 0;
            foreach (var f in files)
            {
                if (total <= MaxDiskBytes * 8 / 10) break;
                try { total -= f.Length; f.Delete(); n++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return n;
        }
        catch (IOException) { return 0; }
    }

    private static string KeyOf(string symbol, SessionMode mode, ChartInterval iv, long day) => $"{symbol}|{mode}|{iv.Label}|{day}";

    /// <summary>Dzień z pamięci lub z dysku; null = brak (trzeba zbudować). <paramref name="stamp"/> = odcisk źródła (0 = pomiń dysk).</summary>
    public TickCandleDay? TryGet(string symbol, SessionMode mode, ChartInterval iv, long day, long stamp)
    {
        var key = KeyOf(symbol, mode, iv, day);
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node); _lru.AddFirst(node); MemoryHits++;
                return node.Value.Day;
            }
        }
        if (diskDir is not null && stamp != 0)
        {
            var d = ReadDisk(DiskPath(symbol, mode, iv, day), day, stamp);
            if (d is not null) { Put(key, d); lock (_lock) DiskHits++; return d; }
        }
        return null;
    }

    /// <summary>Zapamiętuje zbudowany dzień (pamięć + dysk, jeśli jest odcisk).</summary>
    public void Store(string symbol, SessionMode mode, ChartInterval iv, long day, long stamp, TickCandleDay d)
    {
        Put(KeyOf(symbol, mode, iv, day), d);
        lock (_lock) Misses++;
        if (diskDir is not null && stamp != 0)
        {
            if (Interlocked.Exchange(ref _trimmed, 1) == 0) TrimDisk();
            try { WriteDisk(DiskPath(symbol, mode, iv, day), d, stamp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public void Clear() { lock (_lock) { _map.Clear(); _lru.Clear(); _held = 0; _heldLevels = 0; } }

    private void Put(string key, TickCandleDay d)
    {
        lock (_lock)
        {
            if (_map.Remove(key, out var old)) { _lru.Remove(old); _held -= old.Value.Day.Count; _heldLevels -= old.Value.Day.LevelCount; }
            _map[key] = _lru.AddFirst((key, d)); _held += d.Count; _heldLevels += d.LevelCount;
            while ((_held > maxCandles || _heldLevels > maxLevels) && _lru.Count > 1)
            {
                var last = _lru.Last!; _lru.RemoveLast(); _map.Remove(last.Value.Key); _held -= last.Value.Day.Count; _heldLevels -= last.Value.Day.LevelCount;
            }
        }
    }

    private string DiskPath(string symbol, SessionMode mode, ChartInterval iv, long day) =>
        Path.Combine(diskDir!, symbol, $"{mode}_{iv.Label}", VtDay.DateOf(day).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".vtc");

    /// <summary>Order flow świec w zwartej postaci: na świecę sumy i liczba poziomów, potem poziomy (indeks ceny jako różnica do poprzedniego) — liczby jako warianty o zmiennej długości.</summary>
    private static byte[] EncodeFlow(FootprintBar[] bars)
    {
        var ms = new MemoryStream(bars.Length * 700);
        void V(long x) { var u = (ulong)((x << 1) ^ (x >> 63)); while (u >= 0x80) { ms.WriteByte((byte)(u | 0x80)); u >>= 7; } ms.WriteByte((byte)u); }
        foreach (var b in bars)
        {
            V(b.Volume); V(b.Buy); V(b.Sell); V(b.Trades); V(b.BuyTrades); V(b.SellTrades); V(b.DMax); V(b.DMin); V(b.Levels.Length);
            var prev = 0;
            foreach (var l in b.Levels)
            {
                V(l.Idx - prev); prev = l.Idx;
                V(l.Volume); V(l.Buy); V(l.Sell); V(l.Trades); V(l.BuyTrades); V(l.SellTrades); V(l.MaxOne);
            }
        }
        return ms.ToArray();
    }

    private static FootprintBar[]? DecodeFlow(byte[] blob, Candle[] items)
    {
        var pos = 0;
        long V()
        {
            ulong u = 0; var sh = 0;
            while (true)
            {
                if (pos >= blob.Length || sh > 63) throw new EndOfStreamException();
                var x = blob[pos++]; u |= (ulong)(x & 0x7F) << sh; sh += 7;
                if (x < 0x80) break;
            }
            return (long)(u >> 1) ^ -(long)(u & 1);
        }
        try
        {
            var bars = new FootprintBar[items.Length];
            for (var i = 0; i < bars.Length; i++)
            {
                var b = new FootprintBar { Time = items[i].Time, Volume = (int)V(), Buy = (int)V(), Sell = (int)V(), Trades = (int)V(), BuyTrades = (int)V(), SellTrades = (int)V(), DMax = (int)V(), DMin = (int)V() };
                var cnt = (int)V();
                if (cnt < 0 || cnt > blob.Length) return null;
                var lv = new FpLevel[cnt]; var prev = 0;
                for (var k = 0; k < cnt; k++)
                {
                    prev += (int)V();
                    lv[k] = new FpLevel { Idx = prev, Volume = (int)V(), Buy = (int)V(), Sell = (int)V(), Trades = (int)V(), BuyTrades = (int)V(), SellTrades = (int)V(), MaxOne = (int)V() };
                }
                b.Levels = lv; bars[i] = b;
            }
            return pos == blob.Length ? bars : null;
        }
        catch (EndOfStreamException) { return null; }
    }

    private static void WriteDisk(string path, TickCandleDay d, long stamp)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        using (var w = new BinaryWriter(fs))
        {
            w.Write(Magic); w.Write(FormatVersion); w.Write(d.DayKey); w.Write(stamp); w.Write(d.Count);
            w.Write(MemoryMarshal.AsBytes(d.Items.AsSpan()));
            w.Write(MemoryMarshal.AsBytes(d.OpenUs.AsSpan()));
            w.Write(MemoryMarshal.AsBytes(d.CloseUs.AsSpan()));
            var blob = EncodeFlow(d.Bars);
            w.Write(blob.Length); w.Write(blob);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static TickCandleDay? ReadDisk(string path, long day, long stamp)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var r = new BinaryReader(fs);
            if (r.ReadUInt32() != Magic || r.ReadInt32() != FormatVersion || r.ReadInt64() != day || r.ReadInt64() != stamp) return null;
            var n = r.ReadInt32();
            if (n < 0 || fs.Length < 32) return null;
            var candleBytes = (long)n * (System.Runtime.CompilerServices.Unsafe.SizeOf<Candle>() + 16);
            if (fs.Length < 32 + candleBytes) return null;
            var items = new Candle[n]; var o = new long[n]; var c = new long[n];
            fs.ReadExactly(MemoryMarshal.AsBytes(items.AsSpan()));
            fs.ReadExactly(MemoryMarshal.AsBytes(o.AsSpan()));
            fs.ReadExactly(MemoryMarshal.AsBytes(c.AsSpan()));
            var len = r.ReadInt32();
            if (len < 0 || fs.Length != 32 + candleBytes + len) return null;
            var blob = new byte[len];
            fs.ReadExactly(blob);
            var bars = DecodeFlow(blob, items);
            return bars is null ? null : new TickCandleDay(day, items, o, c, bars);
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or UnauthorizedAccessException) { return null; }
    }
}
