using System.IO;
using System.Text;

namespace VdReplay.App;

/// <summary>Zapis nieobsłużonych wyjątków do &lt;dane&gt;/Logs/crash-RRRR-MM-DD.txt.</summary>
public static class CrashLog
{
    private static readonly object Gate = new();
    private static string _dir = "";

    public static void Init(string dataDir) => _dir = Path.Combine(dataDir, "Logs");

    /// <summary>Krótka linia diagnostyczna (czasy startu, budowy cache) do &lt;dane&gt;/Logs/perf.log.</summary>
    public static void Info(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(_dir);
                File.AppendAllText(Path.Combine(_dir, "perf.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
        }
        catch { /* diagnostyka nie może przeszkadzać */ }
    }

    public static string? Write(string source, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(_dir);
                var path = Path.Combine(_dir, $"crash-{DateTime.Now:yyyy-MM-dd}.txt");
                var sb = new StringBuilder()
                    .AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}")
                    .AppendLine(ex?.ToString() ?? "(brak wyjątku)")
                    .AppendLine();
                File.AppendAllText(path, sb.ToString());
                return path;
            }
        }
        catch
        {
            return null; // logowanie awarii nie może samo wywrócić aplikacji
        }
    }
}
