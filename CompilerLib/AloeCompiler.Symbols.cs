using System.Text.RegularExpressions;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

/// <summary>What a name in a source file refers to.</summary>
/// <param name="Signature">The declaration as written, or "let name: type" for a local variable.</param>
/// <param name="Container">The type that declares a member; null for the others.</param>
/// <param name="Path">Full path of the file with the declaration.</param>
/// <param name="Line">1-based line of the declared name.</param>
/// <param name="Column">1-based column of the declared name in UTF-16 units.</param>
public sealed record AloeSymbolInfo(AloeSymbolKind Kind, string Name, string Signature, string? Container, string Path, int Line, int Column)
{
    /// <summary>Length of the text at the position: the name, or "set" for the value of a setter, which has no written name.</summary>
    public int Length { get; init; } = Name.Length;
}

/// <summary>The result of <see cref="AloeCompiler.AnalyzeFile"/>: the diagnostics, and the names of the files it read.</summary>
public sealed class AloeFileAnalysis
{
    private readonly Func<string, int, int, AloeSymbolInfo?> _find;

    internal AloeFileAnalysis(IReadOnlyList<AloeDiagnostic> diagnostics, Func<string, int, int, AloeSymbolInfo?> find)
    {
        Diagnostics = diagnostics;
        _find = find;
    }

    public IReadOnlyList<AloeDiagnostic> Diagnostics { get; }

    /// <summary>The declaration of the name at a 1-based position; null when there is no name or its declaration is unknown.</summary>
    public AloeSymbolInfo? FindSymbol(string path, int line, int column) => _find(path, line, column);
}

public sealed partial class AloeCompiler
{
    private static readonly StringComparer SymbolPathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private sealed class LocalSymbol(AloeToken name, string type, int start)
    {
        public AloeToken Name { get; } = name;
        public string Type { get; } = type;
        public int Start { get; } = start; // token positions between which the name is visible
        public int End { get; set; } = -1;
    }

    /// <summary>Decision 0112: what the parser learns about names while it checks; one for all passes of a check.</summary>
    private sealed class SymbolRecorder
    {
        /// <summary>Member names in the source and the type that each is looked up in.</summary>
        public Dictionary<AloeToken, string> Owners { get; } = new(ReferenceEqualityComparer.Instance);
        public List<LocalSymbol> Locals { get; } = new();
        /// <summary>Names that the parser does not see.</summary>
        public AloeResolvedNames Names { get; } = new();
    }

    /// <summary>Finds declarations in the result of a check. The tables are built at the first question.</summary>
    private sealed class SymbolIndex
    {
        private readonly IReadOnlyList<AloeToken> _tokens;
        private readonly SymbolRecorder _recorder;
        private readonly Parser? _parser;
        private readonly Dictionary<string, string> _logicalPaths = new(SymbolPathComparer); // full path -> logical path
        private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);     // by logical path
        private readonly Dictionary<(string? Path, int Line, int Column), int> _positions = new();
        private readonly Dictionary<(string? Path, int Line, int Column), string> _references = new();
        private readonly Dictionary<(string? Path, int Line, int Column), AloeSymbolInfo> _declared = new();
        private readonly Dictionary<string, AloeSymbolInfo> _globals = new(StringComparer.Ordinal); // by internal name
        private readonly Dictionary<(string Owner, string Name), AloeSymbolInfo> _members = new();
        private readonly ILookup<string, LocalSymbol> _locals;

        public SymbolIndex(IReadOnlyList<AloeToken> tokens, SymbolRecorder recorder, Parser? parser,
            IReadOnlyDictionary<string, string> paths, IReadOnlyDictionary<string, string>? sourceTexts)
        {
            _tokens = tokens;
            _recorder = recorder;
            _parser = parser;
            for (var index = 0; index < tokens.Count; index++)
                if (tokens[index].SourcePath != null) _positions.TryAdd(Key(tokens[index]), index);
            foreach (var (token, internalName) in recorder.Names.References) _references.TryAdd(Key(token), internalName);
            _locals = recorder.Locals.ToLookup(local => local.Name.Lexeme, StringComparer.Ordinal);
            foreach (var (logicalPath, path) in paths)
            {
                _logicalPaths.TryAdd(path, logicalPath);
                AddFile(logicalPath, path, sourceTexts?.GetValueOrDefault(path) ?? ReadText(path));
            }
        }

        private static (string?, int, int) Key(AloeToken token) => (token.SourcePath, token.Line, token.Column);

        private static string ReadText(string path)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return "";
            }
        }

        private void AddFile(string logicalPath, string path, string text)
        {
            _texts[logicalPath] = text;
            foreach (var symbol in AloeOutline.Read(text))
            {
                var info = Info(symbol, null, path);
                _declared.TryAdd((logicalPath, symbol.NameLine, symbol.NameColumn), info);
                if (!_positions.TryGetValue((logicalPath, symbol.NameLine, symbol.NameColumn), out var index)) continue;
                var internalName = _tokens[index].Lexeme;
                _globals.TryAdd(internalName, info);
                foreach (var member in symbol.Children)
                {
                    var memberInfo = Info(member, symbol.Name, path);
                    _declared.TryAdd((logicalPath, member.NameLine, member.NameColumn), memberInfo);
                    if (member.Kind != AloeSymbolKind.Constructor) _members.TryAdd((internalName, member.Name), memberInfo);
                }
            }
        }

        /// <summary>The members that a type itself declares in a source file, in source order.</summary>
        public IEnumerable<AloeSymbolInfo> MembersOf(string owner) => _members.Where(pair => pair.Key.Owner == owner).Select(pair => pair.Value);

        public AloeSymbolInfo? Global(string internalName) => _globals.GetValueOrDefault(internalName);

        /// <summary>The internal name of a declaration of the program, from the position of its name.</summary>
        public string? InternalName(string path, AloeSymbol symbol)
            => _logicalPaths.TryGetValue(path, out var logicalPath) && _positions.TryGetValue((logicalPath, symbol.NameLine, symbol.NameColumn), out var index)
                ? _tokens[index].Lexeme : null;

        private static AloeSymbolInfo Info(AloeSymbol symbol, string? container, string path)
            => new(symbol.Kind, symbol.Name, symbol.Signature, container, path, symbol.NameLine, symbol.NameColumn);

        public AloeSymbolInfo? Find(string path, int line, int column)
        {
            if (!_logicalPaths.TryGetValue(path, out var logicalPath) || WordStart(_texts[logicalPath], line, column) is not { } start) return null;
            var key = (logicalPath, line, start);
            if (_declared.TryGetValue(key, out var declared)) return declared;
            if (_references.TryGetValue(key, out var internalName)) return _globals.GetValueOrDefault(internalName);
            if (!_positions.TryGetValue(key, out var index) || _tokens[index].Kind != TokenKind.Identifier) return null;

            var token = _tokens[index];
            if (_recorder.Owners.TryGetValue(token, out var owner)) return FindMember(owner, token.SourceName, new HashSet<string>(StringComparer.Ordinal));
            if (index > 0 && _tokens[index - 1].Kind == TokenKind.Dot) return null;
            var local = _locals[token.Lexeme].FirstOrDefault(item => ReferenceEquals(item.Name, token));
            if (local == null && !IsFieldOfLiteral(index))
                local = _locals[token.Lexeme].Where(item => item.Start <= index && index < item.End).MaxBy(item => item.Start);
            if (local != null && !(IsCall(index) && _globals.ContainsKey(token.Lexeme) && !local.Type.Contains("->", StringComparison.Ordinal)))
                return LocalInfo(local, path);
            return IsFieldOfLiteral(index) ? null : _globals.GetValueOrDefault(token.Lexeme);
        }

        private bool IsCall(int index) => index + 1 < _tokens.Count && _tokens[index + 1].Kind == TokenKind.LParen;

        private AloeSymbolInfo LocalInfo(LocalSymbol local, string path)
        {
            var found = _positions.TryGetValue(Key(local.Name), out var index);
            var previous = found && index > 0 ? _tokens[index - 1].Lexeme : "";
            var keyword = previous is "let" or "var" or "const" ? previous + " " : "";
            return new AloeSymbolInfo(AloeSymbolKind.Variable, local.Name.Lexeme, $"{keyword}{local.Name.Lexeme}: {local.Type}", null, path,
                local.Name.Line, local.Name.Column) { Length = found ? _tokens[index].Lexeme.Length : local.Name.Lexeme.Length };
        }

        private AloeSymbolInfo? FindMember(string owner, string name, HashSet<string> visited)
        {
            if (!visited.Add(owner)) return null;
            if (_members.TryGetValue((owner, name), out var member)) return member;
            var inherited = _parser?.ParentTypes(owner).Select(parent => FindMember(parent, name, visited)).OfType<AloeSymbolInfo>().ToList();
            // What a trait requires is declared by another type of the same object.
            return inherited?.Find(found => !found.Signature.StartsWith("require ", StringComparison.Ordinal)) ?? inherited?.FirstOrDefault();
        }

        // Name { field: value }: the parser records the owner; without it (after an error) the name is unknown, not a variable.
        private bool IsFieldOfLiteral(int index)
        {
            if (index + 1 >= _tokens.Count || _tokens[index + 1].Kind != TokenKind.Colon) return false;
            if (index == 0 || _tokens[index - 1].Kind is not (TokenKind.LBrace or TokenKind.Comma)) return false;
            var depth = 0;
            for (var i = index - 1; i > 0; i--)
            {
                var kind = _tokens[i].Kind;
                if (kind is TokenKind.RBrace or TokenKind.RParen or TokenKind.RBracket) depth++;
                else if (kind is TokenKind.LBrace or TokenKind.LParen or TokenKind.LBracket && depth-- == 0) return kind == TokenKind.LBrace;
            }
            return false;
        }

        /// <summary>The 1-based column where the word at or just before a position starts.</summary>
        private static int? WordStart(string text, int line, int column)
        {
            var start = text.StartsWith('\uFEFF') ? 1 : 0;
            for (var number = 1; number < line; number++)
            {
                start = text.IndexOf('\n', start) + 1;
                if (start == 0) return null;
            }
            var end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            var position = start + column - 1;
            if (column < 1 || position > end) return null;
            bool IsWord(int at) => at >= start && at < end && (char.IsAsciiLetterOrDigit(text[at]) || text[at] == '_');
            if (!IsWord(position) && !IsWord(position - 1)) return null;
            while (IsWord(position - 1)) position--;
            return position - start + 1;
        }
    }

    private sealed partial class Parser
    {
        /// <summary>Decision 0112: set by a check that also answers questions about names.</summary>
        public SymbolRecorder? SymbolsValue { get; init; }

        private readonly Stack<List<LocalSymbol>> _symbolScopes = new();

        private void RecordMember(string? owner, AloeToken member)
        {
            if (SymbolsValue != null && owner != null) SymbolsValue.Owners[member] = owner;
        }

        private void RecordLocal(AloeToken name, ExprType type, string? className)
        {
            if (SymbolsValue == null) return;
            var local = new LocalSymbol(name, DisplayType(type, className), _position);
            SymbolsValue.Locals.Add(local);
            _symbolScopes.Peek().Add(local);
        }

        private void CloseSymbolScope()
        {
            foreach (var local in _symbolScopes.Pop()) local.End = _position + 1;
        }

        /// <summary>After an error: the open scopes end where the braces around them close.</summary>
        public void CloseSymbolScopes()
        {
            foreach (var local in _symbolScopes.SelectMany(scope => scope))
            {
                var depth = 0;
                var end = local.Start;
                for (; end < _tokens.Count; end++)
                {
                    if (_tokens[end].Kind == TokenKind.LBrace) depth++;
                    else if (_tokens[end].Kind == TokenKind.RBrace && --depth < 0) break;
                }
                local.End = end;
            }
            _symbolScopes.Clear();
        }

        /// <summary>The types whose members a type also has, nearest first.</summary>
        public IEnumerable<string> ParentTypes(string name)
        {
            if (_classes.TryGetValue(name, out var classInfo))
                return classInfo.Traits.Concat(classInfo.BaseClassName is { } baseName ? [baseName] : []).Concat(classInfo.Interfaces);
            if (_interfaces.TryGetValue(name, out var interfaceInfo)) return interfaceInfo.Parents;
            return _exceptionTypes.TryGetValue(name, out var exception) ? exception.Chain.Skip(1) : [];
        }

        /// <summary>A type as the source writes it.</summary>
        private string DisplayType(ExprType type, string? className)
        {
            if (IsFunctionTypeName(className))
            {
                var function = DecodeFunctionType(className!);
                return $"({string.Join(", ", function.Parameters.Select(parameter => DisplayType(parameter.Type, parameter.ClassName)))}) -> " +
                       (function.IsGuarded ? "guarded " : "") + DisplayType(function.ReturnType, function.ReturnClassName);
            }
            return Regex.Replace(TypeText(type, className), "[A-Za-z_][A-Za-z0-9_]*", match => DisplayName(match.Value));
        }

        private string DisplayName(string internalName)
        {
            if (_classes.TryGetValue(internalName, out var classInfo) && _appliedClasses.ContainsValue(classInfo))
            {
                var traits = string.Join(", ", classInfo.Traits.Select(DisplayName));
                return $"{DisplayName(classInfo.BaseClassName!)} with {(classInfo.Traits.Count > 1 ? $"({traits})" : traits)}";
            }
            return StandardNamesValue.TryGetValue(QualifiedTypePrefix + internalName, out var qualified)
                ? qualified[(qualified.LastIndexOf('.') + 1)..] : internalName;
        }
    }
}
