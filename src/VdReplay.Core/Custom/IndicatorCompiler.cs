using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using VdReplay.Indicators;

namespace VdReplay.Core.Custom;

/// <summary>Błąd kompilacji albo kontroli bezpieczeństwa: linia i kolumna od 1 (0 = cały plik).</summary>
public sealed record CompileError(int Line, int Column, string Message, bool Security = false)
{
    public override string ToString() => Line > 0 ? $"({Line},{Column}) {Message}" : Message;
}

/// <summary>Parametr z [InputParameter]: nazwa pola/własności w kodzie, etykieta, typ (int/double/bool/string/enum), zakres, warianty listy.</summary>
public sealed record InputInfo(string Member, string Label, string Type, int SortIndex, double Min, double Max, double Step, int Decimals,
    string Default, IReadOnlyList<(string Label, string Value)> Variants, IReadOnlyList<string> EnumValues);

public sealed record LineInfo(string Name, VdReplay.Indicators.Color Color, int Width, LineStyle Style);
public sealed record LevelInfo(double Level, string Name, VdReplay.Indicators.Color Color, int Width, LineStyle Style);

/// <summary>Co wiadomo o wskaźniku po kompilacji (z pierwszego egzemplarza): nazwa, opis, podokno, linie, poziomy, parametry.</summary>
public sealed record IndicatorInfo(string Name, string Description, bool SeparateWindow, IReadOnlyList<LineInfo> Lines, IReadOnlyList<LevelInfo> Levels, IReadOnlyList<InputInfo> Inputs);

/// <summary>Wynik kompilacji pliku wskaźnika: typ (null przy błędach), opis, błędy.</summary>
public sealed record CompileResult(Type? Type, IndicatorInfo? Info, IReadOnlyList<CompileError> Errors, string Hash)
{
    public bool Ok => Type is not null && Errors.Count == 0;
}

/// <summary>
/// Kompilacja wskaźników użytkownika przez Roslyn (Microsoft.CodeAnalysis.CSharp z NuGet) do pamięci, ładowanie w osobnym, zwalnialnym
/// AssemblyLoadContext. Wynik w pamięci per skrót źródła (ten sam kod = bez ponownej kompilacji) + kopia .dll w katalogu cache.
/// Przed emisją: kontrola zakazanych API (to NIE jest piaskownica — patrz <see cref="SecurityNote"/>) i wstawienie strażnika czasu
/// (<see cref="VdrGuard.Tick"/>) na początku każdej pętli, metody, konstruktora i lambdy.
/// </summary>
public static class IndicatorCompiler
{
    /// <summary>Zmiana API/strażnika = inny skrót = ponowna kompilacja zapisanych w cache plików.</summary>
    public const string ApiVersion = "e6h.1";

    public const string SecurityNote =
        "An indicator is a program. VD Replay blocks the obvious dangerous APIs (files, network, processes, reflection, native code, threads), " +
        "but this is a simple check, not a sandbox: a determined author can get around it. Load only indicators from people you trust.";

    /// <summary>Przestrzenie nazw, których kod wskaźnika nie może używać (prefiksy).</summary>
    private static readonly string[] Banned =
    [
        "System.IO", "System.Net", "System.Reflection", "System.Diagnostics", "System.Runtime.InteropServices", "System.Runtime.Loader",
        "System.Threading", "System.Security", "System.Resources", "System.CodeDom", "Microsoft.Win32", "Microsoft.CodeAnalysis",
    ];

    /// <summary>Pojedyncze typy z System, które dają dostęp do procesu/środowiska.</summary>
    private static readonly HashSet<string> BannedTypes = ["System.Environment", "System.AppDomain", "System.Activator", "System.GC", "System.Type", "System.AppContext", "System.Console",
        "System.Runtime.CompilerServices.Unsafe", "System.Runtime.CompilerServices.RuntimeHelpers"];

    private static readonly ConcurrentDictionary<string, CompileResult> Mem = new();
    private static readonly Lazy<MetadataReference[]> Refs = new(BuildRefs);
    private static readonly StatementSyntax GuardStmt = SyntaxFactory.ParseStatement("global::VdReplay.Indicators.VdrGuard.Tick();");

    /// <summary>Limit czasu tworzenia egzemplarza przy odczycie opisu (ms).</summary>
    public static int InfoLimitMs { get; set; } = 1000;

    public static string Hash(string source) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ApiVersion + "\n" + Normalize(source)))).ToLowerInvariant()[..24];

    private static string Normalize(string s) => s.Replace("\r\n", "\n");

    /// <summary>Usuwa z kodu przeniesionego dyrektywy using TradingPlatform.* i System.Drawing (linia zostaje pusta, numeracja się nie zmienia).</summary>
    public static string PortFromQt(string source) =>
        Regex.Replace(source, @"^[ \t]*using[ \t]+(TradingPlatform(\.[A-Za-z0-9_]+)*|System\.Drawing)[ \t]*;", m => "// " + m.Value.Trim(), RegexOptions.Multiline);

    /// <summary>Kompiluje źródło (z cache, gdy ten sam skrót). <paramref name="cacheDir"/> = katalog na .dll (null = tylko pamięć).</summary>
    public static CompileResult Compile(string source, string? cacheDir = null)
    {
        var hash = Hash(source);
        if (Mem.TryGetValue(hash, out var hit)) return hit;
        var res = CompileCore(source, hash, cacheDir);
        Mem[hash] = res;
        return res;
    }

    /// <summary>Testy: czyści cache w pamięci.</summary>
    public static void ClearMemoryCache() => Mem.Clear();

    private static CompileResult CompileCore(string source, string hash, string? cacheDir)
    {
        // w cache są tylko .dll, które przeszły kompilację i kontrolę — bez ponownej analizy (szybki start apki)
        var dll = cacheDir is null ? null : Path.Combine(cacheDir, hash + ".dll");
        if (dll is not null && File.Exists(dll))
        {
            try { if (Load(File.ReadAllBytes(dll), hash) is { Ok: true } fast) return fast; }
            catch (IOException) { }
            catch (BadImageFormatException) { }
        }
        var text = PortFromQt(Normalize(source));
        var opts = new CSharpParseOptions(LanguageVersion.Latest);
        var tree = CSharpSyntaxTree.ParseText(text, opts, path: "indicator.cs", encoding: Encoding.UTF8);
        var compilation = Comp(hash, [tree, GlobalUsings(opts)]);
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree == tree || d.Severity == DiagnosticSeverity.Error && !d.Location.IsInSource)
            .Select(ToError).Distinct().Take(100).ToList();
        if (errors.Count > 0) return new(null, null, [.. errors, .. SyntaxNames(tree)], hash);

        var sec = SecurityCheck(tree, compilation.GetSemanticModel(tree));
        if (sec.Count > 0) return new(null, null, sec, hash);

        var types = FindIndicatorTypes(compilation, tree);
        if (types.Count == 0) return new(null, null, [new CompileError(0, 0, "No indicator found: add a public class that derives from Indicator (public class MyIndicator : Indicator).")], hash);
        if (types.Count > 1) return new(null, null, [new CompileError(0, 0, "One file = one indicator: found " + string.Join(", ", types) + ".")], hash);

        // emisja z wstawionym strażnikiem czasu (błędy pokazujemy z oryginału, numeracja linii się zgadza)
        var guarded = tree.WithRootAndOptions(new GuardRewriter().Visit(tree.GetRoot()), opts);
        using var ms = new MemoryStream();
        var emit = Comp(hash, [guarded, GlobalUsings(opts)]).Emit(ms, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded));
        if (!emit.Success)
            return new(null, null, emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => new CompileError(0, 0, "Internal: " + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))).Take(20).ToList(), hash);
        var bytes = ms.ToArray();
        var res = Load(bytes, hash, types[0]);
        if (res.Ok && dll is not null) { try { Directory.CreateDirectory(cacheDir!); File.WriteAllBytes(dll, bytes); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        return res;
    }

    private static CompileResult Load(byte[] bytes, string hash, string? typeName = null)
    {
        var alc = new AssemblyLoadContext("vdr-indicator-" + hash, isCollectible: true);
        var asm = alc.LoadFromStream(new MemoryStream(bytes));
        var type = typeName is not null ? asm.GetType(typeName) : asm.GetExportedTypes().FirstOrDefault(t => t.IsSubclassOf(typeof(Indicator)) && !t.IsAbstract);
        if (type is null) return new(null, null, [new CompileError(0, 0, "Internal: compiled type not found.")], hash);
        try
        {
            var info = ReadInfo(type);
            return new(type, info, [], hash);
        }
        catch (Exception ex)
        {
            return new(null, null, [new CompileError(0, 0, "The indicator failed when created: " + Inner(ex).Message)], hash);
        }
    }

    internal static Exception Inner(Exception ex) => ex is TargetInvocationException { InnerException: { } i } ? Inner(i) : ex;

    private static CSharpCompilation Comp(string hash, SyntaxTree[] trees) =>
        CSharpCompilation.Create("VdrIndicator_" + hash, trees, Refs.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, allowUnsafe: false,
                nullableContextOptions: NullableContextOptions.Disable));

    private static SyntaxTree GlobalUsings(CSharpParseOptions o) => CSharpSyntaxTree.ParseText(
        "global using System; global using System.Linq; global using System.Collections.Generic; global using VdReplay.Indicators;", o, path: "usings.cs", encoding: Encoding.UTF8);

    private static CompileError ToError(Diagnostic d)
    {
        var p = d.Location.GetLineSpan().StartLinePosition;
        return d.Location.IsInSource && d.Location.SourceTree?.FilePath == "indicator.cs"
            ? new CompileError(p.Line + 1, p.Character + 1, d.Id + ": " + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            : new CompileError(0, 0, d.Id + ": " + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Referencje: tylko podstawowe biblioteki .NET (z zaufanej listy procesu) i VdReplay.Core (z niej wolno używać tylko VdReplay.Indicators).</summary>
    private static MetadataReference[] BuildRefs()
    {
        var want = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "System.Runtime", "System.Private.CoreLib", "System.Linq", "System.Collections", "System.Runtime.Extensions", "netstandard" };
        var tpa = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var list = tpa.Where(p => want.Contains(Path.GetFileNameWithoutExtension(p))).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        if (list.Count == 0) list.Add(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        list.Add(MetadataReference.CreateFromFile(typeof(VdReplay.Indicators.Indicator).Assembly.Location));
        return [.. list];
    }

    private static List<string> FindIndicatorTypes(CSharpCompilation c, SyntaxTree tree)
    {
        var model = c.GetSemanticModel(tree);
        var baseType = c.GetTypeByMetadataName("VdReplay.Indicators.Indicator");
        var res = new List<string>();
        foreach (var cls in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(cls) is not INamedTypeSymbol s || s.IsAbstract || s.DeclaredAccessibility != Accessibility.Public) continue;
            for (var b = s.BaseType; b is not null; b = b.BaseType)
                if (SymbolEqualityComparer.Default.Equals(b, baseType)) { res.Add(s.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "")); break; }
        }
        return res;
    }

    // ───────────────────────── kontrola bezpieczeństwa ─────────────────────────

    /// <summary>
    /// Odrzuca kod używający System.IO, System.Net, System.Diagnostics(.Process), System.Reflection, DllImport, unsafe (i pokrewnych: wątki, środowisko procesu,
    /// interop, ładowanie kodu) oraz czegokolwiek z VdReplay.Core poza API wskaźników. Sprawdza i składnię, i to, do czego naprawdę odwołuje się każda nazwa.
    /// </summary>
    public static List<CompileError> SecurityCheck(SyntaxTree tree, SemanticModel model)
    {
        var errs = new List<CompileError>();
        void Add(SyntaxNode n, string msg)
        {
            var p = n.GetLocation().GetLineSpan().StartLinePosition;
            if (errs.Count < 50 && !errs.Any(e => e.Line == p.Line + 1 && e.Message == msg)) errs.Add(new CompileError(p.Line + 1, p.Character + 1, msg, true));
        }
        var root = tree.GetRoot();
        foreach (var tok in root.DescendantTokens())
        {
            if (tok.IsKind(SyntaxKind.UnsafeKeyword)) Add(tok.Parent!, "Not allowed in indicators: unsafe code.");
            else if (tok.IsKind(SyntaxKind.ExternKeyword) && tok.Parent is not ExternAliasDirectiveSyntax) Add(tok.Parent!, "Not allowed in indicators: extern (native code).");
            else if (tok.IsKind(SyntaxKind.ExternKeyword)) Add(tok.Parent!, "Not allowed in indicators: extern alias.");
        }
        foreach (var n in root.DescendantNodes())
        {
            switch (n)
            {
                case AttributeSyntax a when a.Name.ToString() is var an && (an.Contains("DllImport") || an.Contains("LibraryImport") || an.Contains("UnmanagedCallersOnly") || an.Contains("ModuleInitializer")):
                    Add(a, "Not allowed in indicators: " + an + " (native code / load-time hooks)."); break;
                case UsingDirectiveSyntax u when u.Name is { } un && IsBanned(un.ToString()):
                    Add(u, "Not allowed in indicators: using " + un + "."); break;
                case FunctionPointerTypeSyntax or PointerTypeSyntax:
                    Add(n, "Not allowed in indicators: pointers."); break;
                case IdentifierNameSyntax or GenericNameSyntax or QualifiedNameSyntax or MemberAccessExpressionSyntax or ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax or InvocationExpressionSyntax:
                    {
                        var si = model.GetSymbolInfo(n);
                        var sym = si.Symbol ?? si.CandidateSymbols.FirstOrDefault();
                        if (sym is not null && BannedSymbol(sym) is { } why) Add(n, "Not allowed in indicators: " + why + ".");
                        else if (n is ExpressionSyntax e && model.GetTypeInfo(e).Type is { } t && BannedType(t) is { } why2) Add(n, "Not allowed in indicators: " + why2 + ".");
                        break;
                    }
            }
        }
        return errs;
    }

    /// <summary>Same nazwy w kodzie (gdy kompilacja i tak się nie udała, np. typ spoza referencji): System.Net.Http.HttpClient → komunikat o zakazie zamiast „brak typu”.</summary>
    private static List<CompileError> SyntaxNames(SyntaxTree tree)
    {
        var errs = new List<CompileError>();
        foreach (var n in tree.GetRoot().DescendantNodes())
        {
            if (n is not (QualifiedNameSyntax or MemberAccessExpressionSyntax) || n.Parent is QualifiedNameSyntax or MemberAccessExpressionSyntax) continue;
            var text = Regex.Replace(n.ToString(), @"\s+", "");
            var parts = text.Split('.');
            for (var k = parts.Length - 1; k >= 2; k--)
            {
                var prefix = string.Join('.', parts.Take(k));
                if (!IsBanned(prefix)) continue;
                var p = n.GetLocation().GetLineSpan().StartLinePosition;
                errs.Add(new CompileError(p.Line + 1, p.Character + 1, "Not allowed in indicators: " + prefix + ".", true));
                break;
            }
            if (errs.Count >= 20) break;
        }
        return errs;
    }

    private static bool IsBanned(string ns)
    {
        ns = ns.Replace("global::", "");
        if (ns.StartsWith("VdReplay", StringComparison.Ordinal) && ns != "VdReplay.Indicators" && !ns.StartsWith("VdReplay.Indicators.", StringComparison.Ordinal)) return true;
        return Banned.Any(b => ns == b || ns.StartsWith(b + ".", StringComparison.Ordinal)) || BannedTypes.Contains(ns);
    }

    private static string? BannedType(ITypeSymbol t)
    {
        if (t is IArrayTypeSymbol at) return BannedType(at.ElementType);
        if (t is IPointerTypeSymbol or IFunctionPointerTypeSymbol) return "pointers";
        if (t.TypeKind == TypeKind.Dynamic) return "dynamic";
        var full = t.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "");
        var ns = t.ContainingNamespace?.ToDisplayString() ?? "";
        if (t.ContainingAssembly?.Name == "VdReplay.Core" && ns != "VdReplay.Indicators") return full;
        if (IsBanned(ns) || BannedTypes.Contains(StripGeneric(full))) return full;
        if (t is INamedTypeSymbol nt) foreach (var a in nt.TypeArguments) if (BannedType(a) is { } w) return w;
        return null;
    }

    private static string StripGeneric(string s) { var i = s.IndexOf('<'); return i < 0 ? s : s[..i]; }

    private static string? BannedSymbol(ISymbol s)
    {
        if (s is INamespaceSymbol ns) return IsBanned(ns.ToDisplayString()) ? ns.ToDisplayString() : null;
        if (s is ITypeSymbol t) return BannedType(t);
        if (s.ContainingType is { } ct && BannedType(ct) is { } w) return w;
        ITypeSymbol? ret = s switch { IMethodSymbol m => m.ReturnType, IPropertySymbol p => p.Type, IFieldSymbol f => f.Type, IEventSymbol e => e.Type, _ => null };
        if (ret is not null && BannedType(ret) is { } w2) return w2;
        // GetType() daje System.Type — dostęp do refleksji
        if (s is IMethodSymbol { Name: "GetType" or "MemberwiseClone" }) return "GetType/reflection";
        return null;
    }

    // ───────────────────────── strażnik czasu ─────────────────────────

    /// <summary>Wstawia VdrGuard.Tick() na początku ciała każdej pętli, metody, konstruktora, akcesora, funkcji lokalnej i lambdy (z blokiem) oraz przed goto.</summary>
    private sealed class GuardRewriter : CSharpSyntaxRewriter
    {
        private static BlockSyntax Guarded(StatementSyntax body) => body is BlockSyntax b
            ? b.WithStatements(b.Statements.Insert(0, GuardStmt))
            : SyntaxFactory.Block(GuardStmt, body);

        private static BlockSyntax? G(BlockSyntax? b) => b is null ? null : b.WithStatements(b.Statements.Insert(0, GuardStmt));

        public override SyntaxNode? VisitWhileStatement(WhileStatementSyntax node) { var n = (WhileStatementSyntax)base.VisitWhileStatement(node)!; return n.WithStatement(Guarded(n.Statement)); }
        public override SyntaxNode? VisitDoStatement(DoStatementSyntax node) { var n = (DoStatementSyntax)base.VisitDoStatement(node)!; return n.WithStatement(Guarded(n.Statement)); }
        public override SyntaxNode? VisitForStatement(ForStatementSyntax node) { var n = (ForStatementSyntax)base.VisitForStatement(node)!; return n.WithStatement(Guarded(n.Statement)); }
        public override SyntaxNode? VisitForEachStatement(ForEachStatementSyntax node) { var n = (ForEachStatementSyntax)base.VisitForEachStatement(node)!; return n.WithStatement(Guarded(n.Statement)); }
        public override SyntaxNode? VisitForEachVariableStatement(ForEachVariableStatementSyntax node) { var n = (ForEachVariableStatementSyntax)base.VisitForEachVariableStatement(node)!; return n.WithStatement(Guarded(n.Statement)); }
        public override SyntaxNode? VisitGotoStatement(GotoStatementSyntax node) => SyntaxFactory.Block(GuardStmt, node);
        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node) { var n = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!; return n.WithBody(G(n.Body)); }
        public override SyntaxNode? VisitConstructorDeclaration(ConstructorDeclarationSyntax node) { var n = (ConstructorDeclarationSyntax)base.VisitConstructorDeclaration(node)!; return n.WithBody(G(n.Body)); }
        public override SyntaxNode? VisitOperatorDeclaration(OperatorDeclarationSyntax node) { var n = (OperatorDeclarationSyntax)base.VisitOperatorDeclaration(node)!; return n.WithBody(G(n.Body)); }
        public override SyntaxNode? VisitConversionOperatorDeclaration(ConversionOperatorDeclarationSyntax node) { var n = (ConversionOperatorDeclarationSyntax)base.VisitConversionOperatorDeclaration(node)!; return n.WithBody(G(n.Body)); }
        public override SyntaxNode? VisitAccessorDeclaration(AccessorDeclarationSyntax node) { var n = (AccessorDeclarationSyntax)base.VisitAccessorDeclaration(node)!; return n.WithBody(G(n.Body)); }
        public override SyntaxNode? VisitLocalFunctionStatement(LocalFunctionStatementSyntax node) { var n = (LocalFunctionStatementSyntax)base.VisitLocalFunctionStatement(node)!; return n.WithBody(G(n.Body)); }
        public override SyntaxNode? VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node) { var n = (ParenthesizedLambdaExpressionSyntax)base.VisitParenthesizedLambdaExpression(node)!; return n.Block is null ? n : n.WithBlock(G(n.Block)); }
        public override SyntaxNode? VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node) { var n = (SimpleLambdaExpressionSyntax)base.VisitSimpleLambdaExpression(node)!; return n.Block is null ? n : n.WithBlock(G(n.Block)); }
        public override SyntaxNode? VisitAnonymousMethodExpression(AnonymousMethodExpressionSyntax node) { var n = (AnonymousMethodExpressionSyntax)base.VisitAnonymousMethodExpression(node)!; return n.WithBlock(G(n.Block)!); }
    }

    // ───────────────────────── opis wskaźnika ─────────────────────────

    internal static Indicator Create(Type t, int limitMs)
    {
        VdrGuard.Begin(limitMs);
        try { return (Indicator)Activator.CreateInstance(t)!; }
        finally { VdrGuard.End(); }
    }

    private static IndicatorInfo ReadInfo(Type t)
    {
        var ind = Create(t, InfoLimitMs);
        var inputs = new List<InputInfo>();
        foreach (var m in InputMembers(t))
        {
            var a = m.GetCustomAttribute<InputParameterAttribute>()!;
            var type = MemberType(m);
            var kind = type == typeof(int) ? "int" : type == typeof(double) || type == typeof(float) || type == typeof(decimal) ? "double" : type == typeof(bool) ? "bool"
                : type == typeof(string) ? "string" : type.IsEnum ? "enum" : null;
            if (kind is null) continue;
            var def = CustomInputs.Format(Get(m, ind));
            var variants = new List<(string, string)>();
            if (a.Variants is { Length: >= 2 } v)
                for (var i = 0; i + 1 < v.Length; i += 2) variants.Add((v[i]?.ToString() ?? "", CustomInputs.Format(v[i + 1])));
            var enums = type.IsEnum ? Enum.GetNames(type) : [];
            inputs.Add(new InputInfo(m.Name, string.IsNullOrWhiteSpace(a.Name) ? m.Name : a.Name, kind, a.SortIndex, a.Minimum, a.Maximum, a.Increment, a.DecimalPlaces, def, variants, enums));
        }
        inputs = [.. inputs.OrderBy(i => i.SortIndex)];
        return new IndicatorInfo(string.IsNullOrWhiteSpace(ind.Name) ? t.Name : ind.Name, ind.Description, ind.SeparateWindow,
            ind.LinesSeries.Select(l => new LineInfo(l.Name, l.Color, l.Width, l.Style)).ToList(),
            ind.LinesLevels.Select(l => new LevelInfo(l.Level, l.Name, l.Color, l.Width, l.Style)).ToList(), inputs);
    }

    internal static IEnumerable<MemberInfo> InputMembers(Type t) =>
        t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(m => m is FieldInfo or PropertyInfo { CanWrite: true } && m.GetCustomAttribute<InputParameterAttribute>() is not null);

    internal static Type MemberType(MemberInfo m) => m is FieldInfo f ? f.FieldType : ((PropertyInfo)m).PropertyType;
    internal static object? Get(MemberInfo m, object o) => m is FieldInfo f ? f.GetValue(o) : ((PropertyInfo)m).GetValue(o);
    internal static void Set(MemberInfo m, object o, object? v) { if (m is FieldInfo f) f.SetValue(o, v); else ((PropertyInfo)m).SetValue(o, v); }
}
