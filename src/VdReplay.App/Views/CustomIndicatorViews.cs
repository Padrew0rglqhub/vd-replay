using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using VdReplay.Core.Custom;

namespace VdReplay.App.Views;

/// <summary>
/// Własne wskaźniki (e6h) — akcje z menu Indicators → Custom (nowy z szablonu, import .cs z ostrzeżeniem, folder), okno edytora kodu
/// (AvalonEdit z kolorami z palety, Compile z listą błędów — klik = skok do linii, Save, Add to chart, API help) i okno pomocy API.
/// </summary>
internal static class CustomIndicatorUi
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    /// <summary>Wybór pliku do importu (podmieniany w zrzutach/testach).</summary>
    internal static Func<string?> PickFile { get; set; } = () =>
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "C# indicator (*.cs)|*.cs", Title = "Import indicator" };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    };

    public static void New(Window? owner, ChartViewModel? vm) => IndicatorEditorWindow.Open(owner, null, vm);

    public static void Edit(Window? owner, string name, ChartViewModel? vm) => IndicatorEditorWindow.Open(owner, name, vm);

    public static void OpenFolder()
    {
        if (CustomHub.Catalog is not { } cat) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + cat.Folder + "\"") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Import .cs: ostrzeżenie (kod = program), po „Import” kopia do folderu i edytor z wynikiem kompilacji.</summary>
    public static void Import(Window? owner, ChartViewModel? vm)
    {
        if (CustomHub.Catalog is not { } cat || PickFile() is not { } file) return;
        var w = new Window
        {
            Owner = owner, Width = 520, SizeToContent = SizeToContent.Height, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner, Background = Res<Brush>("BackBrush"), Title = "Import indicator",
        };
        var ok = false;
        w.Content = AiSettingsWindow.Frame(ImportWarning(file, () => { ok = true; w.Close(); }, w.Close), "Import indicator", w.Close, w.DragMove);
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); };
        w.ShowDialog();
        if (!ok) return;
        try
        {
            var e = cat.Import(file);
            CustomHub.Raise();
            IndicatorEditorWindow.Open(owner, e.Name, vm);
        }
        catch (IOException ex) { MessageBox.Show(owner!, ex.Message, "Import indicator"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(owner!, ex.Message, "Import indicator"); }
    }

    /// <summary>Treść ostrzeżenia przy imporcie cudzego pliku (też do zrzutów).</summary>
    internal static FrameworkElement ImportWarning(string file, Action ok, Action cancel)
    {
        var p = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        p.SetValue(TextElement.FontFamilyProperty, Res<FontFamily>("UiFont"));
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(new Border { Width = 4, Background = Res<Brush>("PocBrush"), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 10, 0) });
        head.Children.Add(new TextBlock { Text = "An indicator is code — import only from sources you trust", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("TextBrush"), TextWrapping = TextWrapping.Wrap, MaxWidth = 440 });
        p.Children.Add(head);
        p.Children.Add(new TextBlock { Text = Path.GetFileName(file), FontFamily = Res<FontFamily>("CodeFont"), FontSize = 12, Foreground = Res<Brush>("TextSoftBrush"), Margin = new Thickness(0, 0, 0, 10) });
        p.Children.Add(new TextBlock
        {
            Text = "A custom indicator is a C# program that runs inside VD Replay with your permissions. Before it compiles, VD Replay rejects code that uses files, " +
                   "the network, other processes, reflection, threads, native code (DllImport) or unsafe code, and it stops code that runs too long.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Res<Brush>("TextSoftBrush"), Margin = new Thickness(0, 0, 0, 8),
        });
        p.Children.Add(new TextBlock
        {
            Text = "This is a simple check, not a sandbox: a determined author can get around it. If you do not know who wrote this file, do not import it.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Res<Brush>("DangerBrush"), Margin = new Thickness(0, 0, 0, 14),
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelB = new Button { Content = "Cancel", MinWidth = 90, MinHeight = 30, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        cancelB.Click += (_, _) => cancel();
        var okB = new Button { Content = "Import", MinWidth = 90, MinHeight = 30, Style = Res<Style>("PrimaryButton") };
        okB.Click += (_, _) => ok();
        buttons.Children.Add(cancelB); buttons.Children.Add(okB);
        p.Children.Add(buttons);
        return p;
    }

    /// <summary>Okno pomocy API: tekst docs/INDICATOR-API.md (ten sam co w repo i w MCP).</summary>
    public static void ApiHelp(Window? owner)
    {
        var w = new Window
        {
            Owner = owner, Width = 760, Height = 720, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.CanResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner, Background = Res<Brush>("BackBrush"), Title = "Indicator API",
        };
        WindowChrome.SetWindowChrome(w, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
        w.Content = AiSettingsWindow.Frame(ApiHelpView(), "Indicator API", w.Close, w.DragMove);
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); };
        w.Show();
    }

    /// <summary>docs/INDICATOR-API.md jako prosty widok: nagłówki, akapity (z `kodem` w linii), bloki kodu i tabele czcionką o stałej szerokości.</summary>
    internal static FrameworkElement ApiHelpView()
    {
        var root = new StackPanel { Margin = new Thickness(20, 12, 20, 20) };
        var lines = CustomTemplates.ApiDoc.Replace("\r", "").Split('\n');
        var para = new List<string>();
        TextBlock Rich(string text, double size, string brush, FontWeight weight)
        {
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = Res<Brush>(brush), FontWeight = weight, Margin = new Thickness(0, 0, 0, 8) };
            var parts = text.Replace("**", "").Split('`');
            for (var i = 0; i < parts.Length; i++)
                tb.Inlines.Add(i % 2 == 1 ? new Run(parts[i]) { FontFamily = Res<FontFamily>("CodeFont"), Foreground = Res<Brush>("PocBrush"), FontSize = size - 0.5 } : new Run(parts[i]));
            return tb;
        }
        void Flush() { if (para.Count > 0) root.Children.Add(Rich(string.Join(" ", para), 13, "TextSoftBrush", FontWeights.Normal)); para.Clear(); }
        Border Code(string text) => new()
        {
            Background = Res<Brush>("InsetBrush"), BorderBrush = Res<Brush>("LineBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 10),
            Child = new TextBlock { Text = text, FontFamily = Res<FontFamily>("CodeFont"), FontSize = 12, Foreground = Res<Brush>("TextBrush"), TextWrapping = TextWrapping.NoWrap },
        };
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].StartsWith("```", StringComparison.Ordinal); i++) code.Add(lines[i]);
                root.Children.Add(Code(string.Join("\n", code)));
            }
            else if (l.StartsWith('|'))
            {
                Flush();
                var rows = new List<string>();
                for (; i < lines.Length && lines[i].StartsWith('|'); i++)
                    if (!lines[i].StartsWith("|---", StringComparison.Ordinal)) rows.Add(string.Join("  ", lines[i].Trim('|').Split('|').Select(c => c.Trim().Replace("`", ""))).Trim());
                i--;
                root.Children.Add(Code(string.Join("\n", rows.Where(r => r.Length > 0))));
            }
            else if (l.StartsWith("#", StringComparison.Ordinal)) { Flush(); var h1 = l.StartsWith("# ", StringComparison.Ordinal); root.Children.Add(Rich(l.TrimStart('#', ' '), h1 ? 18 : 14.5, "TextBrush", FontWeights.SemiBold)); }
            else if (l.StartsWith("- ", StringComparison.Ordinal)) { Flush(); para.Add("•  " + l[2..]); }
            else if (l.Trim().Length == 0) Flush();
            else para.Add(l.Trim());
        }
        Flush();
        return new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Res<Brush>("PanelBrush") };
    }

    private static bool _styled;

    /// <summary>Kolorowanie C# z AvalonEdit przemalowane kolorami palety (definicja wbudowana jest pod jasne tło).</summary>
    internal static IHighlightingDefinition CSharp()
    {
        var def = HighlightingManager.Instance.GetDefinition("C#");
        if (_styled) return def;
        _styled = true;
        HighlightingBrush B(string key) => new SimpleHighlightingBrush(((SolidColorBrush)Res<Brush>(key)).Color);
        foreach (var c in def.NamedHighlightingColors)
        {
            var n = c.Name;
            c.Foreground = n.Contains("Comment") ? B("MutedBrush")
                : n.Contains("String") || n.Contains("Char") ? B("PocBrush")
                : n.Contains("Number") ? B("VaPick05Brush")
                : n.Contains("MethodCall") ? B("VaPick02Brush")
                : n.Contains("Preprocessor") ? B("MutedBrush")
                : n.Contains("Keyword") || n.Contains("Modifier") || n.Contains("Visibility") || n.Contains("Namespace") || n.Contains("Type") || n.Contains("This") || n.Contains("Null") || n.Contains("True") || n.Contains("Semantic") || n.Contains("Context") || n.Contains("Goto") || n.Contains("Exception") || n.Contains("Checked") || n.Contains("Operator") || n.Contains("Unsafe") || n.Contains("Getter")
                    ? B("VaBrush") : B("TextSoftBrush");
            c.Background = null; c.FontWeight = null;
        }
        return def;
    }
}

/// <summary>Edytor kodu jednego wskaźnika: pasek (nazwa, szablon, Compile, Save, Add to chart, API help), AvalonEdit, lista błędów, status.</summary>
internal sealed class IndicatorEditorView : Grid
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    private readonly TextEditor _ed;
    private readonly TextBox _name;
    private readonly ItemsControl _errors = new();
    private readonly TextBlock _status = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border _errBox;
    private readonly ChartViewModel? _vm;
    private string? _saved;   // nazwa zapisanego pliku (null = nowy, jeszcze bez pliku)
    private string _template = "";
    public Action? ApiHelpRequested;
    public Action<string>? TitleChanged;

    public IndicatorEditorView(string? name, ChartViewModel? vm, string templateId = "empty")
    {
        _vm = vm;
        SetValue(TextElement.FontFamilyProperty, Res<FontFamily>("UiFont"));
        SetValue(TextElement.ForegroundProperty, Res<Brush>("TextBrush"));
        Background = Res<Brush>("BackBrush");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // pasek
        var bar = new DockPanel { Margin = new Thickness(12, 8, 12, 8), LastChildFill = false };
        bar.Children.Add(new TextBlock { Text = "Name", Foreground = Res<Brush>("MutedBrush"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        _name = new TextBox { Width = 190, MinHeight = 28, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 12.5, MaxLength = 60 };
        bar.Children.Add(_name);
        var tpl = new ComboBox { Width = 150, MinHeight = 28, Margin = new Thickness(8, 0, 0, 0), FontSize = 12, ToolTip = "Start from a template" };
        foreach (var t in CustomTemplates.All) tpl.Items.Add(new ComboBoxItem { Content = "Template: " + t.Title, Tag = t.Id });
        bar.Children.Add(tpl);
        Button B(string text, string tip, Action click, bool primary = false)
        {
            var b = new Button { Content = text, MinHeight = 28, Padding = new Thickness(12, 3, 12, 3), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), ToolTip = tip };
            if (primary) b.Style = Res<Style>("PrimaryButton");
            b.Click += (_, _) => click();
            DockPanel.SetDock(b, Dock.Right);
            return b;
        }
        bar.Children.Add(B("API help", "Indicator API and examples", () => ApiHelpRequested?.Invoke()));
        bar.Children.Add(B("Add to chart", vm is null ? "Open the editor from a chart to add it" : "Save and add to this chart", AddToChart, true));
        bar.Children.Add(B("Save", "Save to the indicators folder (Ctrl+S)", () => Save()));
        bar.Children.Add(B("Compile", "Check the code (F5)", () => Compile()));
        SetRow(bar, 0); Children.Add(bar);

        _ed = new TextEditor
        {
            FontFamily = Res<FontFamily>("CodeFont"), FontSize = 13, ShowLineNumbers = true, SyntaxHighlighting = CustomIndicatorUi.CSharp(),
            Background = Res<Brush>("InsetBrush"), Foreground = Res<Brush>("TextBrush"), LineNumbersForeground = Res<Brush>("MutedBrush"),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(4, 6, 4, 6),
        };
        _ed.Options.ConvertTabsToSpaces = true; _ed.Options.IndentationSize = 4; _ed.Options.HighlightCurrentLine = true;
        _ed.TextArea.TextView.CurrentLineBackground = Res<Brush>("PanelBrush");
        _ed.TextArea.TextView.CurrentLineBorder = new Pen(Res<Brush>("LineBrush"), 1);
        _ed.TextArea.SelectionBrush = Res<Brush>("HoverBrush");
        _ed.TextArea.SelectionForeground = null;
        _ed.TextArea.Caret.CaretBrush = Res<Brush>("TextBrush");
        var edBorder = new Border { Child = _ed, BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(0, 1, 0, 1) };
        SetRow(edBorder, 1); Children.Add(edBorder);

        _errBox = new Border
        {
            Background = Res<Brush>("PanelBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(0, 0, 0, 1), MaxHeight = 170, Visibility = Visibility.Collapsed,
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _errors, Padding = new Thickness(0, 4, 0, 4) },
        };
        SetRow(_errBox, 2); Children.Add(_errBox);
        var st = new Border { Padding = new Thickness(12, 6, 12, 7), Child = _status };
        SetRow(st, 3); Children.Add(st);

        var cat = CustomHub.Catalog;
        if (name is not null && cat?.Find(name) is { } e)
        {
            _saved = name; _name.Text = name; _name.IsReadOnly = true; _name.ToolTip = "File: " + e.Path;
            tpl.Visibility = Visibility.Collapsed;
            _ed.Text = e.Source;
            Show(e.Result, "Loaded");
        }
        else
        {
            SetTemplate(templateId);
            tpl.SelectedIndex = Math.Max(0, CustomTemplates.All.ToList().FindIndex(t => t.Id == templateId));
            tpl.SelectionChanged += (_, _) => { if (tpl.SelectedItem is ComboBoxItem { Tag: string id }) SetTemplate(id); };
            SetStatus("New indicator — saved as <name>.cs in " + (cat?.Folder ?? "the indicators folder"), "MutedBrush");
        }
        PreviewKeyDown += (_, ev) =>
        {
            if (ev.Key == Key.F5) { Compile(); ev.Handled = true; }
            else if (ev.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { Save(); ev.Handled = true; }
        };
    }

    public string Title => _saved is null ? "New indicator" : "Indicator — " + _saved;
    internal TextEditor Editor => _ed;

    private void SetTemplate(string id)
    {
        var t = CustomTemplates.All.FirstOrDefault(x => x.Id == id) ?? CustomTemplates.All[0];
        if (_ed.Text.Length > 0 && _ed.Text != _template) return;   // własny tekst zostaje
        _template = t.Code;
        _ed.Text = t.Code;
        if (_saved is null && (_name.Text.Length == 0 || CustomTemplates.All.Any(x => CustomHub.Catalog?.FreeName(x.BaseName) == _name.Text || x.BaseName == _name.Text)))
            _name.Text = CustomHub.Catalog?.FreeName(t.BaseName) ?? t.BaseName;
    }

    private void SetStatus(string text, string brush) { _status.Text = text; _status.Foreground = Res<Brush>(brush); }

    /// <summary>Kompilacja bez zapisu: lista błędów albo krótkie podsumowanie.</summary>
    internal CompileResult Compile()
    {
        var r = IndicatorCompiler.Compile(_ed.Text, CustomHub.Catalog?.CacheDir);
        Show(r, "Compiled");
        return r;
    }

    private void Show(CompileResult r, string verb)
    {
        _errors.Items.Clear();
        if (r.Ok)
        {
            _errBox.Visibility = Visibility.Collapsed;
            var i = r.Info!;
            SetStatus($"{verb} OK · {i.Name} · {(i.SeparateWindow ? "own pane" : "on the price chart")} · {i.Lines.Count} line(s), {i.Inputs.Count} setting(s)", "AccentBrush");
            return;
        }
        _errBox.Visibility = Visibility.Visible;
        foreach (var e in r.Errors) _errors.Items.Add(ErrorRow(e));
        var sec = r.Errors.Any(e => e.Security);
        SetStatus($"{r.Errors.Count} error(s){(sec ? " · blocked for safety" : "")} — click an error to jump to its line", "DangerBrush");
    }

    private Border ErrorRow(CompileError e)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new TextBlock { Text = e.Line > 0 ? $"Line {e.Line}" : "File", Foreground = Res<Brush>(e.Security ? "PocBrush" : "DangerBrush"), FontSize = 12, FontWeight = FontWeights.SemiBold });
        var msg = new TextBlock { Text = e.Message, Foreground = Res<Brush>("TextSoftBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        SetColumn(msg, 1); g.Children.Add(msg);
        var row = new Border { Child = g, Padding = new Thickness(12, 3, 12, 3), Background = Brushes.Transparent, Cursor = e.Line > 0 ? Cursors.Hand : Cursors.Arrow, Tag = e };
        row.MouseEnter += (_, _) => row.Background = Res<Brush>("HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) => JumpTo(e);
        return row;
    }

    /// <summary>Klik w błąd: kursor w jego linii i kolumnie, linia przewinięta do widoku.</summary>
    internal void JumpTo(CompileError e)
    {
        if (e.Line <= 0 || e.Line > _ed.Document.LineCount) return;
        var line = _ed.Document.GetLineByNumber(e.Line);
        _ed.TextArea.Caret.Offset = line.Offset + Math.Clamp(e.Column - 1, 0, line.Length);
        _ed.ScrollToLine(e.Line);
        _ed.TextArea.Focus();
        _ed.Select(line.Offset, line.Length);
    }

    /// <summary>Zapis do &lt;nazwa&gt;.cs + kompilacja; null = nie zapisano (zła nazwa / zajęta).</summary>
    internal CustomEntry? Save()
    {
        if (CustomHub.Catalog is not { } cat) return null;
        var name = _name.Text.Trim();
        if (!CustomCatalog.ValidName(name)) { SetStatus("Name: letters, digits, space, _ and - (max 60).", "DangerBrush"); return null; }
        if (_saved is null && File.Exists(cat.PathOf(name))) { SetStatus($"“{name}” already exists — pick another name.", "DangerBrush"); return null; }
        try
        {
            var e = cat.Save(name, _ed.Text);   // znacznik „od AI” (pierwsza linia) zostaje, jeśli jest w tekście
            if (_saved is null) { _saved = name; _name.IsReadOnly = true; TitleChanged?.Invoke(Title); }
            Show(e.Result, "Saved");
            CustomHub.Raise();
            return e;
        }
        catch (IOException ex) { SetStatus(ex.Message, "DangerBrush"); return null; }
        catch (UnauthorizedAccessException ex) { SetStatus(ex.Message, "DangerBrush"); return null; }
    }

    private void AddToChart()
    {
        if (Save() is not { Ok: true } e) return;
        if (_vm is null) { SetStatus("Saved. Add it from a chart: Indicators → Custom.", "MutedBrush"); return; }
        _vm.AddIndicator(CustomCatalog.Id(e.Name));
        SetStatus($"Saved and added to the {_vm.Instrument.UiName} chart.", "AccentBrush");
    }
}

/// <summary>Okno edytora (jedno na wskaźnik; „New” zawsze nowe).</summary>
internal sealed class IndicatorEditorWindow : Window
{
    private static readonly Dictionary<string, IndicatorEditorWindow> Open_ = new(StringComparer.OrdinalIgnoreCase);

    public static void Open(Window? owner, string? name, ChartViewModel? vm)
    {
        if (name is not null && Open_.TryGetValue(name, out var w) && w.IsLoaded) { w.Activate(); return; }
        var nw = new IndicatorEditorWindow(owner, name, vm);
        if (name is not null) { Open_[name] = nw; nw.Closed += (_, _) => Open_.Remove(name); }
        nw.Show();
    }

    private IndicatorEditorWindow(Window? owner, string? name, ChartViewModel? vm)
    {
        Owner = owner; Width = 980; Height = 760; ShowInTaskbar = true; MinWidth = 640; MinHeight = 400;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
        var view = new IndicatorEditorView(name, vm);
        Title = view.Title;
        view.ApiHelpRequested = () => CustomIndicatorUi.ApiHelp(this);
        Content = AiSettingsWindow.Frame(view, view.Title, Close, DragMove);
        view.TitleChanged = t => { Title = t; Content = AiSettingsWindow.Frame(Detach(view), t, Close, DragMove); };
    }

    private static FrameworkElement Detach(FrameworkElement v) { if (v.Parent is Border b) b.Child = null; return v; }
}
