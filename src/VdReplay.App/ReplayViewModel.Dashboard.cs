using System.IO;
using VdReplay.Core.Replay;
using VdReplay.Core.Stats;
using VdReplay.Core.Trading;

namespace VdReplay.App;

/// <summary>Operacje menu sesji na dashboardzie (e7g): zmiana nazwy, duplikat bez trade'ów, usunięcie do kosza, eksport CSV + JSON.</summary>
public sealed partial class ReplayViewModel
{
    /// <summary>Katalog sesji (&lt;data&gt;/sessions/&lt;id&gt;).</summary>
    internal string? SessionDir(string id) => _store is null ? null : Path.Combine(_store.Root, id);

    private SessionInfo? InfoOf(string id) => _active?.Id == id ? _active : Sessions.FirstOrDefault(s => s.Info.Id == id)?.Info ?? _store?.Load(id);

    internal void RenameSession(string id, string name)
    {
        if (_store is null || InfoOf(id) is not { } info || string.IsNullOrWhiteSpace(name)) return;
        info.Name = name.Trim();
        try { _store.Save(info, allowCursorBack: true); } catch (Exception ex) { CrashLog.Write("Rename session", ex); }
        Sessions.FirstOrDefault(s => s.Info.Id == id)?.Refresh();
        if (_active?.Id == id) Raise(nameof(SessionTitle));
    }

    /// <summary>Duplikat: ten sam układ wykresów, start i tagi, kursor na starcie, konto SIM z tym samym saldem, prowizją i zasadami propa — bez trade'ów i historii.</summary>
    internal SessionInfo? DuplicateSession(string id)
    {
        if (_store is null || InfoOf(id) is not { } src) return null;
        try
        {
            var copy = _store.Create(src.Name + " (copy)", src.StartUs, src.EnsureWorkspace());
            copy.Tags = src.Tags is null ? null : [.. src.Tags];
            copy.Activity = new SessionActivity();
            _store.Save(copy, allowCursorBack: true);
            var dir = Path.Combine(_store.Root, id);
            var old = SimStore.Load(dir);
            var ex = SimStore.LoadExport(dir);
            var acc = new SimAccount { StartBalance = old?.Account.StartBalance ?? ex?.Account.StartBalance ?? SimAccount.DefaultStartBalance, Commission = old?.Account.Commission ?? 0 };
            var broker = new SimBroker(acc.Spec, acc.StartBalance);
            if (ex?.Prop?.Rules is { } rules) broker.StartProp(rules);
            SimStore.Save(Path.Combine(_store.Root, copy.Id), acc, broker, copy.Id, copy.Name);
            Sessions.Insert(0, new SessionItem(copy)); Raise(nameof(HasSessions));
            return copy;
        }
        catch (Exception ex) { CrashLog.Write("Duplicate session", ex); return null; }
    }

    /// <summary>Usuwa sesję do Kosza Windows (do odzyskania); gdy kosz niedostępny — trwale. Otwarta sesja najpierw się zamyka (bez zapisu).</summary>
    internal async Task DeleteSessionAsync(string id)
    {
        if (_store is null) return;
        if (_active?.Id == id) await CloseSessionAsync(save: false);
        var dir = Path.Combine(_store.Root, id);
        try
        {
            if (Directory.Exists(dir))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or OperationCanceledException)
        {
            CrashLog.Write("Delete session to recycle bin", ex);
            try { _store.Delete(id); } catch (Exception ex2) { CrashLog.Write("Delete session", ex2); }
        }
        var it = Sessions.FirstOrDefault(s => s.Info.Id == id);
        if (it is not null) Sessions.Remove(it);
        Raise(nameof(HasSessions));
    }

    /// <summary>Eksport do folderu: &lt;nazwa&gt;-trades.csv i &lt;nazwa&gt;-trades.json (kopia trades.json). Zwraca ścieżkę CSV albo null (brak trade'ów).</summary>
    internal static string? ExportSession(string sessionDir, string name, string folder)
    {
        var ex = SimStore.LoadExport(sessionDir);
        if (ex is null) return null;
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (safe.Length == 0) safe = "session";
        var csv = Path.Combine(folder, safe + "-trades.csv");
        File.WriteAllText(csv, TradesCsv.Of(ex));
        File.Copy(Path.Combine(sessionDir, SimStore.TradesFile), Path.Combine(folder, safe + "-trades.json"), overwrite: true);
        return csv;
    }
}
