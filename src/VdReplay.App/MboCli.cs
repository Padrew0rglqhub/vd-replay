using System.Globalization;
using System.IO;
using System.Text;
using VdReplay.Core.Depth;

namespace VdReplay.App;

/// <summary>
/// <c>VdReplay.App.exe --mbo2depth &lt;plik.csv&gt;[;&lt;plik2.csv&gt;…] &lt;folder wyjściowy&gt; [--symbol MNQ] [--step-ms 100] [--levels 20] [--skip-sec 0]</c>
/// — konwersja MBO Databento do formatu księgi apki (bez okna). Raport: &lt;folder&gt;/mbo2depth-report.txt; kod wyjścia 0 = OK.
/// Folder wyjściowy wskazuje się potem jako „Depth data folder” heatmapy (albo &lt;data&gt;/depth).
/// </summary>
internal static class MboCli
{
    public static int Run(string[] a)
    {
        var inputs = a[1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var outDir = a[2];
        var o = new MboConverter.Options();
        for (var i = 3; i + 1 < a.Length; i++)
        {
            var v = a[i + 1];
            switch (a[i])
            {
                case "--symbol": o.Symbol = v.Trim().ToUpperInvariant(); i++; break;
                case "--step-ms": o.StepMs = int.Parse(v, CultureInfo.InvariantCulture); i++; break;
                case "--levels": o.Levels = int.Parse(v, CultureInfo.InvariantCulture); i++; break;
                case "--skip-sec": o.SkipSeconds = int.Parse(v, CultureInfo.InvariantCulture); i++; break;
            }
        }
        Directory.CreateDirectory(outDir);
        var report = new StringBuilder();
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = Task.Run(() => MboConverter.Convert(inputs, outDir, o)).GetAwaiter().GetResult();   // poza wątkiem UI (Parquet.Net async)
            report.AppendLine(CultureInfo.InvariantCulture, $"OK in {sw.Elapsed.TotalSeconds:0.0} s; symbol {o.Symbol}, step {o.StepMs} ms, levels {o.Levels}, skip {o.SkipSeconds} s");
            foreach (var c in r.Chunks)
                report.AppendLine(CultureInfo.InvariantCulture, $"chunk {Path.GetFileName(c.File)}: {Iso(c.FirstNs)} .. {Iso(c.LastNs)} UTC, records {c.Records}, snapshots {c.Snapshots}, cancels of unknown orders {c.UnknownCancels}");
            foreach (var g in r.Gaps) report.AppendLine(CultureInfo.InvariantCulture, $"gap {Iso(g.From * 1000)} -> {Iso(g.To * 1000)}");
            report.AppendLine(CultureInfo.InvariantCulture, $"rows {r.Rows}, snapshots {r.Snapshots}");
            foreach (var f in r.Files) report.AppendLine("file " + f);
            File.WriteAllText(Path.Combine(outDir, "mbo2depth-report.txt"), report.ToString());
            return 0;
        }
        catch (Exception ex)
        {
            report.AppendLine("FAILED: " + ex.Message);
            File.WriteAllText(Path.Combine(outDir, "mbo2depth-report.txt"), report.ToString());
            CrashLog.Write("mbo2depth", ex);
            return 1;
        }
    }

    private static string Iso(long ns) => DateTime.UnixEpoch.AddTicks(ns / 100).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
}
