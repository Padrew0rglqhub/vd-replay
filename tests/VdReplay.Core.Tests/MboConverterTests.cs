using VdReplay.Core.Depth;

namespace VdReplay.Core.Tests;

/// <summary>Konwerter MBO → migawki (e7d część C): składanie księgi z A/C/M/R, migawki na siatce czasu, kawałki z luką, wycinek prawdziwego pliku Databento.</summary>
public class MboConverterTests
{
    private const long T0 = 1_787_063_400L * 1_000_000_000L;   // 2026-08-18 14:30:00 UTC (ns)
    private const string Head = "ts_recv,ts_event,rtype,publisher_id,instrument_id,action,side,price,size,channel_id,order_id,flags,ts_in_delta,sequence";
    private static string Ev(double sec, char act, char side, double px, int size, ulong id) =>
        $"0,{T0 + (long)(sec * 1e9)},160,1,42004800,{act},{side},{(long)Math.Round(px * 1e9)},{size},8,{id},128,0,0";
    private static long Us(double sec) => (T0 + (long)(sec * 1e9)) / 1000;

    [Fact]
    public void Ksiega_z_akcji_A_C_M_R_migawki_co_100ms_i_luka_miedzy_kawalkami()
    {
        var dir = DepthTests.TempDir();
        var a = Path.Combine(dir, "a.csv"); var b = Path.Combine(dir, "b.csv");
        File.WriteAllLines(a,
        [
            Head,
            Ev(0.05, 'A', 'B', 100, 5, 1), Ev(0.06, 'A', 'A', 100.25, 3, 2), Ev(0.15, 'A', 'B', 100, 2, 3),
            Ev(0.25, 'C', 'B', 100, 2, 1),                 // częściowe anulowanie: 5 → 3
            Ev(0.27, 'T', 'A', 100.25, 1, 0), Ev(0.27, 'F', 'A', 100.25, 1, 2),   // handel nie zmienia księgi
            Ev(0.28, 'C', 'B', 99, 4, 99),                 // nieznane zlecenie
            Ev(0.35, 'M', 'A', 100.5, 4, 2),               // zmiana ceny i ilości
            Ev(0.45, 'C', 'B', 100, 3, 1),                 // całe: zostaje zlecenie 3
            Ev(0.55, 'M', 'A', 101, 7, 50),                // M nieznanego = dodanie
            Ev(0.65, 'A', 'B', 99.75, 1, 4),
        ]);
        File.WriteAllLines(b, [Head, Ev(10.0, 'R', 'N', 0, 0, 0), Ev(10.01, 'A', 'B', 98, 9, 7), Ev(10.02, 'A', 'A', 98.5, 1, 8), Ev(10.35, 'A', 'B', 97, 1, 9)]);
        var outDir = Path.Combine(dir, "out");
        var r = MboConverter.Convert([b, a], outDir, new MboConverter.Options { Symbol = "MNQ", StepMs = 100, Levels = 20 });   // kolejność plików dowolna
        Assert.Equal(["a.csv", "b.csv"], r.Chunks.Select(c => Path.GetFileName(c.File)));
        Assert.Equal(1, r.Chunks[0].UnknownCancels);
        Assert.Single(r.Gaps);
        Assert.Single(r.Files);
        Assert.True(File.Exists(Path.Combine(outDir, "MNQ", "2026-08-18-gaps.txt")));

        var day = new DepthStore([outDir]).Load("MNQ", new DateOnly(2026, 8, 18))!;
        Assert.Equal(Us(0.1), day.FirstUs);   // pierwsza granica po pierwszym zdarzeniu
        var s = day.At(Us(0.1))!;
        Assert.Equal((100, 5, 1), (s.Bids[0].Price, s.Bids[0].Size, s.Bids[0].Orders));
        Assert.Equal((100.25, 3), (s.Asks[0].Price, s.Asks[0].Size));
        Assert.Equal((7, 2), (day.At(Us(0.2))!.Bids[0].Size, day.At(Us(0.2))!.Bids[0].Orders));
        Assert.Equal(5, day.At(Us(0.3))!.Bids[0].Size);
        Assert.Equal(3, day.At(Us(0.3))!.Asks[0].Size);              // T/F bez zmian
        Assert.Equal((100.5, 4), (day.At(Us(0.4))!.Asks[0].Price, day.At(Us(0.4))!.Asks[0].Size));
        Assert.Equal((2, 1), (day.At(Us(0.5))!.Bids[0].Size, day.At(Us(0.5))!.Bids[0].Orders));
        Assert.Equal([100.5, 101], day.At(Us(0.6))!.Asks.Select(x => x.Price));
        Assert.Equal([100, 99.75], day.At(Us(0.75))!.Bids.Select(x => x.Price));

        Assert.Null(day.At(Us(5)));                                   // przerwa między kawałkami = luka
        var c2 = day.At(Us(10.1))!;
        Assert.Equal([98.0], c2.Bids.Select(x => x.Price));           // księga od nowa (R)
        Assert.Equal([98.0, 97], day.At(Us(10.4))!.Bids.Select(x => x.Price));
    }

    [Fact]
    public void Wycinek_prawdziwego_MBO_18_08_jesli_jest()
    {
        var src = "C:/vdreplay-test-data/mbo/MNQ-2026-08-18-A.csv";
        if (!File.Exists(src)) return;
        var dir = DepthTests.TempDir();
        var cut = Path.Combine(dir, "slice.csv");
        File.WriteAllLines(cut, File.ReadLines(src).Take(30_001));   // strumieniowo: nagłówek + 30 tys. rekordów (~kilkanaście s rynku)
        var r = MboConverter.Convert([cut], Path.Combine(dir, "out"), new MboConverter.Options { StepMs = 100, Levels = 20 });
        Assert.True(r.Snapshots > 50, "migawek: " + r.Snapshots);
        var day = new DepthStore([Path.Combine(dir, "out")]).Load("MNQ", new DateOnly(2026, 8, 18))!;
        var last = day.Book(day.Count - 1, day.LastUs);
        Assert.True(last.Bids.Length > 0 && last.Asks.Length > 0);
        Assert.True(last.BestBid < last.BestAsk, $"bid {last.BestBid} < ask {last.BestAsk}");
        Assert.InRange(last.BestBid!.Value, 29500, 29800);
    }
}
