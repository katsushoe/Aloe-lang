using System.Text.RegularExpressions;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

/// <summary>What the resolver knows about names and does not leave in its result; for questions of an editor.</summary>
internal sealed class AloeResolvedNames
{
    /// <summary>Decision 0112: names of imports and qualified names, and their internal names.</summary>
    public List<(AloeToken Token, string InternalName)> References { get; } = new();

    /// <summary>Decision 0113: the declarations that the entry file can use by a simple name.</summary>
    public Dictionary<string, (string InternalName, string Namespace)> Visible { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Decision 0058: `namespace` declarations, imports (one symbol, wildcard, alias), fully qualified names and the
/// resolution order local -> current namespace -> single/alias import -> wildcard import -> implicit aloe / aloe.system.
/// Phase 1 resolves a single file against the standard library; phase 2 (AloeModuleResolver.Files.cs) loads the
/// files of user namespaces and resolves them together. Runs on the token streams before parsing and rewrites every
/// resolved reference to the compiler's internal name, so the parser keeps a single flat symbol space.
/// </summary>
internal static partial class AloeModuleResolver
{
    private const string AloeNamespace = "aloe";
    private const string SystemNamespace = "aloe.system";
    private const string LogNamespace = "aloe.log";
    private const string DefaultNamespace = "";

    // Decision 0058 item 7: the standard library is a symbol table built into the compiler.
    private static readonly Dictionary<string, HashSet<string>> StandardNamespaces = new(StringComparer.Ordinal)
    {
        [AloeNamespace] = new(StringComparer.Ordinal)
        {
            "ALOE_VERSION", "ALOE_MAJOR_VERSION", "ALOE_MINOR_VERSION", "ALOE_RELEASE_VERSION", "ALOE_DEBUG",
            "ALOE_INT_MIN", "ALOE_INT_MAX", "ALOE_FLOAT_MIN", "ALOE_FLOAT_MAX", "ALOE_EOL",
            "ALOE_OS", "ALOE_TARGET", "ALOE_BINDIR", "ALOE_PLUGINDIR", "ALOE_DIR_SEPARATOR", "ALOE_MAX_PATHLEN"
        },
        [SystemNamespace] = new(StringComparer.Ordinal) { "print", "tick", "set_error_handler", "clear_error_handler", "exit",
            "to_int", "to_float", "to_byte", "to_char", "to_decimal" },
        [LogNamespace] = new(StringComparer.Ordinal) { "LogLevel", "log", "log_ex" }
    };

    // Symbols of these namespaces resolve without import (stage 5).
    private static readonly HashSet<string> ImplicitNamespaces = new(StringComparer.Ordinal) { AloeNamespace, SystemNamespace };

    // Standard declarations written in Aloe; $NAME$ is the internal name.
    private static readonly Dictionary<(string Namespace, string Name), string> Preludes = new()
    {
        [(LogNamespace, "LogLevel")] =
            "bitfield enum $NAME$ { None = 0, Fatal = 1, Error = 2, Warn = 4, Info = 8, Debug = 16, Trace = 32, " +
            "All = Fatal | Error | Warn | Info | Debug | Trace }"
    };

    private static readonly HashSet<string> TopLevelDeclarationKeywords = new(StringComparer.Ordinal)
        { "function", "class", "struct", "enum", "interface", "task", "exception", "trait", "const" };

    // Keywords that may follow `internal` before the declaration keyword.
    private static readonly HashSet<string> DeclarationModifierKeywords = new(StringComparer.Ordinal)
        { "public", "private", "protected", "static", "abstract", "sealed", "async", "readonly", "bitfield" };

    // An identifier right after one of these declares a name; it is never a reference.
    private static readonly HashSet<string> DeclarationKeywords = new(StringComparer.Ordinal)
        { "function", "class", "struct", "enum", "interface", "task", "exception", "trait", "var", "let", "const", "field", "method", "property" };

    // Member declarations: their names are visible to the bare references inside the enclosing body.
    private static readonly HashSet<string> MemberDeclarationKeywords = new(StringComparer.Ordinal) { "field", "method", "property" };

    private static readonly Regex NamespaceSegment = new("^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant);

    private readonly record struct Target(string Namespace, string Name);

    /// <summary>One source file of a compilation; <see cref="Package"/> 0 is the entry's source root.</summary>
    private sealed record SourceFile(List<AloeToken> Tokens, int Package, bool IsEntry);

    private sealed record ImportSpec(AloeToken ImportToken, List<string> Segments, List<AloeToken> SegmentTokens, AloeToken? Alias);

    private sealed record Declaration(AloeToken Token, bool IsInternal, bool IsType);

    private sealed class FileHeader
    {
        public required SourceFile File { get; init; }
        public required List<AloeToken> Tokens { get; init; }   // `internal` modifiers removed
        public string? Namespace { get; init; }
        public int BodyStart { get; init; }
        public required List<ImportSpec> Imports { get; init; }
        public required Dictionary<string, Declaration> Declarations { get; init; }
        public AloeToken? MainToken { get; init; }
        public string NamespaceKey => Namespace ?? DefaultNamespace;
    }

    private sealed record UserSymbol(string Namespace, string Name, string InternalName, bool IsInternal, int Package, bool IsType);

    private sealed class SymbolTable
    {
        // Namespace ("" is the default namespace) -> simple name -> symbol.
        public Dictionary<string, Dictionary<string, UserSymbol>> Namespaces { get; } = new(StringComparer.Ordinal);
        public HashSet<string> InternalNames { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, UserSymbol> ByInternalName { get; } = new(StringComparer.Ordinal);
        public bool MultiFile { get; init; }
    }

    public static List<AloeToken> Resolve(List<AloeToken> tokens) => Resolve(tokens, out _);

    /// <summary>Resolves one file; <paramref name="standardNames"/> maps each used standard-library symbol ("aloe.log.LogLevel") to its internal name.</summary>
    public static List<AloeToken> Resolve(List<AloeToken> tokens, out IReadOnlyDictionary<string, string> standardNames)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        return ResolveProgram([ReadHeader(new SourceFile(tokens, 0, IsEntry: true))], multiFile: false, out standardNames, out _);
    }

    private static FileHeader ReadHeader(SourceFile file)
    {
        var tokens = file.Tokens;
        // Decision 0132: the rest of the line is part of an unclosed literal, so later errors would name the wrong place.
        if (tokens.Find(token => token.Kind is TokenKind.StringLiteral or TokenKind.CharLiteral && !AloeFormatter.IsClosed(token)) is { } unclosed)
            throw Error(unclosed, AloeFormatter.UnclosedLiteral);
        var position = 0;
        string? currentNamespace = null;
        if (IsKeyword(tokens, 0, "namespace"))
        {
            var start = tokens[0];
            position = 1;
            var segments = ReadPath(tokens, ref position, allowWildcard: false, out var segmentTokens);
            foreach (var segment in segmentTokens)
                if (!NamespaceSegment.IsMatch(segment.Lexeme))
                    throw Error(segment, "Namespace names are lowercase ASCII letters, digits and '_' joined by '.'.");
            currentNamespace = string.Join('.', segments);
            if (currentNamespace == AloeNamespace || currentNamespace.StartsWith(AloeNamespace + ".", StringComparison.Ordinal))
                throw Error(start, "The aloe namespace is reserved for the standard library.");
            Expect(tokens, ref position, TokenKind.Semicolon, "Expected ';' after the namespace declaration.");
        }

        var imports = new List<ImportSpec>();
        while (IsKeyword(tokens, position, "import"))
        {
            var importToken = tokens[position++];
            var segments = ReadPath(tokens, ref position, allowWildcard: true, out var segmentTokens);
            if (segments.Count < 2)
                throw Error(importToken, "An import names a namespace and a symbol, or a namespace followed by '.*'.");
            AloeToken? alias = null;
            if (IsKeyword(tokens, position, "as"))
            {
                if (segments[^1] == "*")
                    throw Error(tokens[position], "A wildcard import cannot have an alias.");
                position++;
                alias = At(tokens, position++);
                if (alias.Kind != TokenKind.Identifier)
                    throw Error(alias, "Expected an alias name after 'as'.");
            }
            Expect(tokens, ref position, TokenKind.Semicolon, "Expected ';' after the import.");
            imports.Add(new ImportSpec(importToken, segments, segmentTokens, alias));
        }

        var body = CollectTopLevelDeclarations(tokens, position, out var declarations, out var mainToken);
        var stripped = new List<AloeToken>(tokens.Count);
        stripped.AddRange(tokens.Take(position));
        stripped.AddRange(body);
        return new FileHeader
        {
            File = file, Tokens = stripped, Namespace = currentNamespace, BodyStart = position,
            Imports = imports, Declarations = declarations, MainToken = mainToken
        };
    }

    // Top-level names (with decision 0058 item 6 `internal`), the entry `main`, and the body without `internal` tokens.
    private static List<AloeToken> CollectTopLevelDeclarations(List<AloeToken> tokens, int start,
        out Dictionary<string, Declaration> declarations, out AloeToken? mainToken)
    {
        declarations = new Dictionary<string, Declaration>(StringComparer.Ordinal);
        mainToken = null;
        var body = new List<AloeToken>(tokens.Count - start);
        var depth = 0;
        AloeToken? pendingInternal = null;
        for (var i = start; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var next = i + 1 < tokens.Count ? tokens[i + 1] : null;
            if (token.Kind == TokenKind.LBrace) depth++;
            else if (token.Kind == TokenKind.RBrace) depth--;
            else if (depth == 0 && token.Kind == TokenKind.Identifier && token.Lexeme == "internal" &&
                     next is { Kind: TokenKind.Keyword } &&
                     (TopLevelDeclarationKeywords.Contains(next.Lexeme) || DeclarationModifierKeywords.Contains(next.Lexeme)))
            {
                if (pendingInternal != null)
                    throw Error(token, "'internal' is repeated.");
                pendingInternal = token;
                continue;
            }
            else if (depth == 0 && TopLevelDeclarationKeywords.Contains(token.Lexeme) && next != null)
            {
                if (token.Lexeme == "function" && next is { Kind: TokenKind.Keyword, Lexeme: "main" })
                {
                    if (pendingInternal != null)
                        throw Error(pendingInternal, "main cannot be internal.");
                    mainToken = next;
                }
                else if (next.Kind == TokenKind.Identifier && !declarations.ContainsKey(next.Lexeme))
                    declarations.Add(next.Lexeme, new Declaration(next, pendingInternal != null, token.Lexeme is not ("function" or "filter" or "const")));
                else if (next.Kind == TokenKind.Identifier && pendingInternal != null)
                    declarations[next.Lexeme] = declarations[next.Lexeme] with { IsInternal = true };
                pendingInternal = null;
            }
            body.Add(token);
        }
        return body;
    }

    private static List<AloeToken> ResolveProgram(List<FileHeader> headers, bool multiFile, out IReadOnlyDictionary<string, string> standardNames,
        out IReadOnlyDictionary<string, int> packages, bool checkOnly = false, AloeResolvedNames? resolvedNames = null)
    {
        var entry = headers.Single(header => header.File.IsEntry);
        foreach (var header in headers)
            if (!header.File.IsEntry && header.MainToken != null && !(checkOnly && entry.MainToken == null))
                throw Error(header.MainToken, "Only the entry file can declare main.");

        var table = BuildSymbolTable(headers, entry.NamespaceKey, multiFile);
        var internalNames = new Dictionary<Target, string>();
        var output = new List<AloeToken>();
        foreach (var header in headers)
        {
            var resolved = ResolveFile(header, table, internalNames, resolvedNames);
            if (resolved.Count > 0 && resolved[^1].Kind == TokenKind.EndOfFile)
                resolved.RemoveAt(resolved.Count - 1);
            output.AddRange(resolved);
        }
        output.Add(entry.File.Tokens[^1].Kind == TokenKind.EndOfFile
            ? entry.File.Tokens[^1]
            : new AloeToken(TokenKind.EndOfFile, string.Empty, 0, 0, 0));

        AppendPreludes(output, internalNames);
        var names = internalNames.Where(pair => StandardNamespaces.ContainsKey(pair.Key.Namespace))
            .ToDictionary(pair => pair.Key.Namespace + "." + pair.Key.Name, pair => pair.Value, StringComparer.Ordinal);
        foreach (var header in headers)
            foreach (var (key, qualified) in QualifiedFilterNames(header))
                names.TryAdd(key, qualified);
        // Decision 0085: extern static methods bind by the namespace-qualified name of their class.
        foreach (var (internalName, symbol) in table.ByInternalName)
            names.TryAdd(AloeCompiler.QualifiedTypePrefix + internalName,
                symbol.Namespace == DefaultNamespace ? symbol.Name : symbol.Namespace + "." + symbol.Name);
        standardNames = names;
        // Decision 0084: same-package own permission needs the package of each user declaration.
        packages = table.ByInternalName.ToDictionary(pair => pair.Key, pair => pair.Value.Package, StringComparer.Ordinal);
        return output;
    }

    // Decision 0068: Error.filter carries a filter's fully qualified name; filters keep their spelling in the flat symbol space.
    private static IEnumerable<KeyValuePair<string, string>> QualifiedFilterNames(FileHeader header)
    {
        var depth = 0;
        for (var i = header.BodyStart; i + 1 < header.Tokens.Count; i++)
        {
            var token = header.Tokens[i];
            if (token.Kind == TokenKind.LBrace) depth++;
            else if (token.Kind == TokenKind.RBrace) depth--;
            else if (depth == 0 && token.Lexeme == "filter" && header.Tokens[i + 1].Kind == TokenKind.Identifier)
            {
                var name = header.Tokens[i + 1].Lexeme;
                yield return new(AloeCompiler.QualifiedNamePrefix + name,
                    header.NamespaceKey == DefaultNamespace ? name : header.NamespaceKey + "." + name);
            }
        }
    }

    // Declarations of the entry namespace keep their spelling; every other namespace's declaration becomes
    // <namespace with '_'>_<name>, so an unresolved bare name never reaches another namespace in the flat symbol space.
    private static SymbolTable BuildSymbolTable(List<FileHeader> headers, string entryNamespace, bool multiFile)
    {
        var declaredNames = new HashSet<string>(headers.SelectMany(header => header.Declarations.Keys), StringComparer.Ordinal);
        var table = new SymbolTable { MultiFile = multiFile };
        foreach (var header in headers)
        {
            if (!table.Namespaces.TryGetValue(header.NamespaceKey, out var symbols))
                table.Namespaces.Add(header.NamespaceKey, symbols = new Dictionary<string, UserSymbol>(StringComparer.Ordinal));
            foreach (var (name, declaration) in header.Declarations)
            {
                if (symbols.TryGetValue(name, out var existing))
                {
                    if (declaration.IsInternal && !existing.IsInternal)
                        symbols[name] = table.ByInternalName[existing.InternalName] = existing with { IsInternal = true };
                    continue; // the parser reports duplicate declarations
                }
                var internalName = header.NamespaceKey == entryNamespace
                    ? name
                    : header.NamespaceKey.Replace('.', '_') + "_" + name;
                if (internalName != name && declaredNames.Contains(internalName))
                    throw Error(declaration.Token,
                        $"'{name}' in namespace '{header.NamespaceKey}' needs the internal name '{internalName}', which is already declared.");
                var symbol = new UserSymbol(header.NamespaceKey, name, internalName, declaration.IsInternal, header.File.Package, declaration.IsType);
                symbols.Add(name, symbol);
                table.InternalNames.Add(internalName);
                table.ByInternalName[internalName] = symbol;
            }
        }
        return table;
    }

    private static List<AloeToken> ResolveFile(FileHeader header, SymbolTable table, Dictionary<Target, string> internalNames,
        AloeResolvedNames? resolvedNames)
    {
        var tokens = header.Tokens;
        var currentNamespace = header.Namespace;
        var current = table.Namespaces[header.NamespaceKey];
        var package = header.File.Package;

        bool NamespaceExists(string ns)
            => StandardNamespaces.ContainsKey(ns) || ns != DefaultNamespace && table.Namespaces.ContainsKey(ns);

        bool TryGetUserSymbol(string ns, string name, out UserSymbol symbol)
        {
            symbol = null!;
            return ns != DefaultNamespace && table.Namespaces.TryGetValue(ns, out var symbols) && symbols.TryGetValue(name, out symbol!);
        }

        bool SymbolExists(string ns, string name)
            => StandardNamespaces.TryGetValue(ns, out var standard) ? standard.Contains(name) : TryGetUserSymbol(ns, name, out _);

        bool Accessible(string ns, string name)
            => !TryGetUserSymbol(ns, name, out var symbol) || !symbol.IsInternal || symbol.Package == package;

        void RequireAccessible(Target target, AloeToken token)
        {
            if (!Accessible(target.Namespace, target.Name))
                throw Error(token, $"'{target.Namespace}.{target.Name}' is internal to its package and cannot be used from this file.");
        }

        string InternalName(Target target)
        {
            if (TryGetUserSymbol(target.Namespace, target.Name, out var symbol))
                return symbol.InternalName;
            if (internalNames.TryGetValue(target, out var name)) return name;
            name = target.Namespace == LogNamespace && table.InternalNames.Contains(target.Name)
                ? target.Namespace.Replace('.', '_') + "_" + target.Name
                : target.Name;
            internalNames.Add(target, name);
            return name;
        }

        var singles = new Dictionary<string, Target>(StringComparer.Ordinal);
        var wildcards = new List<string>();
        foreach (var import in header.Imports)
        {
            var segments = import.Segments;
            var ns = string.Join('.', segments.Take(segments.Count - 1));
            if (!NamespaceExists(ns))
                throw Error(import.SegmentTokens[0], table.MultiFile
                    ? $"Namespace '{ns}' does not exist."
                    : $"Namespace '{ns}' does not exist. Only the standard library (aloe.*) and the current namespace can be imported in a single-file program.");
            if (segments[^1] == "*")
            {
                if (!wildcards.Contains(ns)) wildcards.Add(ns);
                continue;
            }
            var name = segments[^1];
            if (!SymbolExists(ns, name))
                throw Error(import.SegmentTokens[^1], $"'{name}' is not declared in namespace '{ns}'.");
            var target = new Target(ns, name);
            RequireAccessible(target, import.SegmentTokens[^1]);
            if (TryGetUserSymbol(ns, name, out var imported))
            {
                resolvedNames?.References.Add((import.SegmentTokens[^1], imported.InternalName));
                if (import.Alias != null) resolvedNames?.References.Add((import.Alias, imported.InternalName));
            }
            var binding = import.Alias?.Lexeme ?? name;
            if (singles.TryGetValue(binding, out var existing) && existing != target)
                throw Error(import.ImportToken, $"'{binding}' is imported from both '{existing.Namespace}.{existing.Name}' and '{ns}.{name}'.");
            singles[binding] = target;
        }

        if (resolvedNames != null && header.File.IsEntry)
        {
            void AddVisible(string ns, string name, string binding)
                => resolvedNames.Visible.TryAdd(binding, (TryGetUserSymbol(ns, name, out var symbol) ? symbol.InternalName : name, ns));

            foreach (var symbol in current.Values) resolvedNames.Visible.TryAdd(symbol.Name, (symbol.InternalName, symbol.Namespace));
            foreach (var (binding, target) in singles) AddVisible(target.Namespace, target.Name, binding);
            foreach (var ns in wildcards.Concat(ImplicitNamespaces))
                foreach (var name in StandardNamespaces.TryGetValue(ns, out var standard) ? standard : table.Namespaces[ns].Keys.Where(name => Accessible(ns, name)))
                    AddVisible(ns, name, name);
        }

        // catch (e) names the exception unless e is a type (decision 0119).
        bool IsCatchBinding(int index)
        {
            if (index < 2 || index + 1 >= tokens.Count || tokens[index - 2] is not { Kind: TokenKind.Keyword, Lexeme: "catch" } ||
                tokens[index + 1].Kind != TokenKind.RParen) return false;
            var name = tokens[index].Lexeme;
            bool IsType(string ns, string symbolName) => TryGetUserSymbol(ns, symbolName, out var symbol) && symbol.IsType;
            return !char.IsUpper(name[0]) && !(current.TryGetValue(name, out var own) && own.IsType) &&
                   !(singles.TryGetValue(name, out var single) && IsType(single.Namespace, single.Name)) &&
                   !wildcards.Any(ns => IsType(ns, name));
        }

        var output = new List<AloeToken>(tokens.Count);
        var scopes = new List<HashSet<string>> { new(StringComparer.Ordinal) };
        var pendingParameters = new HashSet<string>(StringComparer.Ordinal);
        var parameterDepth = 0;           // > 0 while inside a parameter list
        var parameterListNext = false;    // the next '(' opens a parameter list
        var enumBodyNext = false;         // the next '{' opens an enum body
        var enumBodyDepth = 0;            // scope depth of the enum body being read, 0 outside
        var ownMethods = new HashSet<string>(StringComparer.Ordinal); // methods that the type being read declares (decision 0127)
        for (var index = header.BodyStart; index < tokens.Count; index++)
        {
            var token = tokens[index];
            var previous = index > header.BodyStart ? tokens[index - 1] : null;
            if (token.Kind == TokenKind.Keyword && token.Lexeme is "namespace" or "import")
                throw Error(token, token.Lexeme == "namespace"
                    ? "The namespace declaration must be the first declaration of the file, at most once."
                    : "Imports must follow the namespace declaration and precede all other declarations.");

            switch (token.Kind)
            {
                case TokenKind.LBrace:
                    if (scopes.Count == 1) CollectMethodNames(tokens, index, ownMethods);
                    scopes.Add(new HashSet<string>(pendingParameters, StringComparer.Ordinal));
                    pendingParameters.Clear();
                    if (enumBodyNext) { enumBodyDepth = scopes.Count; enumBodyNext = false; }
                    output.Add(token);
                    continue;
                case TokenKind.RBrace:
                    if (scopes.Count == 1 && table.MultiFile)
                        throw Error(token, "Unexpected '}'.");
                    if (scopes.Count == enumBodyDepth) enumBodyDepth = 0;
                    if (scopes.Count > 1) scopes.RemoveAt(scopes.Count - 1);
                    output.Add(token);
                    continue;
                case TokenKind.Semicolon when parameterDepth == 0:
                    pendingParameters.Clear(); // a signature without a body
                    output.Add(token);
                    continue;
                case TokenKind.LParen:
                    if (parameterDepth > 0) parameterDepth++;
                    else if (parameterListNext) { parameterDepth = 1; parameterListNext = false; }
                    output.Add(token);
                    continue;
                case TokenKind.RParen:
                    if (parameterDepth > 0) parameterDepth--;
                    output.Add(token);
                    continue;
            }

            if (token.Kind == TokenKind.Keyword || token.Lexeme == "error")
            {
                if (token.Lexeme is "construct" or "catch" || token.Lexeme == "error" && previous?.Lexeme == "on")
                    parameterListNext = true;
                if (token.Lexeme == "enum") enumBodyNext = true;
                output.Add(token);
                continue;
            }
            if (token.Kind != TokenKind.Identifier || enumBodyDepth > 0)
            {
                output.Add(token); // enum member names and their initializers stay local to the enum
                continue;
            }

            var name = token.Lexeme;
            var next = index + 1 < tokens.Count ? tokens[index + 1] : null;
            if (previous is { Kind: TokenKind.Keyword } && DeclarationKeywords.Contains(previous.Lexeme))
            {
                if (previous.Lexeme is "var" or "let" || previous.Lexeme == "const" && scopes.Count > 1 || MemberDeclarationKeywords.Contains(previous.Lexeme))
                    scopes[^1].Add(name);
                if (previous.Lexeme is "function" or "method") parameterListNext = true;
                output.Add(scopes.Count == 1 && TopLevelDeclarationKeywords.Contains(previous.Lexeme) && current.TryGetValue(name, out var declared)
                    ? Rename(token, declared.InternalName)
                    : token);
                continue;
            }
            if (parameterDepth == 1 && (next?.Kind == TokenKind.Colon || IsCatchBinding(index)))
            {
                pendingParameters.Add(name);
                output.Add(token);
                continue;
            }
            if (previous?.Kind == TokenKind.Dot || next?.Kind == TokenKind.Colon && !IsMapKey(tokens, index))
            {
                output.Add(token);
                continue;
            }

            var isLocal = scopes.Any(scope => scope.Contains(name));
            var inCurrent = current.TryGetValue(name, out var currentSymbol);
            if (!isLocal && !inCurrent &&
                TryReadQualifiedName(tokens, index, NamespaceExists, out var qualified, out var consumed, out var symbolToken))
            {
                if (!SymbolExists(qualified.Namespace, qualified.Name))
                    throw Error(symbolToken, $"'{qualified.Name}' is not declared in namespace '{qualified.Namespace}'.");
                if (ImplicitNamespaces.Contains(qualified.Namespace) && current.ContainsKey(qualified.Name))
                    throw Error(token, $"'{qualified.Namespace}.{qualified.Name}' is hidden by a declaration of '{qualified.Name}' in this namespace.");
                RequireAccessible(qualified, symbolToken);
                output.Add(new AloeToken(TokenKind.Identifier, InternalName(qualified), token.Position, token.Line, token.Column, token.SourcePath)
                    { SourceName = $"{qualified.Namespace}.{qualified.Name}" });
                resolvedNames?.References.Add((symbolToken, output[^1].Lexeme));
                index += consumed - 1;
                continue;
            }
            if (isLocal)
            {
                output.Add(token);
                continue;
            }
            if (inCurrent)
            {
                output.Add(Rename(token, currentSymbol!.InternalName));
                continue;
            }
            if (singles.TryGetValue(name, out var single))
            {
                output.Add(Rename(token, InternalName(single)));
                continue;
            }
            if (ownMethods.Contains(name) && (next?.Kind == TokenKind.LParen || previous?.Kind == TokenKind.PipeGreater))
            {
                output.Add(token); // the parser prefers the method, so the imports need not settle the name
                continue;
            }
            var fromWildcards = wildcards.Where(ns => SymbolExists(ns, name) && Accessible(ns, name))
                .Select(ns => new Target(ns, name)).ToList();
            if (fromWildcards.Count > 1)
                throw Error(token, $"'{name}' is ambiguous between wildcard imports {string.Join(" and ", fromWildcards.Select(t => t.Namespace))}.");
            if (fromWildcards.Count == 1)
            {
                output.Add(Rename(token, InternalName(fromWildcards[0])));
                continue;
            }
            var unimported = StandardNamespaces.Where(pair => !ImplicitNamespaces.Contains(pair.Key) && pair.Value.Contains(name))
                .Select(pair => pair.Key).FirstOrDefault();
            if (unimported != null)
                throw Error(token, $"'{name}' is declared in {unimported}; add 'import {unimported}.{name};' or write '{unimported}.{name}'.");
            // The parser has one flat symbol space: another namespace's internal name must not be written directly.
            if (table.ByInternalName.TryGetValue(name, out var hidden) && hidden.Namespace != header.NamespaceKey)
                throw Error(token, $"'{name}' is not declared in this namespace; write '{hidden.Namespace}.{hidden.Name}' or import it.");
            output.Add(token);
        }
        // Each file is closed on its own, so one file's body never continues into the next.
        if (scopes.Count > 1 && table.MultiFile)
            throw Error(tokens[^1], "Unexpected end of file: a '{' is not closed.");
        return output;
    }

    private static void CollectMethodNames(List<AloeToken> tokens, int open, HashSet<string> names)
    {
        names.Clear();
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == TokenKind.LBrace) depth++;
            else if (tokens[i].Kind == TokenKind.RBrace && --depth == 0) return;
            else if (depth == 1 && tokens[i].Kind == TokenKind.Identifier && tokens[i - 1] is { Kind: TokenKind.Keyword, Lexeme: "method" })
                names.Add(tokens[i].Lexeme);
        }
    }

    // [key: value]: a name before the colon is a value, unlike { field: value } and (name: Type).
    private static bool IsMapKey(List<AloeToken> tokens, int index)
    {
        var depth = 0;
        for (var i = index - 1; i >= 0; i--)
        {
            var kind = tokens[i].Kind;
            if (kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace) depth++;
            else if (kind is TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace && depth-- == 0) return kind == TokenKind.LBracket;
        }
        return false;
    }

    // Longest known namespace prefix followed by '.' and a symbol identifier.
    private static bool TryReadQualifiedName(List<AloeToken> tokens, int index, Func<string, bool> namespaceExists,
        out Target target, out int consumed, out AloeToken symbolToken)
    {
        target = default; consumed = 0; symbolToken = tokens[index];
        var segments = new List<string> { tokens[index].Lexeme };
        var bestSegments = 0;
        for (var i = index; ; i += 2)
        {
            if (namespaceExists(string.Join('.', segments)) &&
                i + 2 < tokens.Count && tokens[i + 1].Kind == TokenKind.Dot && tokens[i + 2].Kind == TokenKind.Identifier)
                bestSegments = segments.Count;
            if (i + 2 >= tokens.Count || tokens[i + 1].Kind != TokenKind.Dot || tokens[i + 2].Kind != TokenKind.Identifier)
                break;
            segments.Add(tokens[i + 2].Lexeme);
        }
        if (bestSegments == 0)
            return false;
        symbolToken = tokens[index + bestSegments * 2];
        target = new Target(string.Join('.', segments.Take(bestSegments)), symbolToken.Lexeme);
        consumed = bestSegments * 2 + 1;
        return true;
    }

    private static List<string> ReadPath(List<AloeToken> tokens, ref int position, bool allowWildcard, out List<AloeToken> segmentTokens)
    {
        var segments = new List<string>();
        segmentTokens = new List<AloeToken>();
        while (true)
        {
            var token = At(tokens, position++);
            if (allowWildcard && segments.Count > 0 && token.Kind == TokenKind.Star)
            {
                segments.Add("*");
                segmentTokens.Add(token);
                return segments;
            }
            if (token.Kind != TokenKind.Identifier)
                throw Error(token, "Expected a namespace or symbol name.");
            segments.Add(token.Lexeme);
            segmentTokens.Add(token);
            if (At(tokens, position).Kind != TokenKind.Dot)
                return segments;
            position++;
        }
    }

    private static void AppendPreludes(List<AloeToken> output, Dictionary<Target, string> internalNames)
    {
        var end = output.Count > 0 && output[^1].Kind == TokenKind.EndOfFile ? output.Count - 1 : output.Count;
        foreach (var (target, name) in internalNames)
        {
            if (!Preludes.TryGetValue((target.Namespace, target.Name), out var source))
                continue;
            var prelude = AloeLexer.Parse(source.Replace("$NAME$", name, StringComparison.Ordinal));
            prelude.RemoveAt(prelude.Count - 1); // EOF
            output.InsertRange(end, prelude);
            end += prelude.Count;
        }
    }

    private static AloeToken Rename(AloeToken token, string name)
        => token.Lexeme == name ? token : new AloeToken(TokenKind.Identifier, name, token.Position, token.Line, token.Column, token.SourcePath)
            { SourceName = token.SourceName };

    private static bool IsKeyword(List<AloeToken> tokens, int index, string lexeme)
        => index < tokens.Count && tokens[index].Lexeme == lexeme &&
           tokens[index].Kind is TokenKind.Keyword or TokenKind.Identifier;

    private static AloeToken At(List<AloeToken> tokens, int index) => tokens[Math.Min(index, tokens.Count - 1)];

    private static void Expect(List<AloeToken> tokens, ref int position, TokenKind kind, string message)
    {
        var token = At(tokens, position);
        if (token.Kind != kind) throw Error(token, message);
        position++;
    }

    private static AloeCompileException Error(AloeToken token, string message)
        => new(message, token);
}
