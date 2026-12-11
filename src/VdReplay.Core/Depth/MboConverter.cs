using System.Globalization;
using Parquet;
using Parquet.Schema;

namespace VdReplay.Core.Depth;

/// <summary>
/// Konwerter MBO (Databento CSV, zlecenie po zleceniu) → migawki księgi w formacie apki (docs/DEPTH-FORMAT.md).
/// Księga składana z akcji A (dodanie), C (anulowanie — także częściowe), M (zmiana ceny/ilości; nieznane zlecenie = dodanie), R (wyczyszczenie);
/// T / F / N nie zmieniają księgi (zmiany po wykonaniu przychodzą jako C/M). Migawka co <see cref="Options.StepMs"/> na granicach siatki czasu
/// (stan sprzed pierwszego zdarzenia po granicy), top <see cref="Options.Levels"/> poziomów na stronę. CSV czytany strumieniowo, parquet pisany
/// grupami wierszy — pamięć nie rośnie z wielkością pliku. Kilka plików wejściowych = kawałki układane po czasie; przerwa między nimi to luka
/// (plik YYYY-MM-DD-gaps.txt) i czysta księga na starcie kolejnego kawałka.
/// Ograniczenie: plik bez migawki startowej (akcje R + A na początku) zna tylko zlecenia złożone lub zmienione w jego czasie — księga „dorasta”.
/// </summary>
public static class MboConverter
{
    public sealed class Options
    {
        public string Symbol { get; set; } = "MNQ";
        public int StepMs { get; set; } = 100;
        public int Levels { get; set; } = 20;
        /// <summary>Pomiń migawki z pierwszych N sekund każdego kawałka (rozgrzewka księgi bez migawki startowej).</summary>
        public int SkipSeconds { get; set; }
        public int RowGroupRows { get; set; } = 500_000;
    }

    public sealed record Chunk(string File, long FirstNs, long LastNs, long Records, long Snapshots, int UnknownCancels);
    public sealed record Result(List<Chunk> Chunks, List<string> Files, long Rows, long Snapshots, List<(long From, long To)> Gaps);

    private sealed class Order { public bool Ask; public long Px; public long Size; }

    /// <summary>Czas pierwszego rekordu pliku (ns) — do ułożenia kawałków.</summary>
    public static long FirstTs(string csv)
    {
        using var r = new StreamReader(csv);
        var cols = Header(r.ReadLine());
        var line = r.ReadLine();
        return line is null ? long.MaxValue : long.Parse(line.Split(',')[cols.Ts], CultureInfo.InvariantCulture);
    }

    private readonly record struct Cols(int Ts, int Action, int Side, int Price, int Size, int Id, int Instr);

    private static Cols Header(string? header)
    {
        var h = (header ?? "").Split(',').Select(s => s.Trim()).ToList();
        int I(string n, bool req = true) { var i = h.IndexOf(n); return i >= 0 || !req ? i : throw new InvalidDataException($"MBO CSV: missing column '{n}'"); }
        return new Cols(I("ts_event"), I("action"), I("side"), I("price"), I("size"), I("order_id"), I("instrument_id", false));
    }

    public static Result Convert(IReadOnlyList<string> inputs, string outRoot, Options? o = null)
    {
        o ??= new Options();
        var step = Math.Max(1, o.StepMs) * 1_000_000L;
        var chunks = new List<Chunk>();
        var files = new List<string>();
        var gaps = new List<(long, long)>();
        long rowsTotal = 0, snapsTotal = 0;
        DayWriter? w = null;
        long prevLast = long.MinValue;
        try
        {
            foreach (var f in inputs.OrderBy(FirstTs))
            {
                var orders = new Dictionary<ulong, Order>();
                var bids = new SortedDictionary<long, (long Size, int N)>(Comparer<long>.Create((a, b) => b.CompareTo(a)));
                var asks = new SortedDictionary<long, (long Size, int N)>();
                long first = long.MinValue, last = 0, recs = 0, snaps = 0; var unknown = 0;
                long next = 0; int instr = -1;
                using var r = new StreamReader(f, System.Text.Encoding.UTF8, false, 1 << 16);
                var c = Header(r.ReadLine());
                var parts = new string[16];
                string? line;
                while ((line = r.ReadLine()) is not null)
                {
                    if (line.Length == 0) continue;
                    var n = SplitInto(line, parts);
                    var ts = long.Parse(parts[c.Ts], CultureInfo.InvariantCulture);
                    if (c.Instr >= 0 && c.Instr < n)
                    {
                        var ii = int.Parse(parts[c.Instr], CultureInfo.InvariantCulture);
                        if (instr < 0) instr = ii; else if (ii != instr) continue;
                    }
                    if (first == long.MinValue)
                    {
                        first = ts; next = (ts / step + 1) * step;
                        if (prevLast != long.MinValue && ts > prevLast) gaps.Add((prevLast / 1000, ts / 1000));
                    }
                    // migawki na granicach siatki, które minęły przed tym zdarzeniem
                    while (ts >= next)
                    {
                        if (next >= first + o.SkipSeconds * 1_000_000_000L)
                        {
                            w = Writer(w, outRoot, o, next, files, gaps);
                            rowsTotal += w.Snapshot(next, bids, asks, o.Levels); snaps++;
                        }
                        next += step;
                    }
                    last = ts; recs++;
                    var act = parts[c.Action];
                    if (act.Length == 0) continue;
                    switch (act[0])
                    {
                        case 'R': orders.Clear(); bids.Clear(); asks.Clear(); break;
                        case 'A':
                        case 'M':
                            {
                                var sd = parts[c.Side];
                                if (sd.Length == 0 || sd[0] is not ('A' or 'B')) break;
                                var id = ulong.Parse(parts[c.Id], CultureInfo.InvariantCulture);
                                var px = long.Parse(parts[c.Price], CultureInfo.InvariantCulture);
                                var size = long.Parse(parts[c.Size], CultureInfo.InvariantCulture);
                                if (orders.TryGetValue(id, out var old)) Remove(old, old.Size, bids, asks);
                                var od = new Order { Ask = sd[0] == 'A', Px = px, Size = size };
                                orders[id] = od;
                                if (size > 0) AddLvl(od.Ask ? asks : bids, px, size, 1);
                                else orders.Remove(id);
                                break;
                            }
                        case 'C':
                            {
                                var id = ulong.Parse(parts[c.Id], CultureInfo.InvariantCulture);
                                if (!orders.TryGetValue(id, out var od)) { unknown++; break; }
                                var size = long.Parse(parts[c.Size], CultureInfo.InvariantCulture);
                                var cut = size <= 0 || size >= od.Size ? od.Size : size;
                                Remove(od, cut, bids, asks);
                                od.Size -= cut;
                                if (od.Size <= 0) orders.Remove(id);
                                break;
                            }
                    }
                }
                if (first != long.MinValue)
                {
                    // ostatnia migawka kawałka: stan po ostatnim zdarzeniu, na najbliższej granicy; ważna jeden krok (dalej luka do następnego kawałka)
                    if (next >= first + o.SkipSeconds * 1_000_000_000L)
                    {
                        w = Writer(w, outRoot, o, next, files, gaps);
                        rowsTotal += w.Snapshot(next, bids, asks, o.Levels); snaps++;
                    }
                    chunks.Add(new Chunk(f, first, last, recs, snaps, unknown));
                    snapsTotal += snaps;
                    prevLast = next + step;
                }
            }
        }
        finally { w?.Dispose(); }
        return new Result(chunks, files, rowsTotal, snapsTotal, gaps);
    }

    private static void AddLvl(SortedDictionary<long, (long Size, int N)> book, long px, long size, int n)
    {
        book.TryGetValue(px, out var l);
        l = (l.Size + size, l.N + n);
        if (l.Size <= 0 || l.N <= 0) book.Remove(px); else book[px] = l;
    }

    private static void Remove(Order od, long size, SortedDictionary<long, (long, int)> bids, SortedDictionary<long, (long, int)> asks) =>
        AddLvl(od.Ask ? asks : bids, od.Px, -size, size >= od.Size ? -1 : 0);

    private static int SplitInto(string line, string[] parts)
    {
        int n = 0, s = 0;
        for (var i = 0; i <= line.Length && n < parts.Length; i++)
            if (i == line.Length || line[i] == ',') { parts[n++] = line[s..i]; s = i + 1; }
        for (var k = n; k < parts.Length; k++) parts[k] = "";
        return n;
    }

    private static DayWriter Writer(DayWriter? w, string outRoot, Options o, long tsNs, List<string> files, List<(long, long)> gaps)
    {
        var day = DepthStore.UtcDay(tsNs / 1000);
        if (w is not null && w.Day == day) return w;
        w?.Dispose();
        var path = Path.Combine(outRoot, o.Symbol, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".parquet");
        files.Add(path);
        return new DayWriter(path, day, o.RowGroupRows, gaps);
    }

    /// <summary>Plik dnia pisany grupami wierszy (kolumny jak nagrywarka: ts, strona, cena, rozmiar, zlecen).</summary>
    private sealed class DayWriter : IDisposable
    {
        private static readonly DateTimeDataField FT = new("ts", DateTimeFormat.Timestamp, isAdjustedToUTC: false, unit: DateTimeTimeUnit.Nanos, isNullable: false);
        private static readonly DataField<string> FS = new("strona");
        private static readonly DataField<float> FP = new("cena");
        private static readonly DataField<int> FZ = new("rozmiar");
        private static readonly DataField<short> FO = new("zlecen");
        private readonly FileStream _fs;
        private readonly ParquetWriter _w;
        private readonly int _groupRows;
        private readonly string _path;
        private readonly List<(long, long)> _gaps;
        private readonly List<DateTime> _t = []; private readonly List<string> _s = []; private readonly List<float> _p = []; private readonly List<int> _z = []; private readonly List<short> _o = [];
        public DateOnly Day { get; }

        public DayWriter(string path, DateOnly day, int groupRows, List<(long, long)> gaps)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            _path = path; Day = day; _groupRows = Math.Max(1000, groupRows); _gaps = gaps;
            _fs = File.Create(path);
            _w = ParquetWriter.CreateAsync(new ParquetSchema(FT, FS, FP, FZ, FO), _fs).GetAwaiter().GetResult();
        }

        public int Snapshot(long tsNs, SortedDictionary<long, (long Size, int N)> bids, SortedDictionary<long, (long Size, int N)> asks, int levels)
        {
            var t = DateTime.UnixEpoch.AddTicks(tsNs / 100);
            var rows = 0;
            void Side(SortedDictionary<long, (long Size, int N)> b, string side)
            {
                var k = 0;
                foreach (var (px, l) in b)
                {
                    if (k++ >= levels) break;
                    _t.Add(t); _s.Add(side); _p.Add((float)(px / 1e9)); _z.Add((int)Math.Min(int.MaxValue, l.Size)); _o.Add((short)Math.Min(short.MaxValue, l.N));
                    rows++;
                }
            }
            Side(bids, "B"); Side(asks, "A");
            if (_t.Count >= _groupRows) Flush();
            return rows;
        }

        private void Flush()
        {
            if (_t.Count == 0) return;
            using var g = _w.CreateRowGroup();
            g.WriteAsync<DateTime>(FT, _t.ToArray().AsMemory()).GetAwaiter().GetResult();
            g.WriteAsync(FS, _s.ToArray()).GetAwaiter().GetResult();
            g.WriteAsync<float>(FP, _p.ToArray().AsMemory()).GetAwaiter().GetResult();
            g.WriteAsync<int>(FZ, _z.ToArray().AsMemory()).GetAwaiter().GetResult();
            g.WriteAsync<short>(FO, _o.ToArray().AsMemory()).GetAwaiter().GetResult();
            _t.Clear(); _s.Clear(); _p.Clear(); _z.Clear(); _o.Clear();
        }

        public void Dispose()
        {
            Flush();
            _w.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _fs.Dispose();
            // luki dnia (przerwy między kawałkami MBO)
            var mine = _gaps.Where(g => DepthStore.UtcDay(g.Item1) == Day || DepthStore.UtcDay(g.Item2) == Day).ToList();
            if (mine.Count > 0)
            {
                static string Iso(long us) => DateTime.UnixEpoch.AddTicks(us * 10).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'+00:00'", CultureInfo.InvariantCulture);
                File.WriteAllLines(Path.Combine(Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path) + "-gaps.txt"),
                    ["# przerwy między kawałkami MBO (UTC)", .. mine.Select(g => $"{Iso(g.Item1)} -> {Iso(g.Item2)}")]);
            }
        }
    }
}
