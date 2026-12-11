using System.Text.Json.Nodes;
using VdReplay.Core.Custom;

namespace VdReplay.Core.Mcp;

/// <summary>
/// Narzędzia MCP do własnych wskaźników (e6h), za przełącznikiem „Allow AI to create indicators” (domyślnie wył.): dokumentacja API, lista, kod,
/// tworzenie i poprawianie (kompilacja + błędy z liniami, ta sama kontrola bezpieczeństwa co przy imporcie), dodanie na wykres, usunięcie.
/// Wskaźnik od AI ma znacznik w pierwszej linii pliku (legenda: „AI”). Wartości — zwykłym vdr_indicator_values (id „custom:&lt;nazwa&gt;”).
/// </summary>
public static class McpCustom
{
    public const int MaxCode = 200_000;

    private static CustomCatalog Cat(IVdrHost h) => h.Custom ?? throw new McpToolException("Custom indicators are not available (no indicators folder).");

    public static IReadOnlyList<McpTool> Tools(IVdrHost h, Func<string, string, JsonObject, McpAccess, Func<McpArgs, CancellationToken, Task<McpResult>>, string[], McpTool> New, Func<(string, string, string)[], JsonObject> Schema) =>
    [
        New("vdr_indicator_api", "Documentation of the C# API for custom indicators (Indicator, OnUpdate, AddLineSeries, SetValue, Close(offset), Delta(), Sma/Ema/Atr helpers…) with examples. Read it before writing an indicator.",
            Schema([]), McpAccess.Indicators, (a, ct) => Task.FromResult(McpResult.Text(CustomTemplates.ApiDoc)), []),
        New("vdr_indicator_list_custom", "Custom indicators in the user's indicators folder: name, compiles or not (with errors), made by AI, own pane or price chart, lines, settings ([InputParameter]) and the charts they are on.",
            Schema([]), McpAccess.Indicators, (a, ct) => Task.FromResult(List(h)), []),
        New("vdr_indicator_get_code", "C# source code of one custom indicator.",
            Schema([("name", "string", "Indicator name (file name without .cs) from vdr_indicator_list_custom.")]), McpAccess.Indicators, (a, ct) => Task.FromResult(GetCode(h, a)), ["name"]),
        New("vdr_indicator_create", "Create a NEW custom indicator from C# code (one public class deriving from Indicator, see vdr_indicator_api). It is saved, checked and compiled at once: the result has ok and compile errors with line numbers — fix them with vdr_indicator_update. Files, network, processes, reflection, threads, native code and unsafe are rejected. Marked 'AI' in the chart legend.",
            Schema([("name", "string", "New name = file name: letters, digits, space, _ and - (max 60)."), ("code", "string", "Full C# source of the indicator.")]),
            McpAccess.Indicators, (a, ct) => Task.FromResult(Save(h, a, create: true)), ["name", "code"]),
        New("vdr_indicator_update", "Replace the code of an existing custom indicator (e.g. to fix compile errors). Compiles at once and returns ok and errors with line numbers; charts using it reload by themselves. The indicator is then marked 'AI'.",
            Schema([("name", "string", "Indicator name from vdr_indicator_list_custom."), ("code", "string", "Full new C# source.")]),
            McpAccess.Indicators, (a, ct) => Task.FromResult(Save(h, a, create: false)), ["name", "code"]),
        New("vdr_indicator_add_to_chart", "Add a compiled custom indicator to a chart (default: the active chart), optionally with settings. Read its values with vdr_indicator_values (indicator_id 'custom:<name>').",
            Schema([("name", "string", "Indicator name."), ("chart", "integer", "Chart id from vdr_status (default: active chart)."),
                ("inputs", "object", "Settings by field name or label, e.g. {\"Period\": 20}. Unknown names are an error.")]),
            McpAccess.Indicators, (a, ct) => Add(h, a), ["name"]),
        New("vdr_indicator_remove", "Remove a custom indicator from a chart (default: from all charts). delete_file=true also deletes the file — only for indicators made by AI.",
            Schema([("name", "string", "Indicator name."), ("chart", "integer", "Only this chart (default: all charts)."), ("delete_file", "boolean", "Also delete the .cs file (AI-made only).")]),
            McpAccess.Indicators, (a, ct) => Remove(h, a), ["name"]),
    ];

    private static object Info(CustomEntry e) => e.Result.Info is { } i
        ? new
        {
            title = i.Name, description = i.Description, placement = i.SeparateWindow ? "pane" : "main",
            lines = i.Lines.Select(l => l.Name).ToArray(),
            levels = i.Levels.Select(l => l.Level).ToArray(),
            inputs = i.Inputs.Select(p => new
            {
                field = p.Member, label = p.Label, type = p.Type, @default = p.Default,
                min = p.Type is "int" or "double" && p.Min > int.MinValue ? p.Min : (double?)null,
                max = p.Type is "int" or "double" && p.Max < int.MaxValue ? p.Max : (double?)null,
                options = p.Variants.Count > 0 ? p.Variants.Select(v => v.Value).ToArray() : p.EnumValues.Count > 0 ? p.EnumValues.ToArray() : null,
            }).ToArray(),
        }
        : null!;

    private static object[] Errors(CompileResult r, int shift = 0) =>
        r.Errors.Select(e => (object)new { line = e.Line > shift ? e.Line - shift : e.Line, column = e.Column, message = e.Message, blocked = e.Security ? true : (bool?)null }).ToArray();

    private static McpResult List(IVdrHost h)
    {
        var cat = Cat(h);
        var charts = h.State().Charts;
        return McpResult.Data(new
        {
            folder = cat.Folder,
            indicators = cat.Entries.Select(e => new
            {
                name = e.Name, id = CustomCatalog.Id(e.Name), ok = e.Ok, ai = e.Ai,
                errors = e.Ok ? null : Errors(e.Result),
                info = e.Ok ? Info(e) : null,
                charts = charts.Where(c => c.Indicators?.Custom.Any(x => x.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase)) == true).Select(c => c.Id).ToArray(),
            }),
        });
    }

    private static CustomEntry Entry(IVdrHost h, McpArgs a) =>
        Cat(h).Find(a.Req("name").Trim()) ?? throw new McpToolException($"No custom indicator '{a.Str("name")}' (see vdr_indicator_list_custom).");

    private static McpResult GetCode(IVdrHost h, McpArgs a)
    {
        var e = Entry(h, a);
        return McpResult.Data(new { name = e.Name, ai = e.Ai, ok = e.Ok, code = e.Source.Replace("\r\n", "\n") });
    }

    private static McpResult Save(IVdrHost h, McpArgs a, bool create)
    {
        var cat = Cat(h);
        var name = a.Req("name").Trim();
        var code = a.Req("code");
        if (code.Length > MaxCode) throw new McpToolException($"Code too long (max {MaxCode} characters).");
        if (!CustomCatalog.ValidName(name)) throw new McpToolException("Bad name: letters, digits, space, _ and - (max 60), not starting with a space or '-'.");
        var exists = cat.Find(name) is not null || File.Exists(cat.PathOf(name));
        if (create && exists) throw new McpToolException($"'{name}' already exists. Use vdr_indicator_update to change it, or pick another name.");
        if (!create && !exists) throw new McpToolException($"No custom indicator '{name}'. Use vdr_indicator_create.");
        // znacznik AI dopisany w pierwszej linii przesuwa numerację — błędy podajemy w liniach kodu, który przysłało AI
        var shift = code.TrimStart().StartsWith(CustomCatalog.AiMarker, StringComparison.Ordinal) ? 0 : 1;
        var e = cat.Save(name, code, ai: true);
        return McpResult.Data(new
        {
            name = e.Name, id = CustomCatalog.Id(e.Name), ok = e.Ok,
            errors = Errors(e.Result, shift),
            info = e.Ok ? Info(e) : null,
            next = e.Ok ? "Compiled. Add it with vdr_indicator_add_to_chart; charts already using it reloaded." : "Fix the errors and send the whole code again with vdr_indicator_update.",
        });
    }

    private static async Task<McpResult> Add(IVdrHost h, McpArgs a)
    {
        var e = Entry(h, a);
        if (!e.Ok) throw new McpToolException($"'{e.Name}' does not compile — fix it with vdr_indicator_update first: " + string.Join("; ", e.Result.Errors.Take(3)));
        var info = e.Result.Info!;
        var inputs = new Dictionary<string, string>();
        if (a.Raw["inputs"] is JsonObject o)
            foreach (var (k, v) in o)
            {
                var p = info.Inputs.FirstOrDefault(x => x.Member.Equals(k, StringComparison.OrdinalIgnoreCase) || x.Label.Equals(k, StringComparison.OrdinalIgnoreCase))
                    ?? throw new McpToolException($"Unknown setting '{k}'. Settings: " + string.Join(", ", info.Inputs.Select(x => x.Member)));
                var s = v is null ? "" : v.GetValueKind() == System.Text.Json.JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString();
                if (!p.Variants.Any(x => x.Value == s) && p.Variants.FirstOrDefault(x => x.Label.Equals(s, StringComparison.OrdinalIgnoreCase)) is { Label: not null } m) s = m.Value;   // etykieta listy → wartość
                inputs[p.Member] = s;
            }
        else if (a.Has("inputs")) throw new McpToolException("'inputs' must be an object, e.g. {\"Period\": 20}.");
        int? chart = a.Num("chart") is { } c ? (int)c : null;
        var msg = await h.AddCustomIndicator(e.Name, chart, inputs);
        return McpResult.Data(new { result = msg, indicator_id = CustomCatalog.Id(e.Name), values = "vdr_indicator_values with indicator_id '" + CustomCatalog.Id(e.Name) + "'" });
    }

    private static async Task<McpResult> Remove(IVdrHost h, McpArgs a)
    {
        var name = a.Req("name").Trim();
        var e = Cat(h).Find(name);
        int? chart = a.Num("chart") is { } c ? (int)c : null;
        var msg = await h.RemoveCustomIndicator(e?.Name ?? name, chart);
        if (a.Bool("delete_file"))
        {
            if (e is null) throw new McpToolException($"No custom indicator '{name}'.");
            if (!e.Ai) throw new McpToolException(msg + " The file was NOT deleted: it was not made by AI — only the user can delete it.");
            Cat(h).Delete(e.Name);
            msg += " File deleted.";
        }
        return McpResult.Text(msg);
    }
}
