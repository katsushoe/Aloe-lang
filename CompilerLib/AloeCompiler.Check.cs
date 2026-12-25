using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

/// <summary>One error or warning of <see cref="AloeCompiler.CheckFile"/>.</summary>
/// <param name="Path">Full path of the source file.</param>
/// <param name="Line">1-based line.</param>
/// <param name="Column">1-based column in UTF-16 units.</param>
/// <param name="Code">The warning code; null for an error.</param>
public sealed record AloeDiagnostic(bool IsWarning, string Message, string Path, int Line, int Column, string? Code = null);

public sealed partial class AloeSourceOptions
{
    /// <summary>
    /// The source root that a file implies: its folder without the folders of its namespace (decision 0058 phase 2),
    /// or its folder when it declares no namespace or lies elsewhere.
    /// </summary>
    public static string FindSourceRoot(string path, string text)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var tokens = AloeLexer.Parse(text);
        if (tokens[0].Lexeme != "namespace") return folder;
        var segments = tokens.Skip(1).TakeWhile(token => token.Kind is TokenKind.Identifier or TokenKind.Dot)
            .Where(token => token.Kind == TokenKind.Identifier).Select(token => token.Lexeme).Reverse();
        string? root = folder;
        foreach (var segment in segments)
        {
            if (root == null || Path.GetFileName(root) != segment) return folder;
            root = Path.GetDirectoryName(root);
        }
        return root ?? folder;
    }
}

public sealed partial class AloeCompiler
{
    private const int MaxCheckErrors = 50;

    /// <summary>
    /// Decision 0111: checks a file and the files it reaches like <see cref="CompileFiles"/>, without building a module.
    /// A file without main is accepted. An error in a declaration ends the check; errors in function bodies are reported
    /// once per function: the program is compiled again without the failed body, so no state of the failure is left.
    /// </summary>
    public IReadOnlyList<AloeDiagnostic> CheckFile(string entryPath, AloeSourceOptions? options = null) => AnalyzeFile(entryPath, options).Diagnostics;

    /// <summary><see cref="CheckFile"/>, and answers to what the names in the files refer to (decision 0112).</summary>
    public AloeFileAnalysis AnalyzeFile(string entryPath, AloeSourceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entryPath);
        var entry = Path.GetFullPath(entryPath);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new List<AloeDiagnostic>();
        var warnings = StartWarnings();
        var skipped = new HashSet<int>();
        var symbols = new SymbolRecorder();
        List<AloeToken>? tokens = null;
        Parser? parser = null;

        AloeDiagnostic At(string? logicalPath, int line, int column, string message, string? code = null)
            => new(code != null, message, logicalPath == null ? entry : paths.GetValueOrDefault(logicalPath, entry),
                Math.Max(line, 1), Math.Max(column, 1), code);

        void Add(Exception exception, AloeToken? fallback)
        {
            var token = (exception as AloeCompileException)?.Token ?? fallback;
            var message = exception switch
            {
                AloeCompileException error => error.Description,
                IOException or UnauthorizedAccessException => exception.Message,
                _ => $"Internal compiler error: {exception.Message}" // a source that is being typed must not stop the editor
            };
            result.Add(At(token?.SourcePath, token?.Line ?? 1, token?.Column ?? 1, message));
        }

        try
        {
            tokens = ResolveFiles(entry, options, out var standardNames, out var packages, paths, checkOnly: true, symbols.References);
            while (result.Count < MaxCheckErrors)
            {
                parser = new Parser(tokens)
                {
                    SourcePathValue = SourcePath, DebugBuildValue = DebugBuild, StandardNamesValue = standardNames, PackagesValue = packages,
                    WarningSink = warnings = StartWarnings(), CheckOnlyValue = true, SkippedBodiesValue = skipped, SymbolsValue = symbols
                };
                try
                {
                    parser.CompileProgram();
                    break;
                }
                catch (Exception exception)
                {
                    parser.CloseSymbolScopes();
                    var body = parser.CurrentBodyStart;
                    Add(exception, body is { } start ? tokens[Math.Min(start, tokens.Count - 1)] : null);
                    if (body == null || !skipped.Add(body.Value)) break;
                }
            }
        }
        catch (Exception exception)
        {
            Add(exception, null);
        }

        // An unmatched bracket or an unclosed string is the cause of the other errors, and its own place is more useful.
        if (result.Count > 0 && FindStructureError(result[0].Path, options) is { } structure)
            result = [new AloeDiagnostic(false, structure.Description!, result[0].Path, structure.Token!.Line, structure.Token.Column)];
        else
            result.AddRange(warnings.Select(warning => At(warning.SourcePath, warning.Line, warning.Column, warning.Message, warning.Code)));

        var index = new Lazy<SymbolIndex?>(() => tokens == null ? null : new SymbolIndex(tokens, symbols, parser, paths, options?.SourceTexts));
        return new AloeFileAnalysis(result, (path, line, column) => index.Value?.Find(path, line, column));
    }

    private static AloeFormatException? FindStructureError(string path, AloeSourceOptions? options)
    {
        try
        {
            return AloeFormatter.FindStructureError(options?.SourceTexts?.GetValueOrDefault(path) ?? File.ReadAllText(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed partial class Parser
    {
        /// <summary>Decision 0111: only errors and warnings are wanted; main is not required and no module is built.</summary>
        public bool CheckOnlyValue { get; init; }

        /// <summary>Decision 0111: body positions of the functions that already failed.</summary>
        public IReadOnlySet<int>? SkippedBodiesValue { get; init; }

        public int? CurrentBodyStart => _currentFunction?.BodyStart;
    }
}
