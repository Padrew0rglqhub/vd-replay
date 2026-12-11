using Parquet;
using Parquet.Schema;

namespace VdReplay.Core.Data;

/// <summary>
/// Zapis pliku ticków dnia w formacie apki (ten sam, który czyta <see cref="ParquetReaders.ReadTicks"/>):
/// <c>czas</c> timestamp[µs, UTC], <c>cena</c> double, <c>wolumen</c> int64, <c>agresor</c> tekst K/S/null; przy kwotowaniach dodatkowo <c>bid</c>, <c>ask</c>.
/// Zapis do pliku tymczasowego i podmiana — przerwany zapis nie zostawia połówki pliku.
/// </summary>
public static class TickWriter
{
    private static readonly DateTimeDataField FT = new("czas", DateTimeFormat.Timestamp, isAdjustedToUTC: true, unit: DateTimeTimeUnit.Micros, isNullable: true);
    private static readonly DataField<double?> FP = new("cena");
    private static readonly DataField<long?> FV = new("wolumen");
    private static readonly DataField<string?> FA = new("agresor");
    private static readonly DataField<double?> FB = new("bid");
    private static readonly DataField<double?> FK = new("ask");
    private const int GroupRows = 1_000_000;

    /// <summary>Zapisuje ticki [from, to) do <paramref name="path"/>. <paramref name="bid"/>/<paramref name="ask"/> opcjonalne (kwotowania).</summary>
    public static void WriteDay(string path, long[] timeUs, double[] price, long[] volume, byte[] aggressor, int from, int to, double[]? bid = null, double[]? ask = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var quotes = bid is not null && ask is not null;
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        {
            var schema = quotes ? new ParquetSchema(FT, FP, FV, FA, FB, FK) : new ParquetSchema(FT, FP, FV, FA);
            var w = ParquetWriter.CreateAsync(schema, fs).GetAwaiter().GetResult();
            try
            {
                for (var a = from; a < to; a += GroupRows)
                {
                    var n = Math.Min(GroupRows, to - a);
                    var t = new DateTime?[n]; var p = new double?[n]; var v = new long?[n]; var g = new string?[n];
                    for (var i = 0; i < n; i++)
                    {
                        t[i] = DateTime.UnixEpoch.AddTicks(timeUs[a + i] * 10);
                        p[i] = price[a + i]; v[i] = volume[a + i];
                        g[i] = aggressor[a + i] switch { TickDay.AggrBuy => "K", TickDay.AggrSell => "S", _ => null };
                    }
                    using var rg = w.CreateRowGroup();
                    rg.WriteAsync<DateTime>(FT, t.AsMemory()).GetAwaiter().GetResult();
                    rg.WriteAsync<double>(FP, p.AsMemory()).GetAwaiter().GetResult();
                    rg.WriteAsync<long>(FV, v.AsMemory()).GetAwaiter().GetResult();
                    rg.WriteAsync(FA, g).GetAwaiter().GetResult();
                    if (quotes)
                    {
                        var b = new double?[n]; var k = new double?[n];
                        for (var i = 0; i < n; i++) { b[i] = bid![a + i]; k[i] = ask![a + i]; }
                        rg.WriteAsync<double>(FB, b.AsMemory()).GetAwaiter().GetResult();
                        rg.WriteAsync<double>(FK, k.AsMemory()).GetAwaiter().GetResult();
                    }
                }
                if (to <= from)
                {
                    using var rg = w.CreateRowGroup();
                    rg.WriteAsync<DateTime>(FT, Array.Empty<DateTime?>().AsMemory()).GetAwaiter().GetResult();
                    rg.WriteAsync<double>(FP, Array.Empty<double?>().AsMemory()).GetAwaiter().GetResult();
                    rg.WriteAsync<long>(FV, Array.Empty<long?>().AsMemory()).GetAwaiter().GetResult();
                    rg.WriteAsync(FA, Array.Empty<string?>()).GetAwaiter().GetResult();
                    if (quotes)
                    {
                        rg.WriteAsync<double>(FB, Array.Empty<double?>().AsMemory()).GetAwaiter().GetResult();
                        rg.WriteAsync<double>(FK, Array.Empty<double?>().AsMemory()).GetAwaiter().GetResult();
                    }
                }
            }
            finally { w.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Nazwa pliku dnia (doba UTC) dla czasu w µs.</summary>
    public static string DayName(long timeUs) => DateTime.UnixEpoch.AddTicks(timeUs * 10).ToString("yyyy-MM-dd");
}
