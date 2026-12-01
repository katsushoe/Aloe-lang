using System.Text.RegularExpressions;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

/// <summary>
/// Decision 0058 phase 1: a single-file `namespace` declaration, standard-library imports (one symbol,
/// wildcard, alias), fully qualified names and the resolution order
/// local -> current namespace -> single/alias import -> wildcard import -> implicit aloe / aloe.system.
/// Runs on the token stream before parsing and rewrites every resolved reference to the compiler's
/// internal name, so the parser keeps a single flat symbol space.
/// </summary>
internal static class AloeModuleResolver
{
    private const string AloeNamespace = "aloe";
    private const string SystemNamespace = "aloe.system";
    private const string LogNamespace = "aloe.log";

    // Decision 0058 item 7: the standard library is a symbol table built into the compiler.
    private static readonly Dictionary<string, HashSet<string>> StandardNamespaces = new(StringComparer.Ordinal)
    {
        [AloeNamespace] = new(StringComparer.Ordinal)
        {
            "ALOE_VERSION", "ALOE_MAJOR_VERSION", "ALOE_MINOR_VERSION", "ALOE_RELEASE_VERSION", "ALOE_DEBUG",
            "ALOE_INT_MIN", "ALOE_INT_MAX", "ALOE_FLOAT_MIN", "ALOE_FLOAT_MAX", "ALOE_EOL",
            "ALOE_OS", "ALOE_TARGET", "ALOE_BINDIR", "ALOE_PLUGINDIR", "ALOE_DIR_SEPARATOR", "ALOE_MAX_PATHLEN"
        },
        [SystemNamespace] = new(StringComparer.Ordinal) { "print", "tick", "set_error_handler", "clear_error_handler" },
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
        { "function", "class", "struct", "enum", "interface", "task", "exception", "trait" };

    // An identifier right after one of these declares a name; it is never a reference.
    private static readonly HashSet<string> DeclarationKeywords = new(StringComparer.Ordinal)
        { "function", "class", "struct", "enum", "interface", "task", "exception", "trait", "var", "let", "const", "field", "method", "property" };

    private static readonly Regex NamespaceSegment = new("^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant);

    private readonly record struct Target(string Namespace, string Name);

    public static List<AloeToken> Resolve(List<AloeToken> tokens) => Resolve(tokens, out _);

    /// <summary>Resolves names; <paramref name="standardNames"/> maps each used standard-library symbol ("aloe.log.LogLevel") to its internal name.</summary>
    public static List<AloeToken> Resolve(List<AloeToken> tokens, out IReadOnlyDictionary<string, string> standardNames)
    {
        ArgumentNullException.ThrowIfNull(tokens);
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

        var userDeclarations = CollectTopLevelNames(tokens, position);
        var singles = new Dictionary<string, Target>(StringComparer.Ordinal);
        var wildcards = new List<string>();
        while (IsKeyword(tokens, position, "import"))
        {
            var importToken = tokens[position++];
            var segments = ReadPath(tokens, ref position, allowWildcard: true, out var segmentTokens);
            if (segments.Count < 2)
                throw Error(importToken, "An import names a namespace and a symbol, or a namespace followed by '.*'.");
            var ns = string.Join('.', segments.Take(segments.Count - 1));
            if (!NamespaceExists(ns, currentNamespace))
                throw Error(segmentTokens[0], $"Namespace '{ns}' does not exist. Only the standard library (aloe.*) and the current namespace can be imported in a single-file program.");
            if (segments[^1] == "*")
            {
                if (IsKeyword(tokens, position, "as"))
                    throw Error(tokens[position], "A wildcard import cannot have an alias.");
                if (!wildcards.Contains(ns)) wildcards.Add(ns);
            }
            else
            {
                var name = segments[^1];
                if (!SymbolExists(ns, name, currentNamespace, userDeclarations))
                    throw Error(segmentTokens[^1], $"'{name}' is not declared in namespace '{ns}'.");
                var binding = name;
                if (IsKeyword(tokens, position, "as"))
                {
                    position++;
                    var alias = tokens[position++];
                    if (alias.Kind != TokenKind.Identifier)
                        throw Error(alias, "Expected an alias name after 'as'.");
                    binding = alias.Lexeme;
                }
                var target = new Target(ns, name);
                if (singles.TryGetValue(binding, out var existing) && existing != target)
                    throw Error(importToken, $"'{binding}' is imported from both '{existing.Namespace}.{existing.Name}' and '{ns}.{name}'.");
                singles[binding] = target;
            }
            Expect(tokens, ref position, TokenKind.Semicolon, "Expected ';' after the import.");
        }

        var internalNames = new Dictionary<Target, string>();
        string InternalName(Target target)
        {
            if (internalNames.TryGetValue(target, out var name)) return name;
            if (target.Namespace == currentNamespace) return target.Name;
            name = target.Namespace == LogNamespace && userDeclarations.Contains(target.Name)
                ? target.Namespace.Replace('.', '_') + "_" + target.Name
                : target.Name;
            internalNames.Add(target, name);
            return name;
        }

        var output = new List<AloeToken>(tokens.Count);
        var scopes = new List<HashSet<string>> { new(StringComparer.Ordinal) };
        var pendingParameters = new HashSet<string>(StringComparer.Ordinal);
        var parameterDepth = 0;           // > 0 while inside a parameter list
        var parameterListNext = false;    // the next '(' opens a parameter list
        for (var index = position; index < tokens.Count; index++)
        {
            var token = tokens[index];
            var previous = index > position ? tokens[index - 1] : null;
            if (token.Kind == TokenKind.Keyword && token.Lexeme is "namespace" or "import")
                throw Error(token, token.Lexeme == "namespace"
                    ? "The namespace declaration must be the first declaration of the file, at most once."
                    : "Imports must follow the namespace declaration and precede all other declarations.");

            switch (token.Kind)
            {
                case TokenKind.LBrace:
                    scopes.Add(new HashSet<string>(pendingParameters, StringComparer.Ordinal));
                    pendingParameters.Clear();
                    output.Add(token);
                    continue;
                case TokenKind.RBrace:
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
                output.Add(token);
                continue;
            }
            if (token.Kind != TokenKind.Identifier)
            {
                output.Add(token);
                continue;
            }

            var name = token.Lexeme;
            var next = index + 1 < tokens.Count ? tokens[index + 1] : null;
            if (previous is { Kind: TokenKind.Keyword } && DeclarationKeywords.Contains(previous.Lexeme))
            {
                if (previous.Lexeme is "var" or "let" or "const") scopes[^1].Add(name);
                if (previous.Lexeme is "function" or "method") parameterListNext = true;
                output.Add(token);
                continue;
            }
            if (parameterDepth == 1 && next?.Kind == TokenKind.Colon)
            {
                pendingParameters.Add(name);
                output.Add(token);
                continue;
            }
            if (previous?.Kind == TokenKind.Dot || next?.Kind == TokenKind.Colon)
            {
                output.Add(token);
                continue;
            }

            var isLocal = scopes.Any(scope => scope.Contains(name));
            if (!isLocal && !userDeclarations.Contains(name) &&
                TryReadQualifiedName(tokens, index, currentNamespace, out var qualified, out var consumed, out var symbolToken))
            {
                if (!SymbolExists(qualified.Namespace, qualified.Name, currentNamespace, userDeclarations))
                    throw Error(symbolToken, $"'{qualified.Name}' is not declared in namespace '{qualified.Namespace}'.");
                if (ImplicitNamespaces.Contains(qualified.Namespace) && userDeclarations.Contains(qualified.Name))
                    throw Error(token, $"'{qualified.Namespace}.{qualified.Name}' is hidden by a declaration of '{qualified.Name}' in this file.");
                output.Add(Rename(token, InternalName(qualified)));
                index += consumed - 1;
                continue;
            }
            if (isLocal || userDeclarations.Contains(name))
            {
                output.Add(token);
                continue;
            }
            if (singles.TryGetValue(name, out var single))
            {
                output.Add(Rename(token, InternalName(single)));
                continue;
            }
            var fromWildcards = wildcards.Where(ns => SymbolExists(ns, name, currentNamespace, userDeclarations))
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
            output.Add(token);
        }

        AppendPreludes(output, internalNames);
        standardNames = internalNames.Where(pair => StandardNamespaces.ContainsKey(pair.Key.Namespace))
            .ToDictionary(pair => pair.Key.Namespace + "." + pair.Key.Name, pair => pair.Value, StringComparer.Ordinal);
        return output;
    }

    private static bool NamespaceExists(string ns, string? currentNamespace)
        => StandardNamespaces.ContainsKey(ns) || ns == currentNamespace;

    private static bool SymbolExists(string ns, string name, string? currentNamespace, HashSet<string> userDeclarations)
        => ns == currentNamespace ? userDeclarations.Contains(name)
            : StandardNamespaces.TryGetValue(ns, out var symbols) && symbols.Contains(name);

    // Longest known namespace prefix followed by '.' and a symbol identifier.
    private static bool TryReadQualifiedName(List<AloeToken> tokens, int index, string? currentNamespace,
        out Target target, out int consumed, out AloeToken symbolToken)
    {
        target = default; consumed = 0; symbolToken = tokens[index];
        var segments = new List<string> { tokens[index].Lexeme };
        var bestSegments = 0;
        for (var i = index; ; i += 2)
        {
            if (NamespaceExists(string.Join('.', segments), currentNamespace) &&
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

    private static HashSet<string> CollectTopLevelNames(List<AloeToken> tokens, int start)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var depth = 0;
        for (var i = start; i < tokens.Count - 1; i++)
        {
            var token = tokens[i];
            if (token.Kind == TokenKind.LBrace) depth++;
            else if (token.Kind == TokenKind.RBrace) depth--;
            else if (depth == 0 && TopLevelDeclarationKeywords.Contains(token.Lexeme) && tokens[i + 1].Kind == TokenKind.Identifier)
                names.Add(tokens[i + 1].Lexeme);
        }
        return names;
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
        => token.Lexeme == name ? token : new AloeToken(TokenKind.Identifier, name, token.Position, token.Line, token.Column);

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
        => new($"{message} (line {token.Line}, col {token.Column})");
}
