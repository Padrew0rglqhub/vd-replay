using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.App.Views;

/// <summary>Get data → Import file: plik CSV/parquet z dysku → walidacja → pliki dnia w &lt;data&gt;/tiki/&lt;NAME&gt; (+ JSON nowego instrumentu). Źródło zostaje nietknięte.</summary>
internal sealed partial class GetDataView
{
    private string _impFile = "", _impName = "", _impZone = "UTC";
    private List<string> _impFiles = [];
    private readonly InstrumentDef _impDef = new() { TickSize = 0, PointValue = 1, AllDay = true, RthOpen = "09:30", RthClose = "16:00" };
    private readonly TextBlock _impReport = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0), LineHeight = 16 };
    private readonly StackPanel _impNew = new();
    private bool _impBusy;
    /// <summary>Ostatni raport importu (zrzuty, testy).</summary>
    internal ImportReport? ImportResult { get; private set; }

    partial void BuildImport()
    {
        _k.Section("Import your file");
        _k.Note("A CSV or parquet file with ticks: a time column (UTC unless you pick a zone), price — or bid and ask — and optionally volume and aggressor side. "
            + "The file is checked first; nothing is written when it has errors. Your file is not changed or moved. "
            + "Many files or big files can take a while (each file is checked, then written) — progress is shown below. "
            + "Adding newer data later: pick the same folder again (or press Update next to the instrument) — days you already have are skipped.");
        var name = new TextBlock { Foreground = Res<Brush>("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Width = 260, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0) };
        var pick = new Button { Content = "Choose…", MinHeight = 26, Padding = new Thickness(10, 2, 10, 2) };
        pick.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Tick files (*.csv;*.parquet;*.txt)|*.csv;*.parquet;*.txt|All files (*.*)|*.*", Title = "Import tick files", Multiselect = true };
            if (dlg.ShowDialog() == true) SetImportFiles(dlg.FileNames);
        };
        var pickDir = new Button { Content = "Folder…", MinHeight = 26, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Import every .parquet / .csv / .txt file in a folder (e.g. one file per day)" };
        pickDir.Click += (_, _) => PickImportFolder(null);
        _k.OnRefresh(() =>
        {
            name.Text = _impFiles.Count switch { 0 => "No file chosen", 1 => Path.GetFileName(_impFiles[0]), var n => $"{n} files · {Path.GetFileName(_impFiles[0])} … {Path.GetFileName(_impFiles[^1])}" };
            name.ToolTip = _impFiles.Count == 0 ? null : Path.GetDirectoryName(_impFiles[0]);
        });
        var fp = new StackPanel { Orientation = Orientation.Horizontal };
        fp.Children.Add(name); fp.Children.Add(pick); fp.Children.Add(pickDir);
        _k.Row("File", fp);
        _k.Row("Instrument name", _k.TextField(() => _impName, v => { _impName = v.Trim(); ApplyPreset(_impName); }, 150, 16));
        _k.Row("Time in the file", _k.Dropdown(new[] { ("UTC", "UTC"), ("America/New_York", "New York"), ("Europe/London", "London"), ("Europe/Berlin", "Frankfurt / Berlin"), ("Europe/Warsaw", "Warsaw") },
            () => _impZone, v => _impZone = v, 170));

        // pola nowego instrumentu (istniejący instrument usera bierze swoje z JSON)
        _k.Into(_impNew, () =>
        {
            _k.Row("Tick size (0 = guess from prices)", _k.Dec(() => _impDef.TickSize, v => _impDef.TickSize = Math.Max(0, v), "", 100, "0.##########"));
            _k.Row("Point value (money per 1.0 price move, 1 lot)", _k.Dec(() => _impDef.PointValue, v => _impDef.PointValue = v, "", 100, "0.######"));
            _k.Row("Currency", _k.TextField(() => _impDef.Currency, v => _impDef.Currency = v.Trim().ToUpperInvariant(), 70, 8));
            _k.Row("Commission per lot and side", _k.Dec(() => _impDef.Commission, v => _impDef.Commission = Math.Max(0, v), "", 100));
            _k.Row("Session", _k.Segment(("All day", () => _impDef.AllDay, () => _impDef.AllDay = true), ("RTH (New York)", () => !_impDef.AllDay, () => _impDef.AllDay = false)));
            var rth = new StackPanel();
            _k.Into(rth, () =>
            {
                _k.Row("RTH open (New York)", _k.TextField(() => _impDef.RthOpen, v => _impDef.RthOpen = v.Trim(), 70, 5));
                _k.Row("RTH close (New York)", _k.TextField(() => _impDef.RthClose, v => _impDef.RthClose = v.Trim(), 70, 5));
            });
            _k.Add(rth);
            _k.OnRefresh(() => rth.Visibility = _impDef.AllDay ? Visibility.Collapsed : Visibility.Visible);
        });
        _k.Add(_impNew);
        _k.OnRefresh(() => _impNew.Visibility = Instrument.Find(_impName) is { IsUser: true } || ImportsIntoBuiltin(_impName) ? Visibility.Collapsed : Visibility.Visible);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var check = _k.ActionButton("Check file", () => _ = RunImportAsync(write: false));
        var go = _k.ActionButton("Import", () => _ = RunImportAsync(write: true));
        go.Style = Res<Style>("PrimaryButton"); go.MinHeight = 28; go.Padding = new Thickness(14, 3, 14, 3);
        buttons.Children.Add(check); buttons.Children.Add(go);
        _k.OnRefresh(() => { check.IsEnabled = go.IsEnabled = !_impBusy && _impFiles.Count > 0; });
        _k.Add(buttons);
        _k.Add(_impReport);
    }

    /// <summary>Wybór pliku: nazwa instrumentu podpowiadana z nazwy pliku.</summary>
    internal void SetImportFile(string path) => SetImportFiles([path]);

    /// <summary>Wybór plików (jeden, kilka albo cały folder). Nazwa instrumentu: z nazwy pliku,
    /// a gdy pliki nazywają się datą (pliki dnia, np. 2024-07-31.parquet) — z nazwy folderu (np. tiki/MNQ → MNQ).</summary>
    internal void SetImportFiles(IReadOnlyList<string> paths)
    {
        _impFiles = paths.ToList();
        _impFile = _impFiles.Count > 0 ? _impFiles[0] : "";
        if (_impName.Length == 0 && _impFile.Length > 0)
        {
            static string Clean(string t) => new(t.ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-').Take(16).ToArray());
            var stem = Path.GetFileNameWithoutExtension(_impFile);
            var looksLikeDate = stem.Length >= 8 && stem.Count(char.IsDigit) >= 6;
            var guess = looksLikeDate ? Clean(Path.GetFileName(Path.GetDirectoryName(_impFile)) ?? stem) : Clean(stem);
            _impName = guess;   // nazwa zawsze z plików (nazwa pliku albo folderu), nigdy z otwartego wykresu
            ApplyPreset(_impName);
        }
        _k.Refresh();
    }

    /// <summary>Folder z plikami ticków → lista do importu; <paramref name="instrument"/> = „Update” przy istniejącym instrumencie (od razu importuje, gotowe dni pomija).</summary>
    private void PickImportFolder(string? instrument)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = instrument is null ? "Import all tick files in a folder" : $"Update {instrument}: folder with your tick files" };
        if (dlg.ShowDialog() != true) return;
        var files = Directory.EnumerateFiles(dlg.FolderName)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".parquet" or ".csv" or ".txt")
            .Where(f => !Path.GetFileName(f).StartsWith('_') && !Path.GetFileName(f).StartsWith('.'))   // pliki pomocnicze (_raport, _stan…) pomijane
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) { _impReport.Text = "No .parquet / .csv / .txt files in that folder."; _impReport.Foreground = Res<Brush>("DangerBrush"); return; }
        if (instrument is not null) _impName = instrument;
        SetImportFiles(files);
        if (instrument is not null) _ = RunImportAsync(write: true);
    }

    /// <summary>Folder plików dnia instrumentu w &lt;data&gt; (null = jeszcze nie ma takiego instrumentu).</summary>
    private static string? ImportTargetDir(string name)
    {
        var b = Instrument.Builtin.FirstOrDefault(x => Instrument.IsVisibleBuiltin(x) && (string.Equals(x.UiName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(x.DataName, name, StringComparison.OrdinalIgnoreCase)));
        if (b is not null) return TickImport.BuiltinWritable(DataHub.DataDir, DataHub.ArchiveRoot) ? b.TickDir(DataHub.DataDir) : null;
        return Instrument.Find(name) is { IsUser: true } u ? u.TickDir(DataHub.DataDir) : null;
    }

    /// <summary>Import pod nazwą wbudowanego instrumentu z danymi (MNQ, ES, MGC na liście) — dopisuje do niego tylko bez osobnego archiwum CME.</summary>
    private static bool ImportsIntoBuiltin(string name) =>
        Instrument.Builtin.Any(b => Instrument.IsVisibleBuiltin(b) && (string.Equals(b.UiName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(b.DataName, name, StringComparison.OrdinalIgnoreCase)))
        && TickImport.BuiltinWritable(DataHub.DataDir, DataHub.ArchiveRoot);

    /// <summary>Znana nazwa (MNQ, NQ, MES, ES, MGC, GC) → gotowe ustawienia w polach nowego instrumentu.</summary>
    private void ApplyPreset(string name)
    {
        if (InstrumentCatalog.Preset(name) is not { } p) { _impDef.Description = null; return; }
        _impDef.TickSize = p.TickSize; _impDef.PointValue = p.PointValue; _impDef.Currency = p.Currency;
        _impDef.AllDay = false; _impDef.RthOpen = p.RthOpen; _impDef.RthClose = p.RthClose;
        _impDef.Description = p.Description; _impDef.SessionTimeZone = p.SessionTimeZone;
    }

    internal void SetImportName(string name) { _impName = name; _k.Refresh(); }

    /// <summary>Sprawdzenie albo import w tle; raport pod przyciskami (błędy na czerwono). <paramref name="sync"/> = od razu (zrzuty).</summary>
    internal async Task RunImportAsync(bool write, bool sync = false)
    {
        if (_impBusy || _impFiles.Count == 0) return;
        _impBusy = true; _k.Refresh();
        _impReport.Text = write ? "Importing…" : "Checking…"; _impReport.Foreground = Res<Brush>("MutedBrush");
        var files = _impFiles.ToArray(); var file = files[0]; var nm = _impName; var opt = new ImportOptions { TimeZone = _impZone };
        var def = new InstrumentDef
        {
            TickSize = _impDef.TickSize, PointValue = _impDef.PointValue, Currency = _impDef.Currency, Commission = _impDef.Commission,
            AllDay = _impDef.AllDay, RthOpen = _impDef.RthOpen, RthClose = _impDef.RthClose, SessionTimeZone = "America/New_York",
            Source = "import:" + Path.GetFileName(file), Description = _impDef.Description ?? "Imported from " + (files.Length == 1 ? Path.GetFileName(file) : $"{files.Length} files in {Path.GetDirectoryName(file)}"),
        };
        ImportReport r;
        try
        {
            var archive = DataHub.ArchiveRoot;
            ImportReport One(string f) => write ? TickImport.Run(f, DataHub.DataDir, nm, def, opt, default, archive) : TickImport.Check(f, opt);
            ImportReport Work()
            {
                if (files.Length == 1) return One(files[0]);
                var all = new ImportReport { Instrument = nm };
                int ok = 0, bad = 0, have = 0;
                var target = write ? ImportTargetDir(nm) : null;
                for (var i = 0; i < files.Length; i++)
                {
                    // aktualizacja: plik dnia (YYYY-MM-DD) już jest u nas → pomiń bez czytania
                    if (target is not null && DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(files[i]), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _)
                        && File.Exists(Path.Combine(target, Path.GetFileNameWithoutExtension(files[i]) + ".parquet")))
                    { have++; continue; }
                    if (!sync && i % 5 == 0) { var k = i; Dispatcher.BeginInvoke(() => _impReport.Text = $"{(write ? "Importing" : "Checking")} {k + 1} / {files.Length}…"); }
                    ImportReport one;
                    try { one = One(files[i]); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { one = new ImportReport(); one.Errors.Add(ex.Message); }
                    if (!one.Ok) { bad++; foreach (var e in one.Errors.Take(2)) if (all.Errors.Count < 12) all.Errors.Add($"{Path.GetFileName(files[i])}: {e}"); continue; }
                    ok++;
                    all.Ticks += one.Ticks;
                    foreach (var (d, n) in one.Days) all.Days[d] = all.Days.GetValueOrDefault(d) + n;
                    if (one.FirstUs < all.FirstUs) all.FirstUs = one.FirstUs;
                    if (one.LastUs > all.LastUs) all.LastUs = one.LastUs;
                    all.HasAggressor |= one.HasAggressor; all.HasBidAsk |= one.HasBidAsk;
                    all.SuggestedTick ??= one.SuggestedTick;
                    all.Written.AddRange(one.Written);
                    all.TargetDir ??= one.TargetDir;
                    if (one.Instrument is { } ins) all.Instrument = ins;
                    foreach (var w in one.Warnings) if (all.Warnings.Count < 6) all.Warnings.Add($"{Path.GetFileName(files[i])}: {w}");
                }
                all.Warnings.Insert(0, $"{ok} of {files.Length} files {(write ? "imported" : "OK")}" + (have > 0 ? $", {have} already there (skipped)" : "") + (bad > 0 ? $", {bad} with errors (skipped — the rest is fine)" : ""));
                if (ok == 0 && bad == 0 && have > 0) all.Warnings[0] = $"Nothing new — all {have} days are already there.";
                if (ok > 0 || have > 0) { all.Warnings.AddRange(all.Errors); all.Errors.Clear(); }   // częściowy sukces: błędy pojedynczych plików idą do ostrzeżeń
                return all;
            }
            r = sync ? Work() : await Task.Run(Work);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            r = new ImportReport(); r.Errors.Add(ex.Message);
        }
        ImportResult = r;
        _impBusy = false;
        if (!write && r.SuggestedTick is { } st && _impDef.TickSize <= 0) _impDef.TickSize = st;
        _impReport.Text = r.Summary() + (r.Ok && write ? Environment.NewLine + $"Saved to {r.TargetDir}" : "");
        _impReport.Foreground = Res<Brush>(r.Ok ? "TextSoftBrush" : "DangerBrush");
        _k.Refresh();
        if (r.Ok && write)
        {
            CrashLog.Info($"import {nm}: {r.Ticks} ticks, {r.Days.Count} days from {file}");
            DataHub.DataAdded(r.Instrument ?? nm);
        }
    }
}
