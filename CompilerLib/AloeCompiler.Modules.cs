using Aloe.CommonLib;

namespace Aloe.CompilerLib;

/// <summary>Decision 0058 phase 2: where the files of user namespaces are searched.</summary>
public sealed partial class AloeSourceOptions
{
    /// <summary>Folder that maps namespaces to folders (app.util -> &lt;root&gt;/app/util/*.aloe); defaults to the entry file's folder.</summary>
    public string? SourceRoot { get; init; }

    /// <summary>Source roots of local dependency packages; each root is a separate package for <c>internal</c>.</summary>
    public IReadOnlyList<string> PackageRoots { get; init; } = Array.Empty<string>();

    /// <summary>Texts that replace the contents of files, by full path (unsaved editor buffers, decision 0111).</summary>
    public IReadOnlyDictionary<string, string>? SourceTexts { get; init; }
}

public sealed partial class AloeCompiler
{
    /// <summary>
    /// Decision 0058 phase 2: compiles the entry file and every file of the user namespaces it reaches into one module.
    /// Each token keeps its file's logical path (relative to its root, '/' separators) for diagnostics and __FILE__.
    /// </summary>
    public Module CompileFiles(string entryPath, AloeSourceOptions? options = null)
    {
        var tokens = ResolveFiles(entryPath, options, out var standardNames, out var packages);
        return new Parser(tokens) { SourcePathValue = SourcePath, DebugBuildValue = DebugBuild, StandardNamesValue = standardNames, PackagesValue = packages, WarningSink = StartWarnings() }.CompileProgram();
    }

    /// <summary>Multi-file form of <see cref="CompileForWasm"/>.</summary>
    public Module CompileFilesForWasm(string entryPath, AloeSourceOptions? options = null)
    {
        var tokens = ResolveFiles(entryPath, options, out var standardNames, out var packages);
        return new Parser(tokens, forWasm: true) { SourcePathValue = SourcePath, DebugBuildValue = DebugBuild, StandardNamesValue = standardNames, PackagesValue = packages, WarningSink = StartWarnings() }.CompileProgram();
    }

    private static List<Lexer.AloeToken> ResolveFiles(string entryPath, AloeSourceOptions? options,
        out IReadOnlyDictionary<string, string> standardNames, out IReadOnlyDictionary<string, int> packages,
        IDictionary<string, string>? pathsByLogicalPath = null, bool checkOnly = false,
        ICollection<(Lexer.AloeToken Token, string InternalName)>? references = null)
    {
        ArgumentNullException.ThrowIfNull(entryPath);
        var entry = Path.GetFullPath(entryPath);
        var sourceRoot = options?.SourceRoot ?? Path.GetDirectoryName(entry) ?? Environment.CurrentDirectory;
        return AloeModuleResolver.ResolveFiles(entry, sourceRoot, options?.PackageRoots ?? Array.Empty<string>(), out standardNames, out packages,
            options?.SourceTexts, pathsByLogicalPath, checkOnly, references);
    }
}
