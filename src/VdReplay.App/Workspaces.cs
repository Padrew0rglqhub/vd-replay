using System.Collections.ObjectModel;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Pozycja listy workspace'ów na górnej listwie.</summary>
public sealed class WorkspaceItem(string name, bool active)
{
    public string Name { get; } = name;
    public bool IsActive { get; } = active;
}

/// <summary>
/// Zapisane workspace'y (globalne, niezależne od sesji): przełącz, Save as…, Rename, Delete (z potwierdzeniem), domyślny „Main”.
/// Bieżący workspace zapisuje się sam (przy każdym zapisie ustawień, <see cref="ChartWorkspace.ApplyTo"/>). Bez ustawień (testy, zrzuty) lista jest wyłączona.
/// </summary>
public sealed class WorkspaceList : ObservableBase
{
    private readonly ChartWorkspace _ws;
    private readonly ReplayViewModel _rv;
    private readonly AppSettings? _s;

    /// <summary>Nazwa wzorcowego workspace'u (wykres + Trade panel): nigdy nie zapisuje zmian; pierwsza zmiana układu = kopia pod nową nazwą.</summary>
    public const string DefaultName = "Default";
    private bool _applying, _forkQueued;

    public WorkspaceList(ChartWorkspace ws, ReplayViewModel rv, AppSettings? settings)
    {
        _ws = ws; _rv = rv; _s = settings;
        _ws.Changed += QueueForkCheck;
        Refresh();
    }

    private static bool IsDefault(string? name) => string.Equals(name, DefaultName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Po zmianie w obszarze (po ustaniu zdarzeń, nie w trakcie przełączania / otwierania sesji): układ w „Default” inny niż wzorzec → kopia.</summary>
    private void QueueForkCheck()
    {
        if (_forkQueued || !Enabled || !IsDefault(ActiveName)) return;
        _forkQueued = true;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { _forkQueued = false; ForkDefaultIfChanged(); });
    }

    /// <summary>Kształt układu: wykresy, rodzaje paneli, okna (rodzaj, liczba dzieci, prostokąt z dokładnością 1%) — bez symboli i interwałów.</summary>
    private static string Shape(ChartLayoutState l) =>
        $"{l.Charts.Count}|{string.Join(",", (l.Panels ?? []).Select(p => p.Kind).OrderBy(k => k))}|" +
        string.Join(";", (l.Windows ?? []).Select(w => $"{w.Kind}:{w.Children?.Count ?? 0}:{w.Detached}:{Math.Round(w.X, 2)},{Math.Round(w.Y, 2)},{Math.Round(w.W, 2)},{Math.Round(w.H, 2)}").OrderBy(x => x));

    /// <summary>„Default” zmieniony przez usera → bieżący układ zapisuje się jako nowy workspace i staje się aktywny; „Default” zostaje wzorcem.</summary>
    internal void ForkDefaultIfChanged()
    {
        if (_applying || _rv.IsLoading || !Enabled || !IsDefault(ActiveName) || Active is not { } def) return;
        var now = Current();
        if (Shape(now) == Shape(def.Layout)) return;
        var n = 1; var name = "My workspace";
        while (!PanelLayout.NameFree(List, name)) name = "My workspace " + ++n;
        List.Add(new WorkspaceEntry { Name = name, Layout = now });
        _s!.ActiveWorkspace = name;
        Refresh(); Dirty?.Invoke();
        _rv.Notice = $"Your changes are saved as workspace \"{name}\" — \"Default\" stays as it was.";
    }

    public bool Enabled => _s?.Workspaces is not null;
    public string ActiveName => _s?.ActiveWorkspace ?? "Main";
    public ObservableCollection<WorkspaceItem> Items { get; } = [];
    /// <summary>Lista się zmieniła (nowy, zmiana nazwy, usunięcie, przełączenie) — do zapisu ustawień.</summary>
    public event Action? Dirty;

    private List<WorkspaceEntry> List => _s!.Workspaces!;
    private WorkspaceEntry? Active => _s?.Workspaces?.FirstOrDefault(w => w.Name == _s.ActiveWorkspace);

    private void Refresh()
    {
        Items.Clear();
        if (_s?.Workspaces is { } list) foreach (var w in list) Items.Add(new WorkspaceItem(w.Name, w.Name == _s.ActiveWorkspace));
        Raise(nameof(ActiveName)); Raise(nameof(Enabled));
    }

    /// <summary>Stan bieżącego układu bez rysunków (rysunki należą do sesji).</summary>
    private ChartLayoutState Current() { var st = _ws.ToState(); st.Drawings = null; return st; }

    /// <summary>Przełącza na zapisany workspace: bieżący najpierw się zapisuje; trwająca sesja zostaje (czas, rysunki, symbole z sesji).</summary>
    public async Task SwitchAsync(string name)
    {
        if (!Enabled || name == ActiveName || List.FirstOrDefault(w => w.Name == name) is not { } target) return;
        // kopia docelowego układu ZANIM cokolwiek się zapisze: zapis ustawień (Dirty) wpisuje bieżący układ do aktywnego workspace'u,
        // więc przy aktywnym = docelowy nadpisałby go układem, z którego wychodzimy (błąd: „Default” = kopia „Main”)
        ForkDefaultIfChanged();   // wychodzimy z „Default” ze zmianami, które jeszcze nie poszły do kopii
        var next = target.Layout.Clone();
        if (Active is { } cur && !IsDefault(cur.Name)) cur.Layout = Current();   // „Default” zostaje wzorcem
        _s!.ActiveWorkspace = target.Name;
        Refresh();
        _applying = true;
        try { await _rv.ApplyWorkspaceAsync(next); } finally { _applying = false; }
        Dirty?.Invoke();
    }

    public void SaveAs()
    {
        if (!Enabled) return;
        var n = 2; var suggest = "Workspace " + n;
        while (!PanelLayout.NameFree(List, suggest)) suggest = "Workspace " + ++n;
        _rv.AskText("Save workspace as", "Name", suggest, "Save", name => SaveAs(name));
    }

    /// <summary>Nowy workspace z bieżącego układu; od teraz on jest bieżący. false = nazwa pusta albo zajęta.</summary>
    public bool SaveAs(string name)
    {
        if (!Enabled || !PanelLayout.NameFree(List, name)) return false;
        if (Active is { } cur && !IsDefault(cur.Name)) cur.Layout = Current();
        List.Add(new WorkspaceEntry { Name = name.Trim(), Layout = Current() });
        _s!.ActiveWorkspace = name.Trim();
        Refresh(); Dirty?.Invoke();
        return true;
    }

    public void Rename()
    {
        if (Active is not { } cur) return;
        _rv.AskText("Rename workspace", "Name", cur.Name, "Rename", name => Rename(name));
    }

    public bool Rename(string name)
    {
        if (Active is not { } cur || !PanelLayout.NameFree(List, name, cur)) return false;
        cur.Name = name.Trim(); _s!.ActiveWorkspace = cur.Name;
        Refresh(); Dirty?.Invoke();
        return true;
    }

    public bool CanDelete => Enabled && List.Count > 1;

    public void Delete()
    {
        if (!CanDelete || Active is not { } cur) return;
        _rv.AskConfirm("Delete workspace", $"Delete workspace \"{cur.Name}\"? Its window layout will be lost.", "Delete", () => _ = DeleteAsync());
    }

    /// <summary>Usuwa bieżący workspace i przełącza na pierwszy pozostały.</summary>
    public async Task DeleteAsync()
    {
        if (!CanDelete || Active is not { } cur) return;
        List.Remove(cur);
        var next = List[0];
        var layout = next.Layout.Clone();   // kopia przed zapisem ustawień (patrz SwitchAsync)
        _s!.ActiveWorkspace = next.Name;
        Refresh();
        await _rv.ApplyWorkspaceAsync(layout);
        Dirty?.Invoke();
    }
}
