using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

// Decision 0058 phase 2: namespace folders under the source root and the package roots, whole-program resolution.
internal static partial class AloeModuleResolver
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Loads the entry file and every file of the user namespaces it reaches (imports, fully qualified names and the
    /// entry's own namespace), then resolves them as one program. Root 0 is the source root; each package root is a
    /// separate package for `internal`.
    /// </summary>
    public static List<AloeToken> ResolveFiles(string entryPath, string sourceRoot, IReadOnlyList<string> packageRoots,
        out IReadOnlyDictionary<string, string> standardNames, out IReadOnlyDictionary<string, int> packages,
        IReadOnlyDictionary<string, string>? sourceTexts = null, IDictionary<string, string>? pathsByLogicalPath = null, bool checkOnly = false,
        ICollection<(AloeToken Token, string InternalName)>? references = null)
    {
        var entry = Path.GetFullPath(entryPath);
        if (sourceTexts?.ContainsKey(entry) != true && !File.Exists(entry))
            throw new AloeCompileException($"Source file not found: {entry}");
        var roots = new List<string>();
        foreach (var root in packageRoots.Prepend(sourceRoot))
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (!Directory.Exists(full))
                throw new AloeCompileException($"Source root not found: {full}");
            if (roots.Contains(full, PathComparer))
                throw new AloeCompileException($"Source root is given more than once: {full}");
            roots.Add(full);
        }

        var headers = new List<FileHeader>();
        var loaded = new HashSet<string>(PathComparer) { entry };
        var queue = new Queue<(string Path, int Package, string? Namespace)>();
        var searched = new Dictionary<string, bool>(StringComparer.Ordinal);
        queue.Enqueue((entry, 0, null));

        bool Request(string ns, AloeToken token, bool required)
        {
            if (ns == AloeNamespace || ns.StartsWith(AloeNamespace + ".", StringComparison.Ordinal))
                return false; // the standard library is never searched as files
            if (!searched.TryGetValue(ns, out var found))
            {
                var files = FindNamespaceFiles(ns, roots, token);
                searched.Add(ns, found = files.Count > 0);
                foreach (var file in files)
                    if (loaded.Add(file.Path))
                        queue.Enqueue((file.Path, file.Package, ns));
            }
            if (!found && required)
                throw Error(token, $"Namespace '{ns}' does not exist: no folder '{ns.Replace('.', '/')}' with .aloe files under the source root or a package root.");
            return found;
        }

        while (queue.TryDequeue(out var item))
        {
            var logicalPath = LogicalPath(item.Path, roots[item.Package]);
            pathsByLogicalPath?.TryAdd(logicalPath, item.Path);
            var header = ReadHeader(new SourceFile(ReadTokens(item.Path, logicalPath, sourceTexts), item.Package, IsEntry: headers.Count == 0));
            if (item.Namespace != null && header.Namespace != item.Namespace)
                throw new AloeCompileException(
                    $"{logicalPath} is in the folder of namespace '{item.Namespace}' but declares " +
                    (header.Namespace == null ? "no namespace." : $"namespace '{header.Namespace}'."));
            headers.Add(header);

            if (header.Namespace != null)
                Request(header.Namespace, header.Tokens[0], required: false);
            foreach (var import in header.Imports)
                Request(string.Join('.', import.Segments.Take(import.Segments.Count - 1)), import.SegmentTokens[0], required: true);
            RequestQualifiedNames(header, Request);
        }

        return ResolveProgram(headers, multiFile: true, out standardNames, out packages, checkOnly, references);
    }

    // A dotted chain a.b.c may name a symbol of a namespace folder; the longest existing prefix is loaded.
    private static void RequestQualifiedNames(FileHeader header, Func<string, AloeToken, bool, bool> request)
    {
        var tokens = header.Tokens;
        for (var index = header.BodyStart; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind != TokenKind.Identifier || index > 0 && tokens[index - 1].Kind == TokenKind.Dot ||
                !NamespaceSegment.IsMatch(token.Lexeme))
                continue;
            var segments = new List<string> { token.Lexeme };
            for (var i = index; i + 2 < tokens.Count && tokens[i + 1].Kind == TokenKind.Dot && tokens[i + 2].Kind == TokenKind.Identifier; i += 2)
                segments.Add(tokens[i + 2].Lexeme);
            for (var count = segments.Count - 1; count >= 1; count--)
            {
                if (!segments.Take(count).All(NamespaceSegment.IsMatch))
                    continue;
                if (request(string.Join('.', segments.Take(count)), token, false))
                    break;
            }
        }
    }

    private static List<(string Path, int Package)> FindNamespaceFiles(string ns, List<string> roots, AloeToken token)
    {
        var result = new List<(string Path, int Package)>();
        int? foundIn = null;
        for (var package = 0; package < roots.Count; package++)
        {
            var folder = Path.Combine([roots[package], .. ns.Split('.')]);
            if (!Directory.Exists(folder))
                continue;
            var files = Directory.GetFiles(folder)
                .Where(path => string.Equals(Path.GetExtension(path), ".aloe", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFullPath)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();
            if (files.Count == 0)
                continue;
            if (foundIn is { } other)
                throw Error(token, $"Namespace '{ns}' is found under more than one root: {roots[other]} and {roots[package]}.");
            foundIn = package;
            result.AddRange(files.Select(path => (path, package)));
        }
        return result;
    }

    private static List<AloeToken> ReadTokens(string path, string logicalPath, IReadOnlyDictionary<string, string>? sourceTexts)
    {
        List<AloeToken> tokens;
        try
        {
            tokens = AloeLexer.Parse(sourceTexts?.GetValueOrDefault(path) ?? File.ReadAllText(path));
        }
        catch (AloeCompileException ex)
        {
            throw new AloeCompileException($"{logicalPath}: {ex.Message}");
        }
        return tokens.Select(token => new AloeToken(token.Kind, token.Lexeme, token.Position, token.Line, token.Column, logicalPath)).ToList();
    }

    // Decision 0060 logical path: relative to its root with '/' separators; a file outside the root uses its name.
    private static string LogicalPath(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            relative = Path.GetFileName(path);
        return relative.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
    }
}
