using VdReplay.Core.Charting;

namespace VdReplay.Core.Data;

/// <summary>Wczytanie pliku ticków dnia (ta sama czystka co w cache M1: rozdzielenie kontraktów ES, sortowanie). Wczytania są szeregowane w całym procesie — pilnuje RAM.</summary>
public static class TickFiles
{
    private static readonly object ReadLock = new();

    /// <summary>Surowy odczyt pliku dnia w formacie apki (czas/cena/wolumen[/agresor]) — pod tym samym zamkiem co replay (wspólne bufory czytnika).</summary>
    public static TickDay ReadRaw(string path)
    {
        lock (ReadLock)
        {
            try { return ParquetReaders.ReadTicks(path); }
            finally { ParquetReaders.ReleaseBuffers(); }
        }
    }

    public static TickDay Read(Instrument inst, string path)
    {
        lock (ReadLock)
        {
            try
            {
                var t = ParquetReaders.ReadTicks(path);
                if (inst.RollThreshold is { } thr) t = ContractSplitter.Filter(t, thr);
                return t.EnsureSorted();
            }
            finally { ParquetReaders.ReleaseBuffers(); }
        }
    }
}
